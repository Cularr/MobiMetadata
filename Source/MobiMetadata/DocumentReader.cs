using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace MobiMetadata;

internal sealed class DocumentReader(ReadOnlyMemory<byte> bytes, Encoding encoding, IReadOnlyList<FdstEntry> flows,
    uint cover, bool fixedLayout, string? resolution, List<MobiDiagnostic> diagnostics, CancellationToken cancellationToken)
{
    private readonly HtmlParser _parser = new();
    private readonly HashSet<uint> _activeFlows = [];
    private readonly Dictionary<uint, string> _flowText = [];
    private readonly DocumentStyles _styles = new(cancellationToken);
    private readonly Regex _viewport = new(@"(width|height)\s*=\s*([0-9]+)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    private long _flowBudget = 128 * 1024 * 1024;
    private int _referenceBudget = 1_000_000;
    private uint _file;
    private List<MobiImageReference> _images = [];
    private bool _hasText;

    internal bool IsFixedLayout(RescSpineItem? item) =>
        item?.Properties?.Contains("rendition:layout-pre-paginated", StringComparison.Ordinal) == true ||
        (fixedLayout && item?.Properties?.Contains("rendition:layout-reflowable", StringComparison.Ordinal) != true);

    internal async Task<MobiDocument> ReadAsync(Kf8Document document, RescSpineItem? item)
    {
        _file = document.FileNumber;
        _images = [];
        _hasText = false;
        using var dom = await _parser.ParseDocumentAsync(document.Markup, cancellationToken).ConfigureAwait(false);
        var viewport = ParseViewport(dom.QuerySelector("meta[name=viewport i]")?.GetAttribute("content"));
        var isFixed = IsFixedLayout(item);
        if (isFixed && viewport == null && resolution?.Split('x', 'X') is [var width, var height])
            viewport = Dimensions(width, height);
        await VisitAsync(dom, false, true).ConfigureAwait(false);
        return new(_file, document.Name, _hasText, viewport, isFixed, _images, item);
    }

    private ImageDimensions? Dimensions(string? width, string? height) =>
        int.TryParse(width, out var horizontal) && horizontal > 0 && int.TryParse(height, out var vertical) && vertical > 0
            ? new(horizontal, vertical) : null;

    private ImageDimensions? ParseViewport(string? content)
    {
        string? width = null, height = null;
        foreach (Match match in _viewport.Matches(content ?? ""))
            if (match.Groups[1].Value.Equals("width", StringComparison.OrdinalIgnoreCase)) width = match.Groups[2].Value;
            else height = match.Groups[2].Value;
        return Dimensions(width, height);
    }

    private HashSet<string> PanelTargets(IDocument dom)
    {
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var link in dom.QuerySelectorAll("[data-app-amzn-magnify]"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var data = JsonDocument.Parse(link.GetAttribute("data-app-amzn-magnify")!);
                if (data.RootElement.ValueKind == JsonValueKind.Object && data.RootElement.TryGetProperty("targetId", out var id)
                    && id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 } target)
                    targets.Add(target.TrimStart('#'));
            }
            catch (JsonException) { Warn(DiagnosticCode.InvalidReference, "Invalid Panel View target."); }
        }
        return targets;
    }

    private async Task VisitAsync(IDocument dom, bool panel, bool readText)
    {
        var targets = PanelTargets(dom);
        var styles = _styles.Match(dom, href => Flow(href, out _, true), selector =>
            Warn(DiagnosticCode.UnsupportedCss, "Unsupported CSS selector.", selector));
        var pending = new Stack<(INode Node, bool Panel, bool Hidden)>();
        if (dom.Body != null) pending.Push((dom.Body, panel, false));
        while (pending.TryPop(out var current))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (current.Node is IText text && readText && !current.Panel && !current.Hidden && !_hasText)
                _hasText = text.Data.Any(char.IsLetterOrDigit);
            if (current.Node is not IElement element || element.LocalName is "script" or "style" or "template") continue;
            var magnified = current.Panel || (element.Id != null && targets.Contains(element.Id)) ||
                element.ClassList.Contains("app-amzn-magnify-target");
            var hidden = current.Hidden || element.HasAttribute("hidden");
            if (styles.TryGetValue(element, out var declarations))
                foreach (var declaration in declarations)
                {
                    hidden |= declaration.Hidden;
                    foreach (var url in declaration.Urls) await ResolveAsync(url, ImageSource.Css, magnified).ConfigureAwait(false);
                }
            if (element.GetAttribute("style") is { } inline)
            {
                var style = _styles.Parse(inline);
                hidden |= style.Hidden;
                foreach (var url in style.Urls) await ResolveAsync(url, ImageSource.Css, magnified).ConfigureAwait(false);
            }
            var source = element.LocalName switch
            {
                "img" => element.GetAttribute("src"),
                "image" => element.GetAttribute("href") ?? element.GetAttribute("xlink:href"),
                "object" => element.GetAttribute("data"),
                _ => null
            };
            if (element.LocalName == "img" && element.GetAttribute("recindex") is { } recindex)
            {
                ChargeReference();
                if (uint.TryParse(recindex, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0)
                    Add(number - 1, ImageSource.Legacy, magnified);
                else Warn(DiagnosticCode.InvalidReference, "Invalid MOBI recindex.", recindex);
            }
            else if (source != null)
                await ResolveAsync(source, element.LocalName == "img" ? ImageSource.Image : ImageSource.Svg, magnified).ConfigureAwait(false);
            for (var child = element.LastChild; child != null; child = child.PreviousSibling)
                pending.Push((child, magnified, hidden));
        }
    }

    private async Task ResolveAsync(string source, ImageSource kind, bool panel)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ChargeReference();
        if (source.TryGetKindleEmbedIndex(out var resource)) Add(resource, kind, panel);
        else if (source.StartsWith("kindle:flow:", StringComparison.OrdinalIgnoreCase))
        {
            var svg = Flow(source, out var index);
            if (svg == null) return;
            if (_activeFlows.Count >= 8 || !_activeFlows.Add(index))
            {
                Warn(DiagnosticCode.InvalidFlow, "Recursive or deeply nested SVG flow.", source);
                return;
            }
            try
            {
                using var dom = await _parser.ParseDocumentAsync(svg, cancellationToken).ConfigureAwait(false);
                await VisitAsync(dom, panel, false).ConfigureAwait(false);
            }
            finally { _activeFlows.Remove(index); }
        }
        else Warn(DiagnosticCode.InvalidReference, "Unresolved image reference.", source);
    }

    private string? Flow(string source, out uint index, bool stylesheet = false)
    {
        if (!source.TryReadKindleNumber("kindle:flow:", out index) || index >= flows.Count ||
            flows[(int)index] is not { } entry || entry.StartOffset >= entry.EndOffset || entry.EndOffset > bytes.Length)
        {
            Warn(DiagnosticCode.InvalidFlow, "Missing or invalid FDST flow.", source);
            return null;
        }
        var length = (int)(entry.EndOffset - entry.StartOffset);
        if (stylesheet && _flowText.TryGetValue(index, out var cached)) return cached;
        if ((_flowBudget -= Math.Max(1024, length)) < 0) throw new MobiMetadataException("Flow expansion limit exceeded.", DiagnosticCode.LimitExceeded);
        if (!_flowText.TryGetValue(index, out var text))
            _flowText[index] = text = encoding.GetString(bytes.Span.Slice((int)entry.StartOffset, length));
        return text;
    }

    private void ChargeReference()
    {
        if (--_referenceBudget < 0) throw new MobiMetadataException("Image reference limit exceeded.", DiagnosticCode.LimitExceeded);
    }

    private void Add(uint resource, ImageSource source, bool panel)
    {
        _images.Add(new(resource, source, panel, resource == cover));
    }

    private void Warn(DiagnosticCode code, string message, string? reference = null)
    {
        if (diagnostics.Count < 1024) diagnostics.Add(new(code, message, _file, reference is { Length: > 256 } ? reference[..256] : reference));
    }
}

using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace MobiMetadata;

internal sealed class DocumentStyles(CancellationToken cancellationToken)
{
    internal sealed record Style(bool Hidden, IReadOnlyList<string> Urls);
    private sealed record Rule(string Selector, Style Style);

    private readonly Regex _urls = new(@"url\(\s*['""]?([^'""\s)]+)", RegexOptions.NonBacktracking | RegexOptions.IgnoreCase);
    private readonly Regex _comments = new(@"/\*.*?\*/", RegexOptions.NonBacktracking | RegexOptions.Singleline);
    private readonly Regex _hidden = new(@"(?:^|;)\s*(?:display\s*:\s*none|visibility\s*:\s*hidden)\b", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    private readonly Regex _selector = new(@"^[\w.#-]+(?:\s*>?\s+[\w.#-]+|\s*>\s*[\w.#-]+)?$", RegexOptions.NonBacktracking);
    private readonly Dictionary<string, List<Rule>> _sheets = new(ReferenceEqualityComparer.Instance);
    private long _work = 8_000_000;

    internal Dictionary<IElement, List<Style>> Match(IDocument dom, Func<string, string?> resolve, Action<string> warn)
    {
        var result = new Dictionary<IElement, List<Style>>();
        var elements = dom.All.Length;
        foreach (var sheet in dom.QuerySelectorAll("style,link[rel=stylesheet i]"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var css = sheet.LocalName == "style" ? sheet.TextContent : resolve(sheet.GetAttribute("href") ?? "");
            if (string.IsNullOrEmpty(css)) continue;
            if (!_sheets.TryGetValue(css, out var rules))
            {
                rules = [];
                ReadRules(_comments.Replace(css, ""), rules, warn);
                if (sheet.LocalName == "link") _sheets.Add(css, rules);
            }
            foreach (var rule in rules)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((_work -= Math.Max(32, elements)) < 0)
                    throw new MobiMetadataException("CSS matching limit exceeded.", DiagnosticCode.LimitExceeded);
                try
                {
                    foreach (var element in dom.QuerySelectorAll(rule.Selector))
                    {
                        if (!result.TryGetValue(element, out var styles)) result[element] = styles = [];
                        styles.Add(rule.Style);
                    }
                }
                catch (DomException) { warn(rule.Selector); }
            }
        }
        return result;
    }

    internal Style Parse(string declaration)
    {
        var urls = new List<string>();
        if (declaration.Contains("url(", StringComparison.OrdinalIgnoreCase))
            foreach (var property in declaration.Split(';'))
                if (property.TrimStart().StartsWith("background", StringComparison.OrdinalIgnoreCase))
                    foreach (Match match in _urls.Matches(property)) urls.Add(match.Groups[1].Value);
        return new(_hidden.IsMatch(declaration), urls);
    }

    private void ReadRules(string css, List<Rule> rules, Action<string> warn, bool inMedia = false)
    {
        var start = 0;
        while (css.IndexOf('{', start) is var open && open >= 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var close = open + 1;
            var depth = 1;
            for (; close < css.Length && depth > 0; close++)
            {
                if (css[close] == '{') depth++;
                else if (css[close] == '}') depth--;
            }
            if (depth != 0) return;
            var prelude = css[start..open];
            var selector = prelude[(prelude.LastIndexOf(';') + 1)..].Trim();
            var body = css[(open + 1)..(close - 1)];
            start = close;
            if (selector.StartsWith('@'))
            {
                if (!inMedia && selector.StartsWith("@media ", StringComparison.OrdinalIgnoreCase) &&
                    selector[7..].Split(',').Any(media => media.Trim().ToLowerInvariant() is "amzn-kf8" or "screen" or "all"))
                    ReadRules(body, rules, warn, true);
                continue;
            }
            var style = Parse(body);
            if (!style.Hidden && style.Urls.Count == 0) continue;
            if (selector.Length > 512 || selector.Split(',').Any(part => !_selector.IsMatch(part.Trim())))
            {
                warn(selector);
                continue;
            }
            rules.Add(new(selector, style));
        }
    }
}

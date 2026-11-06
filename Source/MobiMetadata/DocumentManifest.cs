using System.Xml;

namespace MobiMetadata;

public partial class MobiMetadata
{
    public async Task<IReadOnlyList<MobiDocument>> GetDocumentsAsync(CancellationToken cancellationToken = default) =>
        (await ReadDocumentManifestAsync(cancellationToken).ConfigureAwait(false)).Documents;

    public async Task<DocumentManifest> ReadDocumentManifestAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (TextContent == null || _activeHeader == null) throw new MobiMetadataException("Read metadata with text records enabled first.");
            var diagnostics = new List<MobiDiagnostic>();
            var active = _activeHeader.ExthHeader;
            var primary = _mobiHeader.ExthHeader;
            var encoding = MobiEncoding.GetEncoding(_activeHeader.TextEncoding);
            var direction = active?.PageProgressionDirection is { Length: > 0 } value ? value : primary?.PageProgressionDirection;
            if (Kf8Parser != null && !Kf8Parser.DocumentIndexesLoaded)
                await Kf8Parser.ParseDocumentIndexesAsync(cancellationToken).ConfigureAwait(false);
            if (Kf8Parser != null && Kf8Parser.Skeletons is not { Count: > 0 })
                return new([], direction, [new(DiagnosticCode.MissingSkeletons, "No KF8 skeletons were found.")]);

            var bytes = await TextContent.ExtractBytesAsync(cancellationToken, Kf8Parser?.Fdst?.LastOrDefault()?.EndOffset ?? 0).ConfigureAwait(false);
            var builder = new Kf8DocumentBuilder(encoding);
            var flow = Kf8Parser?.Fdst?.FirstOrDefault();
            var chunks = Kf8Parser?.Chunks ?? [];
            var slices = Kf8Parser == null ? null : builder.Index(bytes.Length, Kf8Parser.Skeletons!, chunks, flow, cancellationToken);
            var documentCount = slices?.Count ?? 1;
            var resc = Kf8Parser == null ? null : await ReadSpineAsync(active, primary, diagnostics, cancellationToken).ConfigureAwait(false);
            var layout = active?.FixedLayout is { Length: > 0 } flag ? flag : primary?.FixedLayout;
            var fixedLayout = resc?.Layout == "pre-paginated" || string.Equals(layout, "true", StringComparison.OrdinalIgnoreCase) || layout == "1";
            var resolution = active?.OriginalResolution is { Length: > 0 } size ? size : primary?.OriginalResolution;
            var reader = new DocumentReader(bytes, encoding, Kf8Parser?.Fdst ?? [], primary?.CoverOffset ?? uint.MaxValue,
                fixedLayout, resolution, diagnostics, cancellationToken);
            var result = new List<MobiDocument>(documentCount);
            var parsed = new Dictionary<(uint File, bool Fixed), MobiDocument>();
            foreach (var (file, item) in OrderDocuments(documentCount, resc?.Spine ?? [], diagnostics))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = (file, reader.IsFixedLayout(item));
                if (parsed.TryGetValue(key, out var existing)) result.Add(existing with { SpineItem = item });
                else
                {
                    var document = slices == null ? new Kf8Document(0, null, encoding.GetString(bytes.Span))
                        : builder.Decode(bytes.Span, slices[(int)file], chunks, flow, cancellationToken);
                    var entry = await reader.ReadAsync(document, item).ConfigureAwait(false);
                    parsed.Add(key, entry);
                    result.Add(entry);
                }
            }
            return new(result, resc?.PageProgressionDirection ?? direction, diagnostics);
        }
        finally { _operationLock.Release(); }
    }

    private async Task<RescRecord?> ReadSpineAsync(EXTHHead? active, EXTHHead? primary,
        List<MobiDiagnostic> diagnostics, CancellationToken cancellationToken)
    {
        if (PageRecords?.Resc != null) return PageRecords.Resc;
        try
        {
            var offset = active?.RescOffset ?? uint.MaxValue;
            if (offset == uint.MaxValue) offset = primary?.RescOffset ?? uint.MaxValue;
            if (offset == uint.MaxValue) return null;
            var record = (_sdResources ?? CreateResourceDirectory()).GetResource(offset);
            var resc = record == null ? null : await record.GetRescRecordAsync(cancellationToken).ConfigureAwait(false);
            if (resc == null) diagnostics.Add(new(DiagnosticCode.InvalidSpine, "EXTH 131 does not point to RESC."));
            else await resc.ParseAsync(cancellationToken).ConfigureAwait(false);
            return resc;
        }
        catch (Exception error) when (error is XmlException or MobiMetadataException)
        {
            diagnostics.Add(new(DiagnosticCode.InvalidSpine, error.Message));
            return null;
        }
    }

    internal IEnumerable<(uint FileNumber, RescSpineItem? Item)> OrderDocuments(int documentCount,
        IReadOnlyList<RescSpineItem> spine, List<MobiDiagnostic> diagnostics)
    {
        var referenced = new HashSet<uint>();
        foreach (var item in spine)
        {
            if (item.FileNumber >= documentCount)
            {
                if (diagnostics.Count < 1024) diagnostics.Add(new(DiagnosticCode.InvalidSpine, "Unknown skeleton in spine.", item.FileNumber));
                continue;
            }
            referenced.Add(item.FileNumber);
            yield return (item.FileNumber, item);
        }
        for (uint file = 0; file < documentCount; file++)
            if (!referenced.Contains(file)) yield return (file, null);
    }
}

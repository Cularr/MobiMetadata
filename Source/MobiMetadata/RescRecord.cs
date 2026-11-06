using System.Globalization;
using System.Text;
using System.Xml;

namespace MobiMetadata;

public sealed record RescSpineItem(uint FileNumber, string IdRef, bool Linear, string? Properties);

public class RescRecord : PageRecord
{
    private string _xmlContent = "";

    public int PageCount { get; private set; }
    public IReadOnlyList<RescSpineItem> Spine { get; private set; } = [];
    public string? PageProgressionDirection { get; private set; }
    public string? Layout { get; private set; }

    public RescRecord(Stream stream, long position, uint length, SemaphoreSlim? semaphore = null)
        : base(stream, position, length, 0, semaphore)
    {
    }

    public void AdjustPageCount(int delta) => PageCount += delta;

    public Task ParseAsync() => ParseAsync(default);

    public async Task ParseAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Spine = [];
        PageProgressionDirection = Layout = null;
        _xmlContent = "";
        PageCount = 0;
        var contentLength = DataLength - 4;
        var data = await ReadDataAsync(4, contentLength, cancellationToken).ConfigureAwait(false);

        var xmlStr = Encoding.UTF8.GetString(data.Span).TrimEnd('\0');

        var start = xmlStr.IndexOf('<');
        var end = xmlStr.LastIndexOf('>') + 1;

        if (start >= 0 && end > start)
        {
            _xmlContent = xmlStr[start..end];
        }

        ReadSpine(cancellationToken);
    }

    private void ReadSpine(CancellationToken cancellationToken)
    {
        var items = new List<RescSpineItem>();
        var spineDepth = -1;
        var spineSeen = false;
        var settings = new XmlReaderSettings
        {
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
            ConformanceLevel = ConformanceLevel.Fragment,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            Async = true
        };

        using var reader = XmlReader.Create(new StringReader(_xmlContent), settings);

        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == spineDepth) spineDepth = -1;
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (reader.LocalName == "spine" && !spineSeen)
            {
                spineSeen = true;
                var direction = reader.GetAttribute("page-progression-direction");
                PageProgressionDirection = direction is "ltr" or "rtl" ? direction : null;
                spineDepth = reader.IsEmptyElement ? -1 : reader.Depth;
            }
            else if (reader.LocalName == "meta" && reader.GetAttribute("property") == "rendition:layout")
                Layout = reader.ReadString().Trim();
            else if (reader.LocalName == "itemref" && spineDepth >= 0 && reader.Depth == spineDepth + 1)
            {
                var idRef = reader.GetAttribute("idref");
                var skelId = reader.GetAttribute("skelid");

                if (idRef != null && uint.TryParse(skelId, NumberStyles.None, CultureInfo.InvariantCulture, out var fileNumber))
                    items.Add(new(fileNumber, idRef, reader.GetAttribute("linear") != "no", reader.GetAttribute("properties")));
            }
        }

        Spine = items;
        PageCount = items.Count;
    }

    public async Task<string> GetPrettyXmlAsync()
    {
        var sb = new StringBuilder();
        var settings = new XmlWriterSettings
        {
            ConformanceLevel = ConformanceLevel.Fragment,
            Indent = true,
            Async = true
        };

        using var reader = XmlReader.Create(new StringReader(_xmlContent), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
            ConformanceLevel = ConformanceLevel.Fragment
        });

        using var writer = XmlWriter.Create(sb, settings);
        await writer.WriteNodeAsync(reader, false).ConfigureAwait(false);

        return sb.ToString();
    }
}

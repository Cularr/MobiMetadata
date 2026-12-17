namespace MobiMetadata;

public class PageRecords
{
    private readonly List<PageRecord> _records = [];
    private readonly List<PageRecord> _images = [];
    private readonly List<PageRecord> _rest = [];
    private readonly List<PageRecord> _fonts = [];

    public IReadOnlyList<PageRecord> Images => _images;
    public IReadOnlyList<PageRecord> Rest => _rest;
    public IReadOnlyList<PageRecord> Fonts => _fonts;
    public PageRecord? Cover { get; private set; }
    public PageRecord? Thumbnail { get; private set; }
    public PageRecord? Datp { get; private set; }
    public PageRecord? KindleEmbed { get; private set; }
    public RescRecord? Resc { get; private set; }

    public PageRecords(Stream stream, PDBRecordInfo[] pdbRecords, int dataOffset,
        uint firstImageIndex, ushort lastImageIndex, uint coverOffset, uint thumbOffset)
        : this(stream, pdbRecords, dataOffset, [(firstImageIndex, lastImageIndex)], coverOffset, thumbOffset) { }

    internal PageRecords(Stream stream, PDBRecordInfo[] pdbRecords, int dataOffset,
        (uint First, ushort Last)[] ranges, uint coverOffset, uint thumbOffset)
        : this(new ResourceDirectory(stream, pdbRecords, dataOffset, ranges), coverOffset, thumbOffset) { }

    internal PageRecords(ResourceDirectory directory, uint coverOffset, uint thumbOffset)
    {
        for (uint index = 0; directory.GetResource(index) is { } record; index++)
        {
            if (coverOffset != uint.MaxValue && record.ResourceIndex == coverOffset) Cover = record;
            if (thumbOffset != uint.MaxValue && record.ResourceIndex == thumbOffset) Thumbnail = record;
            _records.Add(record);
        }
    }

    public Task AnalyzeAsync() => AnalyzeRecordsAsync(false);

    // Keep placeholders and pair by resource index, before filtering fonts.
    public Task AnalyzeHdAsync() => AnalyzeRecordsAsync(true);

    internal async Task AnalyzeRecordsAsync(bool hd, CancellationToken cancellationToken = default)
    {
        _images.Clear();
        _rest.Clear();
        _fonts.Clear();
        Resc = null;
        Datp = null;
        KindleEmbed = null;
        bool? imageContainer = null;
        foreach (var rawRecord in _records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var record = rawRecord;
            bool usable = false;
            var prefix = await record.ReadPrefixAsync(cancellationToken).ConfigureAwait(false);
            var cres = prefix.AsSpan().StartsWith("CRES"u8);
            if (!hd && prefix.AsSpan().StartsWith("CONT"u8))
            {
                imageContainer = prefix.AsSpan().SequenceEqual("CONTBOUNDARY"u8)
                    ? null : await record.IsImageContainerAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (!hd && imageContainer.HasValue)
            {
                if (imageContainer.Value && record.Size >= 12 && cres)
                {
                    record = record.WithPayloadOffset(12);
                    usable = PageRecord.IsImageSignature(prefix.AsSpan(12));
                }
            }
            else if (hd) usable = cres && (record.IsCresPlaceholder || await record.MatchesImagePayloadAsync(prefix).ConfigureAwait(false));
            else usable = await record.MatchesImagePayloadAsync(prefix).ConfigureAwait(false);

            bool isCover = Cover?.ResourceIndex == record.ResourceIndex;
            bool isThumbnail = Thumbnail?.ResourceIndex == record.ResourceIndex;
            if (isCover || isThumbnail)
            {
                if (!usable) throw new MobiMetadataException("Cover or thumbnail record is not an image resource.");
                if (isCover) Cover = record;
                if (isThumbnail) Thumbnail = record;
                continue;
            }
            if (prefix.AsSpan().StartsWith("RESC"u8))
            {
                var resc = record.AsResc();
                await resc.ParseAsync(cancellationToken).ConfigureAwait(false);
                Resc = resc;
                _rest.Add(record);
            }
            else if (prefix.AsSpan().StartsWith("FONT"u8)) _fonts.Add(record);
            else if (prefix.AsSpan().StartsWith("DATP"u8)) Datp = record;
            else if (prefix.AsSpan().StartsWith("kindle:embed"u8)) KindleEmbed = record;
            else if (usable) _images.Add(record);
            else _rest.Add(record);
        }
    }

    public int PageCount => _images.Count;

    public async Task<byte[]> GetImageBytesAsync(int pageIndex)
    {
        if ((uint)pageIndex >= _images.Count) throw new ArgumentOutOfRangeException(nameof(pageIndex));
        return await _images[pageIndex].GetImageBytesAsync().ConfigureAwait(false);
    }

    public Stream OpenImageStream(int pageIndex)
    {
        if ((uint)pageIndex >= _images.Count) throw new ArgumentOutOfRangeException(nameof(pageIndex));
        return _images[pageIndex].OpenImageStream();
    }

    public async Task<byte[]?> GetCoverBytesAsync() => Cover == null ? null : await Cover.GetImageBytesAsync().ConfigureAwait(false);
    public Stream? OpenCoverStream() => Cover?.OpenImageStream();
}

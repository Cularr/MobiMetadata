namespace MobiMetadata;

internal sealed class ResourceDirectory(Stream stream, PDBRecordInfo[] records, int dataOffset,
    (uint First, ushort Last)[] ranges)
{
    public PageRecord? GetResource(uint index)
    {
        var remaining = (long)index;
        foreach (var range in ranges)
        {
            var count = Math.Max(0L, Math.Min((int)range.Last, records.Length - 1) - (long)range.First + 1);
            if (remaining >= count)
            {
                remaining -= count;
                continue;
            }
            var position = (int)(range.First + remaining);
            long start = records[position].DataOffset;
            long end = position + 1 < records.Length ? records[position + 1].DataOffset : stream.Length;
            StreamAccess.ValidateRange(stream, start, end - start);
            var offset = end - start < dataOffset && end - start != 4 ? 0 : dataOffset;
            return new PageRecord(stream, start, checked((uint)(end - start)), offset) { ResourceIndex = index };
        }
        return null;
    }
}

using System.Text;

namespace MobiMetadata;

internal readonly record struct DocumentSlice(SkeletonEntry Skeleton, int FirstChunk, int EndChunk, int End);

internal sealed class Kf8DocumentBuilder(Encoding encoding)
{
    internal IReadOnlyList<Kf8Document> Build(ReadOnlyMemory<byte> text, IReadOnlyList<SkeletonEntry> skeletons,
        IReadOnlyList<ChunkEntry> chunks, FdstEntry? flow, CancellationToken cancellationToken = default)
    {
        var slices = Index(text.Length, skeletons, chunks, flow, cancellationToken);
        return slices.Select(slice => Decode(text.Span, slice, chunks, flow, cancellationToken)).ToList();
    }

    internal List<DocumentSlice> Index(int length, IReadOnlyList<SkeletonEntry> skeletons,
        IReadOnlyList<ChunkEntry> chunks, FdstEntry? flow, CancellationToken cancellationToken)
    {
        if (flow != null)
        {
            if (flow.StartOffset > flow.EndOffset || flow.EndOffset > length)
                throw new MobiMetadataException("Invalid KF8 markup flow.", DiagnosticCode.InvalidFlow);
            length = (int)(flow.EndOffset - flow.StartOffset);
        }

        var documents = new List<DocumentSlice>(skeletons.Count);
        int chunkIndex = 0, previousEnd = 0;
        foreach (var skeleton in skeletons)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (skeleton.StartPosition < previousEnd || skeleton.StartPosition > length ||
                skeleton.Length > length - skeleton.StartPosition || skeleton.DivCount > chunks.Count - chunkIndex)
                throw new MobiMetadataException("Invalid KF8 skeleton range.", DiagnosticCode.InvalidIndex);

            var start = (int)skeleton.StartPosition;
            var end = start + (int)skeleton.Length;
            var nextChunk = chunkIndex + (int)skeleton.DivCount;
            for (var index = chunkIndex; index < nextChunk; index++)
            {
                var chunk = chunks[index];
                if (chunk.FileNumber != skeleton.FileNumber || chunk.Length > length - end)
                    throw new MobiMetadataException("Invalid KF8 fragment range or file number.", DiagnosticCode.InvalidIndex);
                end += (int)chunk.Length;
            }

            documents.Add(new(skeleton, chunkIndex, nextChunk, end));
            chunkIndex = nextChunk;
            previousEnd = end;
        }
        if (chunkIndex != chunks.Count) throw new MobiMetadataException("Unassigned KF8 fragments.", DiagnosticCode.InvalidIndex);
        return documents;
    }

    internal Kf8Document Decode(ReadOnlySpan<byte> text, DocumentSlice slice, IReadOnlyList<ChunkEntry> chunks,
        FdstEntry? flow, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        text = text[(int)(flow?.StartOffset ?? 0)..];
        var skeleton = slice.Skeleton;
        var start = (int)skeleton.StartPosition;
        var remaining = text.Slice(start, (int)skeleton.Length);
        if (slice.FirstChunk == slice.EndChunk) return new(skeleton.FileNumber, skeleton.Name, encoding.GetString(remaining));
        var payload = start + remaining.Length;
        var document = new byte[slice.End - start];
        var shiftBudget = 4L * document.Length;
        var written = 0;
        for (var index = slice.FirstChunk; index < slice.EndChunk; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunk = chunks[index];
            var position = (long)chunk.InsertPosition - start;
            if (position < 0 || position > written + remaining.Length)
                throw new MobiMetadataException("Invalid KF8 fragment insertion position.", DiagnosticCode.InvalidIndex);
            var gap = (int)position - written;
            if (gap < 0)
            {
                if ((shiftBudget += gap) < 0) throw new MobiMetadataException("KF8 insertion work exceeded.", DiagnosticCode.LimitExceeded);
                Array.Copy(document, (int)position, document, (int)position + (int)chunk.Length, -gap);
            }
            else
            {
                remaining[..gap].CopyTo(document.AsSpan(written));
                remaining = remaining[gap..];
                written += gap;
            }
            text.Slice(payload, (int)chunk.Length).CopyTo(document.AsSpan((int)position));
            written += (int)chunk.Length;
            payload += (int)chunk.Length;
        }
        remaining.CopyTo(document.AsSpan(written));
        return new(skeleton.FileNumber, skeleton.Name, encoding.GetString(document));
    }
}

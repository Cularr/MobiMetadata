using System.Diagnostics;

if (args.Length != 1 || !File.Exists(args[0]))
{
    Console.Error.WriteLine("Supply the path to a DRM-free MOBI or AZW3 file.");
    return 1;
}

using var stream = File.OpenRead(args[0]);
using var book = new MobiMetadata.MobiMetadata();
await book.ReadMetadataAsync(stream);
var manifest = await book.ReadDocumentManifestAsync();
var references = manifest.Documents.SelectMany(document => document.Images)
    .Where(image => !image.IsCover && !image.IsMagnificationTarget)
    .Select(image => image.ResourceIndex).Distinct().ToArray();
var count = Math.Min(48, references.Length);
var sample = Enumerable.Range(0, count).Select(index => references[(int)((long)index * references.Length / count)]).ToArray();

Console.WriteLine($"{stream.Length} bytes, {manifest.Documents.Count} documents, {count} sampled resources");
await MeasureAsync("Header", () => book.ReadMetadataAsync(stream));
await MeasureAsync("Document manifest", () => book.ReadDocumentManifestAsync());
await MeasureAsync("Eager image scan", () => book.LoadImagesAsync());
await MeasureAsync("Directory only", () => book.LoadResourceDirectoryAsync());
if (count > 0) await MeasureAsync("Sample dimensions", async () =>
{
    foreach (var index in sample) await book.GetResourceImageDimensionsAsync(index);
});
return 0;

async Task MeasureAsync(string name, Func<Task> operation)
{
    await operation();
    var times = new double[7];
    var allocations = new long[times.Length];
    for (var iteration = 0; iteration < times.Length; iteration++)
    {
        var before = GC.GetTotalAllocatedBytes(true);
        var start = Stopwatch.GetTimestamp();
        await operation();
        times[iteration] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        allocations[iteration] = GC.GetTotalAllocatedBytes(true) - before;
    }
    Array.Sort(times);
    Array.Sort(allocations);
    Console.WriteLine($"{name,-24} {times[times.Length / 2],10:F3} ms {allocations[times.Length / 2],14:N0} bytes allocated (median)");
}

# MobiMetadata

Read Kindle books in .NET: title, author, text, chapters, cover and pages.
Works with MOBI, AZW and AZW3 files that have no DRM.

## Open a book

```csharp
using MobiMetadata;

await using var file = File.OpenRead("book.azw3");
using var book = new MobiMetadata.MobiMetadata();
await book.ReadMetadataAsync(file);

Console.WriteLine(book.MobiHeader.FullName);
Console.WriteLine(book.MobiHeader.ExthHeader?.Author);
```

Keep the file open for as long as you use the book.

## Save the cover and pages

```csharp
await book.LoadImagesAsync();

var cover = await book.GetCoverBytesAsync();
if (cover != null) await File.WriteAllBytesAsync("cover.jpg", cover);

for (var i = 0; i < book.PageCount; i++)
    await File.WriteAllBytesAsync($"{i + 1}.jpg", await book.GetImageBytesAsync(i));
```

Most images are JPEGs, but a book can also contain PNGs or GIFs.

Kindle comics often come with a second file that holds the pages in better
quality, usually called `azw.res`. Pass it along and you get those instead:

```csharp
await using var hd = File.OpenRead("book.azw.res");
await book.LoadImagesAsync(hd);
```

## Get the text and chapters

```csharp
var text = await book.TextContent!.ExtractTextAsync();

await book.ParseKf8Async();
foreach (var chapter in book.Navigation?.GetAllChapters() ?? [])
    Console.WriteLine(chapter.Title);
```

The text still contains the book's HTML tags. Very old MOBI files have no chapter
list, so you get nothing back for those.

## Find out which image is on which page

Images aren't always stored in the order you read them. This goes through the
book from start to finish:

```csharp
var manifest = await book.ReadDocumentManifestAsync();
Console.WriteLine(manifest.ReadingDirection); // "rtl" for most manga

await book.LoadResourceDirectoryAsync();
foreach (var page in manifest.Documents)
    foreach (var image in page.Images)
    {
        var size = await book.GetResourceImageDimensionsAsync(image.ResourceIndex);
        Console.WriteLine($"{image.ResourceIndex}: {size?.Width} x {size?.Height}");
    }
```

It only reads the size of each image, so it stays fast with big comics.

## When something goes wrong

A broken or unsupported book throws a `MobiMetadataException` that tells you
why. Books with DRM and the newer KFX format can't be read.

## Credits

Fork of [MobiMetadata](https://github.com/ToofDerling/MobiMetadata) by Toof
Derling, based on Limey's [Mobi Metadata Reader](https://www.mobileread.com/forums/showthread.php?t=185565).

## License

[MIT](LICENSE)

using System.Text;
using Xunit;

namespace MobiMetadata.Tests;

public class DocumentReaderRegressionTests
{
    private readonly List<MobiDiagnostic> _warnings = [];

    private DocumentReader Reader(params string[] contents)
    {
        var bytes = new List<byte>();
        var flows = new List<FdstEntry> { new(0, 0, 0) };
        foreach (var content in contents)
        {
            var start = (uint)bytes.Count;
            bytes.AddRange(Encoding.UTF8.GetBytes(content));
            flows.Add(new(flows.Count, start, (uint)bytes.Count));
        }
        return new(bytes.ToArray(), Encoding.UTF8, flows, 1, false, null, _warnings, default);
    }

    [Fact]
    public async Task PreservesOcrFragmentsAndRepeatedPagesWithoutInventingPageCounts()
    {
        var reader = Reader();
        var fragments = await reader.ReadAsync(new(0, null, "<p>第七話</p><img src='kindle:embed:3'><img src='kindle:embed:1'><img src='kindle:embed:2'>"), null);
        var chapter = await reader.ReadAsync(new(1, null, "<img src='kindle:embed:3'><img src='kindle:embed:4'><img src='kindle:embed:5'><img src='kindle:embed:3'>"), null);
        Assert.True(fragments.HasBodyText);
        Assert.Equal(new uint[] { 2, 0, 1 }, fragments.Images.Select(image => image.ResourceIndex));
        Assert.True(fragments.Images.Last().IsCover);
        Assert.False(chapter.HasBodyText);
        Assert.Equal(new uint[] { 2, 3, 4, 2 }, chapter.Images.Select(image => image.ResourceIndex));
    }

    [Fact]
    public async Task PanelTargetsCanPrecedeLinksAndHaveDifferentImages()
    {
        var markup = """
            <meta name='viewport' content='height=1200, width=800'>
            <div id='zoom'><img src='kindle:embed:0002'>text</div>
            <p style='display:none'>hidden</p>.
            <img src='kindle:embed:0001'>
            <a data-app-amzn-magnify='{"targetId":"zoom"}'></a>
            """;
        var document = await Reader().ReadAsync(new(3, null, markup), new(3, "page", true, "rendition:layout-pre-paginated"));
        Assert.True(document.IsFixedLayout);
        Assert.False(document.HasBodyText);
        Assert.Equal(new ImageDimensions(800, 1200), document.Viewport);
        Assert.Equal(new[] { true, false }, document.Images.Select(image => image.IsMagnificationTarget));
        Assert.Empty(_warnings);
    }

    [Fact]
    public async Task ResolvesStylesAndNestedSvgAtTheirDocumentPositions()
    {
        var reader = Reader(".page { background-image: url('kindle:embed:0004?mime=image/png') } .unused {background:url(kindle:embed:0009)}",
            "<svg><image xlink:href='kindle:embed:000A'/><image href='kindle:flow:2'/></svg>");
        var document = await reader.ReadAsync(new(7, null, """
            <link rel='stylesheet' href='kindle:flow:1?mime=text/css'>
            <img src='kindle:flow:2?mime=image/svg+xml'><div class='page'></div>
            <div style='background:url(kindle:embed:1)'></div>
            <svg><image href='kindle:embed:2'/></svg>
            <img src='kindle:flow:F'><img src='kindle:embed:0'>
            """), null);
        Assert.Equal(new uint[] { 9, 3, 0, 1 }, document.Images.Select(image => image.ResourceIndex));
        Assert.Equal(new[] { DiagnosticCode.InvalidFlow, DiagnosticCode.InvalidFlow, DiagnosticCode.InvalidReference }, _warnings.Select(warning => warning.Code));
        Assert.All(_warnings, warning => Assert.Equal(7u, warning.FileNumber));
    }

    [Fact]
    public async Task SpinePreservesRepeatsAndAppendsMissingSkeletons()
    {
        var data = "RESC<metadata><meta property='rendition:layout'>pre-paginated</meta></metadata><spine page-progression-direction='rtl'><itemref idref='b' skelid='1'/><itemref idref='b' skelid='1' linear='no'/><itemref idref='bad' skelid='7'/></spine>"u8.ToArray();
        using var stream = new MemoryStream(data);
        var resc = new RescRecord(stream, 0, (uint)data.Length);
        await resc.ParseAsync();
        Assert.Equal("pre-paginated", resc.Layout);
        Assert.Equal("rtl", resc.PageProgressionDirection);
        Assert.False(resc.Spine[1].Linear);
        using var book = new MobiMetadata();
        var ordered = book.OrderDocuments(2, resc.Spine, _warnings);
        Assert.Equal(new uint[] { 1, 1, 0 }, ordered.Select(pair => pair.FileNumber));
        Assert.Equal(DiagnosticCode.InvalidSpine, Assert.Single(_warnings).Code);
    }

    [Fact]
    public async Task IgnoresAdditionalSpinesAndNonNumericSkeletonIds()
    {
        var data = "RESC<spine page-progression-direction='default'><spine/><itemref idref='a' skelid='+1'/><itemref idref='b' skelid='2'/></spine><spine><itemref idref='c' skelid='3'/></spine>"u8.ToArray();
        using var stream = new MemoryStream(data);
        var resc = new RescRecord(stream, 0, (uint)data.Length);
        await resc.ParseAsync();
        Assert.Null(resc.PageProgressionDirection);
        Assert.Equal(2u, Assert.Single(resc.Spine).FileNumber);
    }

    [Fact]
    public async Task OnlyAppliesRelevantStylesAndExplicitPanelTargets()
    {
        var reader = Reader("@media amzn-mobi { .page {background:url(kindle:embed:2)} } @media amzn-kf8 { .page {background:url(kindle:embed:3)} } @font-face {src:url(kindle:embed:5)}");
        var markup = "<link rel='stylesheet' href='kindle:flow:1'><a class='app-amzn-magnify'/><div class='page'><img src='kindle:embed:1'></div>";
        foreach (var file in new uint[] { 0, 1 })
        {
            var document = await reader.ReadAsync(new(file, null, markup), null);
            Assert.Equal(new uint[] { 2, 0 }, document.Images.Select(image => image.ResourceIndex));
            Assert.All(document.Images, image => Assert.False(image.IsMagnificationTarget));
        }
        Assert.Empty(_warnings);
    }

    [Fact]
    public async Task IgnoresComplexSelectorsAndEmptyFlows()
    {
        var doc = await Reader("").ReadAsync(new(0, null, "<style>* * * {background:url(kindle:embed:1)}</style><div><img src='kindle:flow:1'></div>"), null);
        Assert.Empty(doc.Images);
        Assert.Equal(new[] { DiagnosticCode.UnsupportedCss, DiagnosticCode.InvalidFlow }, _warnings.Select(item => item.Code));
    }

    [Theory]
    [InlineData("FFD8FFE000040000FFC20008080002000300FFD9", 3, 2)]
    [InlineData("47494638396103000200", 3, 2)]
    [InlineData("89504E470D0A1A0A0000000D494844520000000300000002", 3, 2)]
    [InlineData("424D0000000000000000000000002800000003000000FEFFFFFF", 3, 2)]
    [InlineData("524946460000000057454250565038580A00000000000000020000010000", 3, 2)]
    [InlineData("FFD8FFE0FFFF0000000000000000", 0, 0)]
    [InlineData("47494638396103000000", 0, 0)]
    public async Task IdentifiesHeaderWithoutPixelData(string hex, int width, int height)
    {
        using var stream = new MemoryStream(Convert.FromHexString(hex));
        var result = await new ImageHeaderReader().ReadAsync(stream, default);
        Assert.Equal(width == 0 ? null : new ImageDimensions(width, height), result);
    }
}

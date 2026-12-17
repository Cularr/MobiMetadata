namespace MobiMetadata;

public sealed record Kf8Document(uint FileNumber, string? Name, string Markup);
public enum ImageSource { Image, Svg, Css, Legacy }
public enum DiagnosticCode { InvalidData, MissingSkeletons, InvalidSpine, InvalidFlow, InvalidReference, UnsupportedCss, UnsupportedText, InvalidText, InvalidIndex, LimitExceeded }
public sealed record MobiDiagnostic(DiagnosticCode Code, string Message, uint? FileNumber = null, string? Reference = null);
public sealed record ImageDimensions(int Width, int Height);
public sealed record MobiImageReference(uint ResourceIndex, ImageSource Source, bool IsMagnificationTarget, bool IsCover);
public sealed record MobiDocument(uint FileNumber, string? Name, bool HasBodyText, ImageDimensions? Viewport,
    bool IsFixedLayout, IReadOnlyList<MobiImageReference> Images, RescSpineItem? SpineItem);
public sealed record DocumentManifest(IReadOnlyList<MobiDocument> Documents, string? ReadingDirection,
    IReadOnlyList<MobiDiagnostic> Diagnostics);

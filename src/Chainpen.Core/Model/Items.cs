using System.Collections.Immutable;

namespace Chainpen.Core.Model;

public enum MarkKind
{
    Tick,
    Cross,
}

public enum ShapeKind
{
    Rectangle,
    Ellipse,
    Line,
    Arrow,

    /// <summary>See-through yellow, drawn with Multiply so text underneath stays readable.</summary>
    Highlight,

    /// <summary>Opaque white box that covers marks on a scan.</summary>
    Whiteout,
}

public enum SignatureKind
{
    Signature,
    Initials,
}

/// <summary>
/// Something the user added to a page. Positions and sizes are in PDF points measured from the top-left of the page
/// as displayed (after all rotation), y down. They're converted to PDF user space only on export, by
/// <see cref="Geometry.PageTransform"/>.
/// </summary>
/// <remarks>Closed, so a <c>switch</c> over item types that misses a case doesn't compile.</remarks>
public closed record Item(ItemId Id, PageId Page, double X, double Y)
{
    public PagePoint Position => new(X, Y);

    /// <summary>
    /// Set when the item was another app's comment, changed here (FS-954, A5): who added it and when. Null for
    /// everything added in Chainpen.
    /// </summary>
    public ItemOrigin? Origin { get; init; }

    /// <summary>
    /// FS-954: whiteout from a working copy another app saved anew. It's drawn into the page by then, so it can't be
    /// moved, resized or deleted; it stays an item so a final copy still removes what it covers.
    /// </summary>
    public bool IsFixed { get; init; }
}

/// <summary>Who added an item in another app, and when (its /T and /M), kept when it's changed in Chainpen.</summary>
public sealed record ItemOrigin(string Author, DateTimeOffset? Modified);

/// <summary>How the lines of a text item line up with each other (FS-952).</summary>
public enum TextAlign
{
    Left,
    Centre,
    Right,
}

/// <summary>
/// Typed text. Lines are separated by '\n'. Bold text is the same font drawn with an outline, so it measures the
/// same as regular text (FS-952); alignment lines up each line inside the width of the longest one.
/// </summary>
public sealed record TextItem(
    ItemId Id,
    PageId Page,
    double X,
    double Y,
    string Text,
    double FontSize,
    InkColor Color,
    bool IsBold = false,
    TextAlign Align = TextAlign.Left)
    : Item(Id, Page, X, Y)
{
    public const double DefaultFontSize = 12;

    /// <summary>
    /// The longest text one item holds. The working copy's reader refuses longer text, so the editor stops at the same
    /// length: otherwise a save would succeed and reopening it would lose every edit.
    /// </summary>
    public const int MaxLength = 10_000;

    public const double MinFontSize = 6;
    public const double MaxFontSize = 72;

    /// <summary>Line height as a multiple of the font size; screen and export share it.</summary>
    public const double LineHeight = 1.2;

    /// <summary>The width of bold's outline as a share of the font size, on screen and in the final copy.</summary>
    public const double BoldStroke = 0.05;

    public string[] Lines => Text.Split('\n');
}

/// <summary>A tick or cross, drawn in a square of <see cref="Size"/> points.</summary>
public sealed record MarkItem(ItemId Id, PageId Page, double X, double Y, MarkKind Kind, double Size, InkColor Color)
    : Item(Id, Page, X, Y)
{
    /// <summary>Suits a typical form checkbox.</summary>
    public const double DefaultSize = 14;
    public const double MinSize = 6;
    public const double MaxSize = 72;
}

/// <summary>A signature or initials image: PNG with a transparent background, cropped to the ink (FR-4.4).</summary>
public sealed record SignatureItem(ItemId Id, PageId Page, double X, double Y, SignatureKind Kind, SignatureImage Image, double Width, double Height)
    : Item(Id, Page, X, Y);

/// <summary>A picture pasted from another app (FR-7.14, FS-715): PNG, kept with its proportions.</summary>
public sealed record PictureItem(ItemId Id, PageId Page, double X, double Y, SignatureImage Image, double Width, double Height)
    : Item(Id, Page, X, Y)
{
    /// <summary>Pasted pictures start no wider than this, so a screenshot doesn't cover the whole page.</summary>
    public const double MaxStartWidth = 300;
}

/// <summary>
/// The image behind a signature or a pasted picture. Shared by every placed copy, so equality is by <see cref="Id"/>, not by bytes.
/// </summary>
public sealed record SignatureImage(Guid Id, ImmutableArray<byte> Png, int PixelWidth, int PixelHeight)
{
    public bool Equals(SignatureImage? other) => other is not null && other.Id == Id;

    public override int GetHashCode() => Id.GetHashCode();
}

/// <summary>
/// A rectangle, ellipse, line, arrow, highlight or whiteout in a box. Lines and arrows run from one corner of the box
/// to the opposite one; <see cref="FlipX"/> and <see cref="FlipY"/> say which.
/// </summary>
public sealed record ShapeItem(
    ItemId Id,
    PageId Page,
    double X,
    double Y,
    ShapeKind Kind,
    double Width,
    double Height,
    InkColor Color,
    double StrokeWidth,
    bool FlipX,
    bool FlipY) : Item(Id, Page, X, Y)
{
    public bool IsFilled => Kind is ShapeKind.Highlight or ShapeKind.Whiteout;

    public bool IsLine => Kind is ShapeKind.Line or ShapeKind.Arrow;
}

/// <summary>
/// Freehand pen strokes. Points are fractions (0–1) of <see cref="Width"/> and <see cref="Height"/>, so the drawing
/// scales with its box.
/// </summary>
public sealed record InkItem(
    ItemId Id,
    PageId Page,
    double X,
    double Y,
    double Width,
    double Height,
    ImmutableArray<ImmutableArray<PagePoint>> Strokes,
    InkColor Color,
    double StrokeWidth) : Item(Id, Page, X, Y)
{
    public const double DefaultStrokeWidth = 2;
    public const double MinStrokeWidth = 0.5;
    public const double MaxStrokeWidth = 20;

    // ImmutableArray compares by reference; compare the points so undo snapshots and tests behave.
    public bool Equals(InkItem? other) =>
        other is not null
        && base.Equals(other)
        && Width == other.Width
        && Height == other.Height
        && Color == other.Color
        && StrokeWidth == other.StrokeWidth
        && Strokes.Length == other.Strokes.Length
        && Strokes.Zip(other.Strokes).All(pair => pair.First.SequenceEqual(pair.Second));

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Width, Height, Strokes.Length);
}

/// <summary>
/// A comment or mark another app added to the PDF (FS-954), shown as that app drew it. Its box is where it is now on
/// the page as displayed; <see cref="Comment"/> says where the file has it, so a working copy can move it to match.
/// Removing the item removes the comment when the working copy is saved.
/// </summary>
public sealed record CommentItem(ItemId Id, PageId Page, double X, double Y, double Width, double Height, Comment Comment)
    : Item(Id, Page, X, Y)
{
    /// <summary>
    /// Whether it can be moved. A locked one can't; nor can the kinds whose shape a working copy can't move with it yet
    /// (a line's end points, a polygon's corners, text markup's areas and kinds Chainpen doesn't know).
    /// </summary>
    public bool CanMove => Comment.Access != CommentAccess.Locked
        && Comment.Kind is not (CommentKind.Line or CommentKind.Polygon or CommentKind.TextMarkup or CommentKind.Other);

    /// <summary>Whether it can be deleted: anything not locked.</summary>
    public bool CanDelete => Comment.Access != CommentAccess.Locked;

    /// <summary>The item for a comment where the file has it, on a page shown through <paramref name="transform"/>.</summary>
    public static CommentItem For(Comment comment, PageId page, Geometry.PageTransform transform)
    {
        ArgumentNullException.ThrowIfNull(comment);
        ArgumentNullException.ThrowIfNull(transform);
        PageRect box = transform.ToDisplay(comment.Rect);
        return new CommentItem(IdFor(comment, page), page, box.X, box.Y, box.Width, box.Height, comment);
    }

    /// <summary>
    /// The same id every time for one comment on one page: the comments are added to every undo step separately, and
    /// each must name the same item.
    /// </summary>
    internal static ItemId IdFor(Comment comment, PageId page)
    {
        Span<byte> key = stackalloc byte[24];
        page.Value.TryWriteBytes(key);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(key[16..], comment.SourcePage);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(key[20..], comment.Index);
        Span<byte> hash = stackalloc byte[32];
        System.Security.Cryptography.SHA256.HashData(key, hash);
        return new ItemId(new Guid(hash[..16]));
    }
}

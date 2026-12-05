using System.Globalization;

namespace Chainpen.Core.Model;

/// <summary>What kind of comment or mark another app added to a PDF (FS-954), as the app names it to people.</summary>
public enum CommentKind
{
    /// <summary>FreeText.</summary>
    TextBox,

    /// <summary>Ink.</summary>
    Drawing,

    /// <summary>Square.</summary>
    Rectangle,

    /// <summary>Circle.</summary>
    Ellipse,

    /// <summary>Line, with or without arrowheads.</summary>
    Line,

    Highlight,

    Stamp,

    /// <summary>Text: a note icon whose words show when it's opened. Chainpen reads it as a note (N6).</summary>
    StickyNote,

    /// <summary>Underline, StrikeOut and Squiggly.</summary>
    TextMarkup,

    /// <summary>Polygon and PolyLine.</summary>
    Polygon,

    /// <summary>Caret, FileAttachment, Sound, Redact and every other kind.</summary>
    Other,
}

/// <summary>What Chainpen lets people do with another app's comment (FS-954, A4).</summary>
public enum CommentAccess
{
    /// <summary>Moved, resized, recoloured and (for a text box) retyped, like anything added in Chainpen.</summary>
    CanChange,

    /// <summary>Moved or deleted, kept as it looks (a stamp).</summary>
    MoveOrDelete,

    /// <summary>Shown, its words read and copied, and deleted; changed only in the app it came from.</summary>
    ReadAndDelete,

    /// <summary>Whoever added it locked it: it can't be moved, changed or deleted.</summary>
    Locked,
}

/// <summary>
/// A comment or mark another app added to a page of the source document (FS-954). Links, form fields and pop-up
/// windows aren't comments, and Chainpen's own annotations are its items, so neither is one of these.
/// </summary>
/// <param name="SourcePage">The source page it's on.</param>
/// <param name="Index">Its position in the page's /Annots, as the file has it.</param>
/// <param name="Name">Its /NM, or empty: not every app gives one.</param>
/// <param name="Rect">Where it is, in PDF user space of its page.</param>
/// <param name="Author">Its /T, or empty.</param>
/// <param name="Modified">Its /M, when it can be read.</param>
/// <param name="Contents">Its /Contents: a text box's or a sticky note's words. Empty when there are none.</param>
/// <param name="IsLocked">Flagged Locked or ReadOnly by whoever added it.</param>
/// <param name="IsContentsLocked">Flagged LockedContents: it can be moved, but what it says can't change.</param>
public sealed record Comment(
    int SourcePage,
    int Index,
    string Name,
    CommentKind Kind,
    PdfBox Rect,
    string Author,
    DateTimeOffset? Modified,
    string Contents,
    bool IsLocked = false,
    bool IsContentsLocked = false)
{
    /// <summary>How it's drawn, for the kinds that can be changed; null when it couldn't be read.</summary>
    public CommentStyle? Style { get; init; }

    /// <summary>For a note (<see cref="CommentKind.StickyNote"/>), its replies and review state; null for other kinds.</summary>
    public NoteThread? Thread { get; init; }

    public CommentAccess Access => (IsLocked, IsContentsLocked, AccessFor(Kind)) switch
    {
        (true, _, _) => CommentAccess.Locked,
        (_, true, CommentAccess.CanChange) => CommentAccess.MoveOrDelete,
        // Chainpen's own items can't hold what these have, so they're kept as they look (FS-954).
        (_, _, CommentAccess.CanChange) when !CanBeItem => CommentAccess.MoveOrDelete,
        (_, _, var access) => access,
    };

    /// <summary>
    /// Whether one of Chainpen's own items can hold it: its style was read, and it isn't filled (Chainpen's shapes are
    /// outlines), a highlight of several areas, or a line or drawing without its points.
    /// </summary>
    private bool CanBeItem => Style is { } style && Kind switch
    {
        CommentKind.TextBox => true,
        CommentKind.Rectangle or CommentKind.Ellipse => !style.IsFilled,
        CommentKind.Highlight => style.Points.Count == 1,
        CommentKind.Line => style.Points.Count == 1 && style.Points[0].Count == 2,
        CommentKind.Drawing => style.Points.Count > 0,
        _ => false,
    };

    /// <summary>The kinds Chainpen has its own items for can be changed; stamps keep their look; the rest are shown.</summary>
    public static CommentAccess AccessFor(CommentKind kind) => kind switch
    {
        CommentKind.TextBox or CommentKind.Drawing or CommentKind.Rectangle or CommentKind.Ellipse or CommentKind.Line or CommentKind.Highlight
            => CommentAccess.CanChange,
        CommentKind.Stamp => CommentAccess.MoveOrDelete,
        _ => CommentAccess.ReadAndDelete,
    };
}

/// <summary>
/// How another app drew a comment Chainpen can change (FS-954, A5), read from the file so it can become one of
/// Chainpen's own items: its colour, line width, a text box's size, and its points in PDF user space (a line's two
/// ends, each pen stroke of a drawing, or a highlight's areas as four corners each).
/// </summary>
public sealed record CommentStyle(InkColor? Color, double StrokeWidth, bool IsFilled, double FontSize, IReadOnlyList<IReadOnlyList<PdfPoint>> Points, bool HasArrow)
{
    public bool Equals(CommentStyle? other) =>
        other is not null && Color == other.Color && StrokeWidth == other.StrokeWidth && IsFilled == other.IsFilled
        && FontSize == other.FontSize && HasArrow == other.HasArrow
        && Points.Count == other.Points.Count && Points.Zip(other.Points).All(pair => pair.First.SequenceEqual(pair.Second));

    public override int GetHashCode() => HashCode.Combine(Color, StrokeWidth, FontSize, Points.Count);
}

/// <summary>A point in PDF user space (y up).</summary>
public readonly record struct PdfPoint(double X, double Y);

/// <summary>Dates as PDF writes them (/M, /CreationDate): "D:YYYYMMDDHHmmSSOHH'mm'", every part after the year optional.</summary>
public static class PdfDate
{
    /// <summary>A date as PDF writes it, with its offset from UTC: "D:20261205140300+11'00'".</summary>
    public static string Format(DateTimeOffset when)
    {
        TimeSpan offset = when.Offset;
        char sign = offset < TimeSpan.Zero ? '-' : '+';
        offset = offset.Duration();
        return string.Create(CultureInfo.InvariantCulture, $"D:{when:yyyyMMddHHmmss}{sign}{offset.Hours:00}'{offset.Minutes:00}'");
    }

    public static DateTimeOffset? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string value = text.Trim();
        if (value.StartsWith("D:", StringComparison.Ordinal))
        {
            value = value[2..];
        }

        int position = 0;
        int Part(int digits, int fallback, int min, int max)
        {
            if (position + digits > value.Length || value.AsSpan(position, digits).ContainsAnyExceptInRange('0', '9'))
            {
                return fallback;
            }

            int number = int.Parse(value.AsSpan(position, digits), NumberStyles.None, CultureInfo.InvariantCulture);
            position += digits;
            return Math.Clamp(number, min, max);
        }

        if (value.Length < 4 || value.AsSpan(0, 4).ContainsAnyExceptInRange('0', '9'))
        {
            return null;
        }

        int year = Part(4, 0, 1, 9999), month = Part(2, 1, 1, 12), day = Part(2, 1, 1, 31);
        int hour = Part(2, 0, 0, 23), minute = Part(2, 0, 0, 59), second = Part(2, 0, 0, 59);
        TimeSpan offset = TimeSpan.Zero;
        if (position < value.Length && value[position] is '+' or '-')
        {
            int sign = value[position] == '-' ? -1 : 1;
            position++;
            int hours = Part(2, 0, 0, 14);
            if (position < value.Length && value[position] == '\'')
            {
                position++;
            }

            int minutes = Part(2, 0, 0, 59);
            offset = new TimeSpan(sign * hours, sign * minutes, 0);
        }

        day = Math.Min(day, DateTime.DaysInMonth(year, month));
        return new DateTimeOffset(year, month, day, hour, minute, second, offset);
    }
}

using Chainpen.Core.Geometry;
using Chainpen.Core.Model;

namespace Chainpen.Core.Editing;

/// <summary>
/// Another app's comment becoming one of Chainpen's own items when it's changed (FS-954, A5): a text box becomes text,
/// a rectangle, ellipse, line or highlight a shape, and a drawing a pen drawing, where the comment is now, with its
/// colour and width. From then on Chainpen draws it, and the comment's annotation is replaced by Chainpen's. It keeps
/// its id, so it stays selected, and who added it.
/// </summary>
public static class CommentChanges
{
    // A text box's words start a little inside its box.
    private const double TextBoxInset = 2;

    /// <summary>The item the comment becomes, or null if it can't be changed.</summary>
    public static Item? ToItem(CommentItem item, PageTransform transform)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(transform);
        Comment comment = item.Comment;
        if (comment.Access != CommentAccess.CanChange || comment.Style is not { } style)
        {
            return null;
        }

        // Points are where the file has them; the item may have moved since.
        PageRect original = transform.ToDisplay(comment.Rect);
        double dx = item.X - original.X, dy = item.Y - original.Y;
        PagePoint Place(PdfPoint point)
        {
            PagePoint shown = transform.ToDisplay(point.X, point.Y);
            return new PagePoint(shown.X + dx, shown.Y + dy);
        }

        InkColor colour = style.Color ?? InkColor.Black;
        double width = Math.Clamp(style.StrokeWidth, InkItem.MinStrokeWidth, InkItem.MaxStrokeWidth);
        Item? result = comment.Kind switch
        {
            CommentKind.TextBox => new TextItem(
                item.Id,
                item.Page,
                item.X + TextBoxInset,
                item.Y + TextBoxInset,
                comment.Contents.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'),
                Math.Clamp(Math.Round(style.FontSize, 1), TextItem.MinFontSize, TextItem.MaxFontSize),
                colour),
            CommentKind.Rectangle or CommentKind.Ellipse => new ShapeItem(
                item.Id,
                item.Page,
                item.X + (width / 2),
                item.Y + (width / 2),
                comment.Kind == CommentKind.Ellipse ? ShapeKind.Ellipse : ShapeKind.Rectangle,
                Math.Max(1, item.Width - width),
                Math.Max(1, item.Height - width),
                colour,
                width,
                FlipX: false,
                FlipY: false),
            CommentKind.Highlight => Highlight(item, style.Points[0].Select(Place).ToList(), colour),
            CommentKind.Line => ItemGeometry.MakeShape(
                item.Id,
                item.Page,
                style.HasArrow ? ShapeKind.Arrow : ShapeKind.Line,
                Place(style.Points[0][0]),
                Place(style.Points[0][1]),
                colour,
                width),
            CommentKind.Drawing => ItemGeometry.MakeInk(
                item.Id,
                item.Page,
                [.. style.Points.Select(stroke => (IReadOnlyList<PagePoint>)[.. stroke.Select(Place)])],
                colour,
                width),
            _ => null,
        };
        return result is null ? null : result with { Origin = new ItemOrigin(comment.Author, comment.Modified) };
    }

    private static ShapeItem Highlight(CommentItem item, List<PagePoint> corners, InkColor colour)
    {
        double left = corners.Min(point => point.X), top = corners.Min(point => point.Y);
        double right = corners.Max(point => point.X), bottom = corners.Max(point => point.Y);
        return new ShapeItem(item.Id, item.Page, left, top, ShapeKind.Highlight, right - left, bottom - top, colour, 1, FlipX: false, FlipY: false);
    }

    /// <summary>
    /// The document with every changeable comment among <paramref name="ids"/> made an item, ready for a change only
    /// items take: a colour, a size, a resize or new words.
    /// </summary>
    public static DocumentState MakeItems(DocumentState document, IReadOnlySet<ItemId> ids, Func<PageId, PageTransform?> transform)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(transform);
        return document.WithItems(document.Items.ConvertAll(item =>
            ids.Contains(item.Id) && item is CommentItem comment && transform(comment.Page) is { } pageTransform && ToItem(comment, pageTransform) is { } changed
                ? changed
                : item));
    }
}

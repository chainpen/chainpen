using Chainpen.App.Localization;
using Chainpen.Core.Model;

namespace Chainpen.App.ViewModels;

/// <summary>How other apps' comments are named to people (FS-954): never "annotation".</summary>
public static class CommentWords
{
    public static string KindName(CommentKind kind) => kind switch
    {
        CommentKind.TextBox => Strings.Comment_TextBox,
        CommentKind.Drawing => Strings.Comment_Drawing,
        CommentKind.Rectangle => Strings.Comment_Rectangle,
        CommentKind.Ellipse => Strings.Comment_Ellipse,
        CommentKind.Line => Strings.Comment_Line,
        CommentKind.Highlight => Strings.Comment_Highlight,
        CommentKind.Stamp => Strings.Comment_Stamp,
        CommentKind.StickyNote => Strings.Comment_StickyNote,
        CommentKind.TextMarkup => Strings.Comment_TextMarkup,
        CommentKind.Polygon => Strings.Comment_Polygon,
        _ => Strings.Comment_Other,
    };

    /// <summary>What can be done with a kind of comment; another app's note is a note here, so it can be answered (N6).</summary>
    public static string AccessName(CommentKind kind, CommentAccess access) =>
        kind == CommentKind.StickyNote && access != CommentAccess.Locked ? Strings.Comment_ReplyOrResolve : AccessName(access);

    public static string AccessName(CommentAccess access) => access switch
    {
        CommentAccess.CanChange => Strings.Comment_CanChange,
        CommentAccess.MoveOrDelete => Strings.Comment_MoveOrDelete,
        CommentAccess.ReadAndDelete => Strings.Comment_ReadAndDelete,
        _ => Strings.Comment_Locked,
    };

    /// <summary>One row per kind and what can be done with it, in the order they first appear (A4, A10).</summary>
    public static IReadOnlyList<(CommentKind Kind, CommentAccess Access, int Count)> Summary(IEnumerable<Comment> comments) =>
    [
        .. comments
            .GroupBy(comment => (comment.Kind, comment.Access))
            .Select(group => (group.Key.Kind, group.Key.Access, group.Count())),
    ];
}

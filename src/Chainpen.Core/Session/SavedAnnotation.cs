using System.Globalization;
using Chainpen.Core.Model;

namespace Chainpen.Core.Session;

/// <summary>
/// The standard PDF annotation an item was saved as in a working copy (FS-954), so other apps can change it. The
/// record keeps it beside the item: <see cref="Name"/> is the annotation's /NM, and <see cref="Rect"/> where it was, so
/// a change made elsewhere can be told from a move.
/// </summary>
/// <param name="Name">The annotation's /NM.</param>
/// <param name="Rect">Its /Rect when saved, in PDF user space of the saved page.</param>
public readonly record struct SavedAnnotation(string Name, PdfBox Rect)
{
    /// <summary>Every name Chainpen gives starts with this, so its own annotations can be told from other apps'.</summary>
    public const string NamePrefix = "chainpen-";

    /// <summary>The /NM an item's annotation gets: the prefix and the item's id, so it's unique and stable across saves.</summary>
    public static string NameFor(ItemId item) => NamePrefix + item.ToString();

    /// <summary>Rounded to a hundredth of a point, as the record stores it, so saving and reading agree exactly.</summary>
    public static PdfBox Rounded(PdfBox rect) =>
        new(Round(rect.Left), Round(rect.Bottom), Round(rect.Right), Round(rect.Top));

    private static double Round(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Name} [{Rect.Left} {Rect.Bottom} {Rect.Right} {Rect.Top}]");
}

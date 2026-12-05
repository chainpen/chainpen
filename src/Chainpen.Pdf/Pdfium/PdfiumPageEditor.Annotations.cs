using Chainpen.Core.Model;
using static Chainpen.Pdf.Pdfium.PdfiumNative;

namespace Chainpen.Pdf.Pdfium;

/// <summary>
/// A markup annotation for PDFium to make (FS-954). PDFium builds appearances from page objects only for stamps and
/// ink, so every annotation starts as one of those; <c>AnnotationFinisher</c> then gives it its real subtype and the
/// keys PDFium has no setter for.
/// </summary>
/// <param name="Name">The annotation's /NM, which Chainpen's record refers to.</param>
/// <param name="Rect">Where it is, in PDF user space.</param>
/// <param name="IsInk">Made as ink (with <paramref name="InkList"/>) rather than as a stamp.</param>
/// <param name="IsLocked">Flagged Locked, so other apps don't let it be moved or changed (a signature).</param>
/// <param name="Contents">The /Contents other apps show and edit, such as a text box's words.</param>
/// <param name="Color">The /C colour other apps offer to change.</param>
/// <param name="InkList">Each pen stroke's points in user space, for ink.</param>
/// <param name="Subtype">The subtype it's finished as, such as "FreeText"; null to stay a stamp or ink.</param>
/// <param name="ExtraKeys">Dictionary entries PDFium can't set, written in when it's finished, such as "/L[0 0 9 9]".</param>
public sealed record AnnotationSpec(
    string Name,
    PdfBox Rect,
    bool IsInk = false,
    bool IsLocked = false,
    string? Contents = null,
    (byte R, byte G, byte B)? Color = null,
    IReadOnlyList<IReadOnlyList<(float X, float Y)>>? InkList = null,
    string? Subtype = null,
    string ExtraKeys = "",
    string? Author = null,
    int? Flags = null)
{
    /// <summary>
    /// The private key holding room for <see cref="ExtraKeys"/> and a longer subtype until the annotation is finished.
    /// Its value starts with <see cref="Name"/>, so the finisher can find each one.
    /// </summary>
    public const string PendingKey = "ChainpenPending";

    // Room beyond the extra keys: the longest subtype name Chainpen uses ("Highlight") against the shortest PDFium
    // starts with ("Ink"), with some to spare.
    private const int SubtypeRoom = 16;

    /// <summary>
    /// A reference to another annotation of the same save, by name, for <see cref="ExtraKeys"/> (a note's /Popup, a
    /// reply's /IRT): the finisher replaces it with the object's "N 0 R". The name is either another spec's or a target
    /// marked on an existing annotation.
    /// </summary>
    public static string Ref(string name) => "{ref:" + name + "}";

    /// <summary>The placeholder value: the name, then filler enough for the entries and the subtype.</summary>
    public string PendingValue => Name + new string('x', ExtraKeys.Length + SubtypeRoom);
}

public sealed partial class PdfiumPageEditor
{
    /// <summary>
    /// Adds an annotation whose appearance is the objects <paramref name="draw"/> adds, placed in page space as they'd
    /// be on the page itself.
    /// </summary>
    public void AddAnnotation(AnnotationSpec spec, Action<PdfiumPageEditor> draw)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(draw);
        if (_annotation != 0)
        {
            throw new InvalidOperationException("An annotation can't hold another annotation.");
        }

        nint annotation = FPDFPage_CreateAnnot(_page, spec.IsInk ? FPDF_ANNOT_INK : FPDF_ANNOT_STAMP);
        Check(annotation != 0, "create an annotation");
        try
        {
            var rect = new FsRectF { Left = (float)spec.Rect.Left, Bottom = (float)spec.Rect.Bottom, Right = (float)spec.Rect.Right, Top = (float)spec.Rect.Top };
            Check(FPDFAnnot_SetRect(annotation, rect), "place the annotation");
            int flags = spec.Flags ?? (FPDF_ANNOT_FLAG_PRINT | (spec.IsLocked ? FPDF_ANNOT_FLAG_LOCKED : 0));
            Check(FPDFAnnot_SetFlags(annotation, flags), "set the annotation's flags");
            SetString(annotation, "NM", spec.Name);
            SetString(annotation, AnnotationSpec.PendingKey, spec.PendingValue);
            if (spec.Contents is { } contents)
            {
                SetString(annotation, "Contents", contents);
            }

            if (spec.Author is { Length: > 0 } author)
            {
                SetString(annotation, "T", author);
            }

            // Before the appearance exists: PDFium won't set a colour after.
            if (spec.Color is { } color)
            {
                Check(FPDFAnnot_SetColor(annotation, FPDFANNOT_COLORTYPE_Color, color.R, color.G, color.B, 255), "set the annotation's colour");
            }

            foreach (IReadOnlyList<(float X, float Y)> stroke in spec.InkList ?? [])
            {
                AddInkStroke(annotation, stroke);
            }

            draw(new PdfiumPageEditor(_document, _page, annotation));
        }
        finally
        {
            FPDFPage_CloseAnnot(annotation);
        }
    }

    internal static unsafe void SetString(nint annotation, string key, string value)
    {
        fixed (char* text = value)
        {
            Check(FPDFAnnot_SetStringValue(annotation, key, text), $"set the annotation's /{key}");
        }
    }

    private static unsafe void AddInkStroke(nint annotation, IReadOnlyList<(float X, float Y)> stroke)
    {
        if (stroke.Count == 0)
        {
            return;
        }

        var points = new FsPointF[stroke.Count];
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = new FsPointF { X = stroke[i].X, Y = stroke[i].Y };
        }

        fixed (FsPointF* first = points)
        {
            Check(FPDFAnnot_AddInkStroke(annotation, first, (nuint)points.Length) >= 0, "add a pen stroke to the annotation");
        }
    }
}

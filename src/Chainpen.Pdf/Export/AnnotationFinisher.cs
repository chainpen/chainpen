using System.Text;
using System.Text.RegularExpressions;
using Chainpen.Pdf.Pdfium;

namespace Chainpen.Pdf.Export;

/// <summary>
/// Gives the annotations of a working copy their real subtype and the entries PDFium has no setter for (FS-954).
/// PDFium builds an appearance from page objects (with the fonts and images it needs) only for stamps and ink, so every
/// annotation is made as one of those, holding room for what's missing in a private placeholder entry. Here, in the
/// update PDFium just saved, each placeholder is replaced by those entries and the subtype changed, padded with spaces
/// so the object keeps its length and the cross-reference table still holds.
/// </summary>
internal static partial class AnnotationFinisher
{
    /// <param name="pdf">A file PDFium saved incrementally, with the annotations in its update.</param>
    /// <param name="baseLength">Where PDFium's update starts; nothing before it is touched.</param>
    public static byte[] Finish(byte[] pdf, int baseLength, IReadOnlyList<AnnotationSpec> specs)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        ArgumentNullException.ThrowIfNull(specs);
        if (specs.Count == 0)
        {
            return pdf;
        }

        byte[] result = (byte[])pdf.Clone();
        // Latin-1 maps each byte to one character, so positions in the text are positions in the file.
        string text = Encoding.Latin1.GetString(pdf);
        foreach (AnnotationSpec spec in specs)
        {
            Finish(result, text, baseLength, spec);
        }

        // Only Chainpen's own: a file can bring a placeholder of its own along, which is none of this save's business.
        string update = Encoding.Latin1.GetString(result, baseLength, result.Length - baseLength);
        if (specs.Any(spec => update.Contains($"({spec.Name}x", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("An annotation in the working copy wasn't finished.");
        }

        return result;
    }

    private static void Finish(byte[] result, string text, int baseLength, AnnotationSpec spec)
    {
        var pending = new Regex($@"/{AnnotationSpec.PendingKey}\s*\({Regex.Escape(spec.Name)}x+\)", RegexOptions.CultureInvariant);
        Match placeholder = pending.Match(text, baseLength);
        if (!placeholder.Success || pending.Count(text.AsSpan(baseLength)) != 1)
        {
            throw new InvalidOperationException($"The annotation {spec.Name} isn't in the saved update exactly once.");
        }

        int objectStart = text.LastIndexOf(" obj", placeholder.Index, StringComparison.Ordinal);
        int objectEnd = text.IndexOf("endobj", placeholder.Index, StringComparison.Ordinal);
        if (objectStart < baseLength || objectEnd < 0)
        {
            throw new InvalidOperationException($"The annotation {spec.Name} isn't a whole object.");
        }

        MatchCollection subtypes = SubtypeEntry().Matches(text[..objectEnd], objectStart);
        if (subtypes.Count != 1)
        {
            throw new InvalidOperationException($"The annotation {spec.Name} has {subtypes.Count} subtypes.");
        }

        Group subtype = subtypes[0].Groups["name"];
        string newSubtype = spec.Subtype ?? subtype.Value;
        int room = placeholder.Length - spec.ExtraKeys.Length - (newSubtype.Length - subtype.Length);
        if (room < 0)
        {
            throw new InvalidOperationException($"The annotation {spec.Name} has too little room for its entries.");
        }

        // Both edits stay inside this one object, and together keep its length.
        (int Start, int Length, string Text)[] edits =
        [
            (subtype.Index, subtype.Length, newSubtype),
            (placeholder.Index, placeholder.Length, spec.ExtraKeys + new string(' ', room)),
        ];
        int from = Math.Min(subtype.Index, placeholder.Index);
        int to = Math.Max(subtype.Index + subtype.Length, placeholder.Index + placeholder.Length);
        var span = new StringBuilder(text, from, to - from, to - from + 16);
        foreach ((int start, int length, string replacement) in edits.OrderByDescending(edit => edit.Start))
        {
            span.Remove(start - from, length).Insert(start - from, replacement);
        }

        byte[] bytes = Encoding.Latin1.GetBytes(span.ToString());
        if (bytes.Length != to - from)
        {
            throw new InvalidOperationException($"Finishing the annotation {spec.Name} changed its length.");
        }

        bytes.CopyTo(result, from);
    }

    [GeneratedRegex(@"/Subtype\s*/(?<name>Stamp|Ink)(?![A-Za-z0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex SubtypeEntry();
}

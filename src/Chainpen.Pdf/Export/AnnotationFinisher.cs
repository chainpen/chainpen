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
    /// <param name="targets">
    /// Names marked with <see cref="Core.Session.AnnotationKeys.TargetKeyName"/> on existing annotations (other apps'
    /// notes) that specs refer to; each mark is blanked out once its object is known.
    /// </param>
    public static byte[] Finish(byte[] pdf, int baseLength, IReadOnlyList<AnnotationSpec> specs, IReadOnlyCollection<string>? targets = null)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        ArgumentNullException.ThrowIfNull(specs);
        targets ??= [];
        if (specs.Count == 0 && targets.Count == 0)
        {
            return pdf;
        }

        byte[] result = (byte[])pdf.Clone();
        // Latin-1 maps each byte to one character, so positions in the text are positions in the file.
        string text = Encoding.Latin1.GetString(pdf);

        // Where each annotation is, so references between them can be written as "N G R".
        var references = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (AnnotationSpec spec in specs)
        {
            var pending = new Regex($@"/{AnnotationSpec.PendingKey}\s*\({Regex.Escape(spec.Name)}x+\)", RegexOptions.CultureInvariant);
            Match placeholder = pending.Match(text, baseLength);
            if (placeholder.Success)
            {
                references[spec.Name] = ObjectReference(text, placeholder.Index, baseLength, spec.Name);
            }
        }

        foreach (string target in targets)
        {
            var mark = new Regex($@"/{Core.Session.AnnotationKeys.TargetKeyName}\s*\({Regex.Escape(target)}\)", RegexOptions.CultureInvariant);
            MatchCollection marks = mark.Matches(text, baseLength);
            if (marks.Count != 1)
            {
                throw new InvalidOperationException($"The note {target} isn't in the saved update exactly once.");
            }

            references[target] = ObjectReference(text, marks[0].Index, baseLength, target);
            Encoding.Latin1.GetBytes(new string(' ', marks[0].Length)).CopyTo(result, marks[0].Index);
        }

        foreach (AnnotationSpec spec in specs)
        {
            Finish(result, text, baseLength, spec with { ExtraKeys = Resolve(spec.ExtraKeys, references) });
        }

        // Only Chainpen's own: a file can bring a placeholder of its own along, which is none of this save's business.
        string update = Encoding.Latin1.GetString(result, baseLength, result.Length - baseLength);
        if (specs.Any(spec => update.Contains($"({spec.Name}x", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("An annotation in the working copy wasn't finished.");
        }

        return result;
    }

    /// <summary>Replaces each <see cref="AnnotationSpec.Ref"/> with the object it names.</summary>
    private static string Resolve(string keys, Dictionary<string, string> references) =>
        ReferenceToken().Replace(keys, match => references.TryGetValue(match.Groups["name"].Value, out string? reference)
            ? reference
            : throw new InvalidOperationException($"The annotation {match.Groups["name"].Value} was referred to but not saved."));

    /// <summary>"N G R" for the object that holds the text at <paramref name="at"/>.</summary>
    private static string ObjectReference(string text, int at, int baseLength, string name)
    {
        int objectStart = text.LastIndexOf(" obj", at, StringComparison.Ordinal);
        if (objectStart < baseLength || text.IndexOf("endobj", objectStart, StringComparison.Ordinal) < at)
        {
            throw new InvalidOperationException($"The annotation {name} isn't a whole object.");
        }

        Match header = ObjectHeader().Match(text[Math.Max(baseLength, objectStart - 24)..(objectStart + 4)]);
        return header.Success
            ? $"{header.Groups["number"].Value} {header.Groups["generation"].Value} R"
            : throw new InvalidOperationException($"The annotation {name} has no object number.");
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

    [GeneratedRegex(@"\{ref:(?<name>[^}]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceToken();

    [GeneratedRegex(@"(?<number>\d+)\s+(?<generation>\d+)\s+obj$", RegexOptions.CultureInvariant)]
    private static partial Regex ObjectHeader();
}

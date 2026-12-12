using System.Collections.Immutable;

namespace Chainpen.Core.Model;

/// <summary>
/// One word, or piece of one, read from a scanned page (FS-953), with its box as a share of the page's width and height
/// from its top-left corner, as the page was shown when it was read. Words are split from the punctuation around them
/// so each has its own box; <paramref name="JoinsPrevious"/> marks a piece with no space before it, so "$120.00" still
/// reads as one word.
/// </summary>
public sealed record ReadWord(string Text, double Left, double Top, double Width, double Height, bool JoinsPrevious = false)
{
    /// <summary>The longest word kept; the working copy's reader refuses longer.</summary>
    public const int MaxLength = 200;
}

/// <summary>
/// The text read from one source page (FS-953): its words in reading order, and the extra turn the page was read at
/// on top of its own /Rotate (sideways scans are read upright). No words means it was read and none were found.
/// </summary>
public sealed record ReadTextPage(Rotation Turn, ImmutableArray<ReadWord> Words)
{
    /// <summary>The most words kept for a page; the working copy's reader refuses more.</summary>
    public const int MaxWords = 20_000;

    public bool Equals(ReadTextPage? other) => other is not null && Turn == other.Turn && Words.SequenceEqual(other.Words);

    public override int GetHashCode() => HashCode.Combine(Turn, Words.Length);
}

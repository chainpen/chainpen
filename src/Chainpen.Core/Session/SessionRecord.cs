using System.Collections.Immutable;
using System.Security.Cryptography;
using Chainpen.Core.Model;

namespace Chainpen.Core.Session;

/// <summary>
/// The editable record stored inside a working copy (FR-9.1): the page list and every item, plus fingerprints that
/// show whether the file was changed by another app since Chainpen saved it (FR-9.6). Format in docs/FILE-FORMAT.md.
/// </summary>
/// <param name="Base">The clean original: the first <see cref="ByteStamp.Length"/> bytes of the file (FR-9.2).</param>
/// <param name="Content">The file as Chainpen saved it, up to where the session update starts.</param>
/// <param name="SourcePageCount">Pages in the clean original, so page references can be checked before use.</param>
public sealed record SessionRecord(ByteStamp Base, ByteStamp Content, int SourcePageCount, DocumentState Document)
{
    /// <summary>
    /// Version 4 adds text read from scanned pages (FS-953), and is only written when there is some. Version 3 added
    /// notes and the threads of other apps' notes; version 2 (FS-954, FS-977) each item's annotation. Versions 1 to 3
    /// still open; version 1's pictures, added without a version change, are read too.
    /// </summary>
    public const int CurrentVersion = ReadTextVersion;

    /// <summary>The version that added read text: a record with none is written as the version before.</summary>
    public const int ReadTextVersion = 4;

    /// <summary>The oldest version still read.</summary>
    public const int OldestReadVersion = 1;

    /// <summary>
    /// The standard annotation each item was saved as (FS-954), by item. Whiteout, items under a whiteout, and every
    /// item in a version 1 record have none.
    /// </summary>
    public ImmutableDictionary<ItemId, SavedAnnotation> Annotations { get; init; } = ImmutableDictionary<ItemId, SavedAnnotation>.Empty;

    /// <summary>
    /// The version it was read as. A version 1 record has no <see cref="CommentItem"/>s: other apps' comments in its
    /// clean original weren't Chainpen's to keep track of yet, so they're all still there.
    /// </summary>
    public int Version { get; init; } = CurrentVersion;
}

/// <summary>The length and SHA-256 of a prefix of a file.</summary>
public readonly record struct ByteStamp(long Length, string Sha256)
{
    public static ByteStamp Of(ReadOnlySpan<byte> bytes) => new(bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));

    /// <summary>Whether <paramref name="file"/> starts with exactly the bytes this stamp describes.</summary>
    public bool MatchesPrefixOf(ReadOnlySpan<byte> file) =>
        Length > 0 && Length <= file.Length && Of(file[..(int)Length]).Sha256 == Sha256;
}

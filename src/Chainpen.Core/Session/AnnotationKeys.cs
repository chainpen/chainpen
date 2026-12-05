using System.Text.Json;
using Chainpen.Core.Model;

namespace Chainpen.Core.Session;

/// <summary>
/// What Chainpen writes on its own annotations so it can find its items again after an app that drops /NM and the
/// record's trailer key has saved the file (FS-954, A11: macOS PDFKit, which Preview saves through, keeps private keys
/// on annotations, and nothing else of Chainpen's). Each item's annotation carries <see cref="ItemKey"/>, the item as
/// the record has it; one hidden annotation carries <see cref="RecordKey"/>, the whole record. Both are base64, so
/// they survive as plain ASCII strings. Both are read as untrusted: size-limited and parsed strictly.
/// </summary>
public static class AnnotationKeys
{
    /// <summary>The private key on each of Chainpen's annotations.</summary>
    public const string ItemKeyName = "ChainpenItem";

    /// <summary>
    /// The private key on each reply and review state Chainpen writes for a note: that annotation's own /NM, so it's still
    /// known as Chainpen's after an app drops /NM.
    /// </summary>
    public const string PartKeyName = "ChainpenPart";

    /// <summary>
    /// A private key Chainpen puts on another app's note while it saves, so its replies can point at it; it's blanked
    /// out before the file is written.
    /// </summary>
    public const string TargetKeyName = "ChainpenTarget";

    /// <summary>The private key on the hidden annotation that carries the record.</summary>
    public const string RecordKeyName = "ChainpenRecord";

    /// <summary>The /NM of the hidden annotation that carries the record.</summary>
    public const string RecordAnnotationName = SavedAnnotation.NamePrefix + "record";

    // An item's key holds at most its pen strokes; more than this isn't Chainpen's.
    private const int MaxItemKeyLength = 4 * 1024 * 1024;

    /// <summary>The item as the record writes it, as UTF-8 JSON in base64.</summary>
    public static string ItemKey(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Convert.ToBase64String(SessionJson.WriteItem(item));
    }

    /// <summary>The id in an item key, or null when the key isn't one Chainpen wrote.</summary>
    public static ItemId? ItemIdFromKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > MaxItemKeyLength)
        {
            return null;
        }

        try
        {
            using JsonDocument json = JsonDocument.Parse(Convert.FromBase64String(key), new JsonDocumentOptions { MaxDepth = 6 });
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("id", out JsonElement id)
                && id.ValueKind == JsonValueKind.String
                && Guid.TryParseExact(id.GetString(), "N", out Guid value)
                ? new ItemId(value)
                : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The record compressed, in base64. Its fingerprints are the clean original's: the content it would describe
    /// doesn't exist yet when it's written, and a file it's read back from has been saved anew anyway.
    /// </summary>
    public static string RecordKey(ByteStamp original, int sourcePageCount, DocumentState document, IReadOnlyDictionary<ItemId, SavedAnnotation> annotations)
    {
        var record = new SessionRecord(original, original, sourcePageCount, document)
        {
            Annotations = System.Collections.Immutable.ImmutableDictionary.CreateRange(annotations),
        };
        return Convert.ToBase64String(SessionStore.Compress(SessionJson.Write(record)));
    }

    /// <summary>Reads the record from its key, or throws <see cref="SessionFormatException"/> if anything about it is wrong.</summary>
    public static SessionRecord RecordFromKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length > ((SessionJson.MaxRecordBytes / 3) + 1) * 4)
        {
            throw new SessionFormatException("The record is too large.");
        }

        byte[] compressed;
        try
        {
            compressed = Convert.FromBase64String(key);
        }
        catch (FormatException ex)
        {
            throw new SessionFormatException("The record isn't base64.", ex);
        }

        byte[] json;
        try
        {
            json = SessionStore.Decompress(compressed);
        }
        catch (InvalidDataException ex)
        {
            throw new SessionFormatException("The record isn't compressed as expected.", ex);
        }

        return SessionJson.Read(json);
    }
}

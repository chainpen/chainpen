using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Chainpen.Core.Model;

namespace Chainpen.Core.Session;

/// <summary>
/// Writes and strictly reads the editable record as JSON (FR-9.5). The reader treats its input as untrusted: unknown
/// or missing properties, wrong types, out-of-range numbers, dangling references and oversized data all reject the
/// whole record, so a damaged or tampered record is ignored rather than half-applied.
/// </summary>
public static class SessionJson
{
    public const string FormatName = "chainpen-session";

    /// <summary>Larger records are rejected before parsing.</summary>
    public const int MaxRecordBytes = 64 * 1024 * 1024;

    public const int MaxPages = 10_000;
    public const int MaxItems = 100_000;
    public const int MaxTextLength = TextItem.MaxLength;
    public const int MaxInkPoints = 200_000;
    public const int MaxImageBytes = 8 * 1024 * 1024;

    /// <summary>
    /// The most pixels a picture may decode to, as for opened photos (ImageToPdf.MaxDecodePixels): a few megabytes of
    /// PNG can otherwise claim billions of pixels and use up all the memory when drawn.
    /// </summary>
    public const long MaxImagePixels = 50_000_000;

    // Generous bounds for coordinates and sizes; real pages are at most 14,400 pt (PDF's limit).
    private const double MaxCoordinate = 100_000;

    /// <summary>
    /// Checks the size in the PNG's own header (its first chunk, IHDR), which is what a decoder allocates for, not the
    /// size the record states.
    /// </summary>
    private static void CheckPngSize(byte[] png)
    {
        // Signature (8), then the header chunk: length (4), "IHDR" (4), width (4), height (4).
        if (png.Length < 24 || !png.AsSpan(12, 4).SequenceEqual("IHDR"u8))
        {
            throw new SessionFormatException("A picture's PNG has no header.");
        }

        long width = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16));
        long height = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20));
        if (width == 0 || height == 0 || width * height > MaxImagePixels)
        {
            throw new SessionFormatException($"A picture is {width} × {height} pixels, more than Chainpen opens.");
        }
    }

    // Room kept in a record for everything that isn't a picture: pages, text, drawings and field values.
    private const long ReservedForTheRest = 8 * 1024 * 1024;

    /// <summary>
    /// Whether a document could take this picture and still be read back from its working copy. The reader turns away
    /// a picture over <see cref="MaxImageBytes"/> and a record over <see cref="MaxRecordBytes"/>, and pictures (stored
    /// as base64, a third larger than their PNG) are nearly all of a record; so a picture that doesn't fit has to be
    /// refused when it's added, not found out about when the saved file won't open for editing.
    /// </summary>
    public static bool HasRoomFor(DocumentState document, SignatureImage picture)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(picture);
        if (picture.Png.Length > MaxImageBytes)
        {
            return false;
        }

        long pngBytes = picture.Png.Length;
        foreach (SignatureImage image in ImagesOf(document))
        {
            pngBytes += image == picture ? 0 : image.Png.Length;
        }

        return (pngBytes + 2) / 3 * 4 <= MaxRecordBytes - ReservedForTheRest;
    }

    /// <summary>Each signature and picture in the document once, however many times it's placed.</summary>
    private static List<SignatureImage> ImagesOf(DocumentState document) =>
    [
        .. document.Items
            .Select(item => item switch { SignatureItem signature => signature.Image, PictureItem picture => picture.Image, _ => null })
            .OfType<SignatureImage>()
            .Distinct(),
    ];

    private static readonly byte[] s_pngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static byte[] Write(SessionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("format", FormatName);
            // Version 4 only adds read text, so a record without any stays version 3 for Chainpen versions before it.
            json.WriteNumber("version", record.Document.ReadText.IsEmpty ? SessionRecord.ReadTextVersion - 1 : SessionRecord.ReadTextVersion);
            WriteStamp(json, "base", record.Base);
            WriteStamp(json, "content", record.Content);
            json.WriteNumber("sourcePageCount", record.SourcePageCount);

            json.WriteStartArray("pages");
            foreach (PageEntry page in record.Document.Pages)
            {
                json.WriteStartObject();
                json.WriteString("id", page.Id.ToString());
                json.WriteNumber("source", page.SourceIndex);
                json.WriteNumber("rotation", page.Rotation.Degrees);
                json.WriteEndObject();
            }

            json.WriteEndArray();

            List<SignatureImage> images = ImagesOf(record.Document);
            json.WriteStartArray("images");
            foreach (SignatureImage image in images)
            {
                json.WriteStartObject();
                json.WriteString("id", image.Id.ToString("N", CultureInfo.InvariantCulture));
                json.WriteBase64String("png", image.Png.AsSpan());
                json.WriteNumber("pixelWidth", image.PixelWidth);
                json.WriteNumber("pixelHeight", image.PixelHeight);
                json.WriteEndObject();
            }

            json.WriteEndArray();

            json.WriteStartArray("items");
            foreach (Item item in record.Document.Items)
            {
                WriteItem(json, item, record.Annotations.TryGetValue(item.Id, out SavedAnnotation annotation) ? annotation : null);
            }

            json.WriteEndArray();

            // FS-954: source pages whose comments from other apps are items. Left out when there are none.
            if (!record.Document.CommentPages.IsEmpty)
            {
                json.WriteStartArray("commentPages");
                foreach (int page in record.Document.CommentPages)
                {
                    json.WriteNumberValue(page);
                }

                json.WriteEndArray();
            }

            // FS-950: values typed into the PDF's own form fields. Left out when there are none.
            if (!record.Document.Fields.IsEmpty)
            {
                json.WriteStartArray("fields");
                foreach ((string name, string value) in record.Document.Fields)
                {
                    json.WriteStartObject();
                    json.WriteString("name", name);
                    json.WriteString("value", value);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
            }

            // FS-953 (version 4): text read from scanned pages, so they aren't read again. Left out when there's none.
            if (!record.Document.ReadText.IsEmpty)
            {
                json.WriteStartArray("readText");
                foreach ((int source, ReadTextPage page) in record.Document.ReadText)
                {
                    json.WriteStartObject();
                    json.WriteNumber("source", source);
                    json.WriteNumber("turn", page.Turn.Degrees);
                    json.WriteStartArray("words");
                    foreach (ReadWord word in page.Words)
                    {
                        // [text, left, top, width, height] and true for a piece joined to the one before: compact, as
                        // a scanned page can have thousands of words.
                        json.WriteStartArray();
                        json.WriteStringValue(word.Text);
                        json.WriteNumberValue(Math.Round(word.Left, 5));
                        json.WriteNumberValue(Math.Round(word.Top, 5));
                        json.WriteNumberValue(Math.Round(word.Width, 5));
                        json.WriteNumberValue(Math.Round(word.Height, 5));
                        if (word.JoinsPrevious)
                        {
                            json.WriteBooleanValue(true);
                        }

                        json.WriteEndArray();
                    }

                    json.WriteEndArray();
                    json.WriteEndObject();
                }

                json.WriteEndArray();
            }

            json.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Reads a record, or throws <see cref="SessionFormatException"/> if anything about it is wrong.</summary>
    public static SessionRecord Read(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > MaxRecordBytes)
        {
            throw new SessionFormatException("The record is too large.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
        }
        catch (JsonException ex)
        {
            throw new SessionFormatException("The record isn't valid JSON.", ex);
        }

        using (document)
        {
            try
            {
                return ReadRecord(document.RootElement);
            }
            catch (InvalidOperationException ex)
            {
                // JsonElement throws this for a value of the wrong kind.
                throw new SessionFormatException("A value has the wrong type.", ex);
            }
            catch (FormatException ex)
            {
                throw new SessionFormatException("A value is badly formed.", ex);
            }
        }
    }

    private static void WriteStamp(Utf8JsonWriter json, string name, ByteStamp stamp)
    {
        json.WriteStartObject(name);
        json.WriteNumber("length", stamp.Length);
        json.WriteString("sha256", stamp.Sha256);
        json.WriteEndObject();
    }

    /// <summary>One item as the record writes it (FS-954: the /ChainpenItem key on its annotation).</summary>
    internal static byte[] WriteItem(Item item)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            WriteItem(json, item, null);
        }

        return stream.ToArray();
    }

    private static void WriteItem(Utf8JsonWriter json, Item item, SavedAnnotation? annotation)
    {
        json.WriteStartObject();
        json.WriteString("type", item switch
        {
            TextItem => "text",
            MarkItem => "mark",
            SignatureItem => "signature",
            PictureItem => "picture",
            ShapeItem => "shape",
            InkItem => "ink",
            CommentItem => "comment",
            NoteItem => "note",
        });
        json.WriteString("id", item.Id.ToString());
        json.WriteString("page", item.Page.ToString());
        json.WriteNumber("x", item.X);
        json.WriteNumber("y", item.Y);
        switch (item)
        {
            case TextItem text:
                json.WriteString("text", text.Text);
                json.WriteNumber("fontSize", text.FontSize);
                json.WriteString("color", text.Color.ToHex());
                if (text.IsBold)
                {
                    json.WriteBoolean("bold", true);
                }

                if (text.Align != TextAlign.Left)
                {
                    json.WriteString("align", text.Align == TextAlign.Centre ? "centre" : "right");
                }

                break;

            case MarkItem mark:
                json.WriteString("kind", mark.Kind == MarkKind.Tick ? "tick" : "cross");
                json.WriteNumber("size", mark.Size);
                json.WriteString("color", mark.Color.ToHex());
                break;

            case SignatureItem signature:
                json.WriteString("kind", signature.Kind == SignatureKind.Signature ? "signature" : "initials");
                json.WriteString("image", signature.Image.Id.ToString("N", CultureInfo.InvariantCulture));
                json.WriteNumber("width", signature.Width);
                json.WriteNumber("height", signature.Height);
                break;

            case PictureItem picture:
                json.WriteString("image", picture.Image.Id.ToString("N", CultureInfo.InvariantCulture));
                json.WriteNumber("width", picture.Width);
                json.WriteNumber("height", picture.Height);
                break;

            case ShapeItem shape:
                json.WriteString("shape", ShapeName(shape.Kind));
                json.WriteNumber("width", shape.Width);
                json.WriteNumber("height", shape.Height);
                json.WriteString("color", shape.Color.ToHex());
                json.WriteNumber("strokeWidth", shape.StrokeWidth);
                json.WriteBoolean("flipX", shape.FlipX);
                json.WriteBoolean("flipY", shape.FlipY);
                break;

            case InkItem ink:
                json.WriteNumber("width", ink.Width);
                json.WriteNumber("height", ink.Height);
                json.WriteString("color", ink.Color.ToHex());
                json.WriteNumber("strokeWidth", ink.StrokeWidth);
                json.WriteStartArray("strokes");
                foreach (var stroke in ink.Strokes)
                {
                    // Flat [x0, y0, x1, y1, …] keeps the record compact.
                    json.WriteStartArray();
                    foreach (PagePoint point in stroke)
                    {
                        json.WriteNumberValue(Math.Round(point.X, 5));
                        json.WriteNumberValue(Math.Round(point.Y, 5));
                    }

                    json.WriteEndArray();
                }

                json.WriteEndArray();
                break;

            case CommentItem comment:
                json.WriteNumber("width", comment.Width);
                json.WriteNumber("height", comment.Height);
                WriteComment(json, comment.Comment);
                break;

            case NoteItem note:
                WriteNote(json, note);
                break;
        }

        if (item.IsFixed)
        {
            json.WriteBoolean("fixed", true);
        }

        if (item.Origin is { } origin)
        {
            // FS-954: another app's comment, changed here.
            json.WriteStartObject("origin");
            json.WriteString("author", origin.Author);
            if (origin.Modified is { } modified)
            {
                json.WriteString("modified", modified.ToString("o", CultureInfo.InvariantCulture));
            }

            json.WriteEndObject();
        }

        if (annotation is { } saved)
        {
            json.WriteStartObject("annotation");
            json.WriteString("name", saved.Name);
            json.WriteStartArray("rect");
            json.WriteNumberValue(saved.Rect.Left);
            json.WriteNumberValue(saved.Rect.Bottom);
            json.WriteNumberValue(saved.Rect.Right);
            json.WriteNumberValue(saved.Rect.Top);
            json.WriteEndArray();
            json.WriteEndObject();
        }

        json.WriteEndObject();
    }

    /// <summary>Another app's comment (FS-954): which annotation in the clean original it is, and what it is.</summary>
    private static void WriteComment(Utf8JsonWriter json, Comment comment, string name = "comment")
    {
        json.WriteStartObject(name);
        json.WriteNumber("sourcePage", comment.SourcePage);
        json.WriteNumber("index", comment.Index);
        json.WriteString("name", comment.Name);
        json.WriteString("kind", CommentKindName(comment.Kind));
        json.WriteStartArray("rect");
        json.WriteNumberValue(comment.Rect.Left);
        json.WriteNumberValue(comment.Rect.Bottom);
        json.WriteNumberValue(comment.Rect.Right);
        json.WriteNumberValue(comment.Rect.Top);
        json.WriteEndArray();
        json.WriteString("author", comment.Author);
        if (comment.Modified is { } modified)
        {
            json.WriteString("modified", modified.ToString("o", CultureInfo.InvariantCulture));
        }

        json.WriteString("contents", comment.Contents);
        if (comment.IsLocked)
        {
            json.WriteBoolean("locked", true);
        }

        if (comment.IsContentsLocked)
        {
            json.WriteBoolean("contentsLocked", true);
        }

        if (comment.Thread is { } thread)
        {
            // Version 3: another app's note, as its thread was in the clean original.
            json.WriteStartObject("thread");
            if (thread.Created is { } created)
            {
                json.WriteString("created", Time(created));
            }

            WriteReplies(json, thread.Replies);
            if (thread.Status is { } status)
            {
                WriteStatus(json, status);
            }

            json.WriteStartArray("members");
            foreach (int member in thread.Members)
            {
                json.WriteNumberValue(member);
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        if (comment.Style is { } style)
        {
            json.WriteStartObject("style");
            if (style.Color is { } colour)
            {
                json.WriteString("color", colour.ToHex());
            }

            json.WriteNumber("strokeWidth", style.StrokeWidth);
            json.WriteNumber("fontSize", style.FontSize);
            if (style.IsFilled)
            {
                json.WriteBoolean("filled", true);
            }

            if (style.HasArrow)
            {
                json.WriteBoolean("arrow", true);
            }

            json.WriteStartArray("points");
            foreach (IReadOnlyList<PdfPoint> run in style.Points)
            {
                json.WriteStartArray();
                foreach (PdfPoint point in run)
                {
                    json.WriteNumberValue(Math.Round(point.X, 3));
                    json.WriteNumberValue(Math.Round(point.Y, 3));
                }

                json.WriteEndArray();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        json.WriteEndObject();
    }

    /// <summary>A note (version 3): its words, who wrote it and when, its replies and review state.</summary>
    private static void WriteNote(Utf8JsonWriter json, NoteItem note)
    {
        json.WriteString("text", note.Text);
        json.WriteString("author", note.Author);
        if (note.Created is { } created)
        {
            json.WriteString("created", Time(created));
        }

        if (note.Modified is { } modified)
        {
            json.WriteString("modified", Time(modified));
        }

        if (!note.Replies.IsEmpty)
        {
            WriteReplies(json, note.Replies);
        }

        if (note.Status is { } status)
        {
            WriteStatus(json, status);
        }

        if (note.Source is { } source)
        {
            WriteComment(json, source, "source");
        }
    }

    private static void WriteReplies(Utf8JsonWriter json, IEnumerable<NoteReply> replies)
    {
        json.WriteStartArray("replies");
        foreach (NoteReply reply in replies)
        {
            json.WriteStartObject();
            json.WriteString("id", reply.Id.ToString("N", CultureInfo.InvariantCulture));
            json.WriteString("author", reply.Author);
            if (reply.Created is { } created)
            {
                json.WriteString("created", Time(created));
            }

            json.WriteString("text", reply.Text);
            if (reply.SourceIndex is { } index)
            {
                json.WriteNumber("source", index);
            }

            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    private static void WriteStatus(Utf8JsonWriter json, NoteStatus status)
    {
        json.WriteStartObject("status");
        json.WriteBoolean("resolved", status.IsResolved);
        json.WriteString("author", status.Author);
        if (status.Changed is { } changed)
        {
            json.WriteString("changed", Time(changed));
        }

        if (status.SourceIndex is { } index)
        {
            json.WriteNumber("source", index);
        }

        json.WriteEndObject();
    }

    private static string Time(DateTimeOffset time) => time.ToString("o", CultureInfo.InvariantCulture);

    private static DateTimeOffset ReadTime(StrictObject properties, string name) =>
        DateTimeOffset.TryParseExact(properties.String(name, 40), "o", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset when)
            ? when
            : throw new SessionFormatException($"'{name}' isn't a time.");

    private static NoteItem ReadNote(StrictObject item, ItemId id, PageId page, double x, double y, int sourcePageCount)
    {
        string text = item.String("text", NoteItem.MaxLength);
        string author = item.String("author", MaxCommentAuthor);
        DateTimeOffset? created = item.Has("created") ? ReadTime(item, "created") : null;
        DateTimeOffset? modified = item.Has("modified") ? ReadTime(item, "modified") : null;
        ImmutableList<NoteReply> replies = item.Has("replies") ? ReadReplies(item) : [];
        NoteStatus? status = item.Has("status") ? ReadStatus(item.Object("status")) : null;
        Comment? source = item.Has("source") ? ReadComment(item.Object("source"), sourcePageCount, 3) : null;
        if (source is { Kind: not CommentKind.StickyNote })
        {
            throw new SessionFormatException("A note's source isn't another app's note.");
        }

        return new NoteItem(id, page, x, y, text, author, created)
        {
            Modified = modified,
            Replies = replies,
            Status = status,
            Source = source,
        };
    }

    private static ImmutableList<NoteReply> ReadReplies(StrictObject owner)
    {
        var replies = ImmutableList.CreateBuilder<NoteReply>();
        var ids = new HashSet<Guid>();
        foreach (JsonElement element in owner.Array("replies", 0, NoteItem.MaxReplies))
        {
            var reply = new StrictObject(element, "reply");
            Guid id = reply.Guid("id");
            string author = reply.String("author", MaxCommentAuthor);
            DateTimeOffset? created = reply.Has("created") ? ReadTime(reply, "created") : null;
            string text = reply.String("text", NoteItem.MaxLength);
            int? index = reply.Has("source") ? reply.Int("source", 0, MaxItems) : null;
            reply.EnsureNoOtherProperties();
            if (!ids.Add(id))
            {
                throw new SessionFormatException("Two replies share an id.");
            }

            replies.Add(new NoteReply(id, author, created, text) { SourceIndex = index });
        }

        return replies.ToImmutable();
    }

    private static NoteStatus ReadStatus(StrictObject status)
    {
        bool resolved = status.Bool("resolved");
        string author = status.String("author", MaxCommentAuthor);
        DateTimeOffset? changed = status.Has("changed") ? ReadTime(status, "changed") : null;
        int? index = status.Has("source") ? status.Int("source", 0, MaxItems) : null;
        status.EnsureNoOtherProperties();
        return new NoteStatus(resolved, author, changed, index);
    }

    private static NoteThread ReadThread(StrictObject thread)
    {
        DateTimeOffset? created = thread.Has("created") ? ReadTime(thread, "created") : null;
        ImmutableList<NoteReply> replies = ReadReplies(thread);
        NoteStatus? status = thread.Has("status") ? ReadStatus(thread.Object("status")) : null;
        var members = ImmutableArray.CreateBuilder<int>();
        foreach (JsonElement element in thread.Array("members", 0, MaxItems))
        {
            members.Add(element.TryGetInt32(out int index) && index >= 0 && index <= MaxItems
                ? index
                : throw new SessionFormatException("A note's thread is badly formed."));
        }

        thread.EnsureNoOtherProperties();
        return new NoteThread(replies, status, members.ToImmutable()) { Created = created };
    }

    private static CommentStyle ReadCommentStyle(StrictObject style)
    {
        InkColor? colour = style.Has("color") ? style.Color("color") : null;
        double strokeWidth = style.Number("strokeWidth", 0, 1_000);
        double fontSize = style.Number("fontSize", 0, 1_000);
        bool isFilled = style.Has("filled") && style.Bool("filled");
        bool hasArrow = style.Has("arrow") && style.Bool("arrow");
        var runs = new List<IReadOnlyList<PdfPoint>>();
        int total = 0;
        foreach (JsonElement run in style.Array("points", 0, MaxInkPoints))
        {
            int length = run.GetArrayLength();
            total += length / 2;
            if (length == 0 || length % 2 != 0 || total > MaxInkPoints)
            {
                throw new SessionFormatException("A comment's points are badly formed.");
            }

            double[] values = [.. run.EnumerateArray().Select(value => value.GetDouble())];
            if (!values.All(value => double.IsFinite(value) && Math.Abs(value) <= MaxCoordinate))
            {
                throw new SessionFormatException("A comment's point is out of range.");
            }

            runs.Add([.. Enumerable.Range(0, values.Length / 2).Select(i => new PdfPoint(values[2 * i], values[(2 * i) + 1]))]);
        }

        style.EnsureNoOtherProperties();
        return new CommentStyle(colour, strokeWidth, isFilled, fontSize, runs, hasArrow);
    }

    private static string CommentKindName(CommentKind kind) => kind switch
    {
        CommentKind.TextBox => "textBox",
        CommentKind.Drawing => "drawing",
        CommentKind.Rectangle => "rectangle",
        CommentKind.Ellipse => "ellipse",
        CommentKind.Line => "line",
        CommentKind.Highlight => "highlight",
        CommentKind.Stamp => "stamp",
        CommentKind.StickyNote => "stickyNote",
        CommentKind.TextMarkup => "textMarkup",
        CommentKind.Polygon => "polygon",
        _ => "other",
    };

    private static Comment ReadComment(StrictObject comment, int sourcePageCount, int version)
    {
        int sourcePage = comment.Int("sourcePage", 0, sourcePageCount - 1);
        int index = comment.Int("index", 0, MaxItems);
        string name = comment.String("name", MaxAnnotationName);
        string kindName = comment.String("kind", 16);
        CommentKind kind = Enum.GetValues<CommentKind>().FirstOrDefault(candidate => CommentKindName(candidate) == kindName, (CommentKind)(-1));
        if (!Enum.IsDefined(kind))
        {
            throw new SessionFormatException("A comment's kind isn't known.");
        }

        double[] rect = comment.Numbers("rect", 4, -MaxCoordinate, MaxCoordinate);
        if (rect[0] > rect[2] || rect[1] > rect[3])
        {
            throw new SessionFormatException("A comment's place is badly formed.");
        }

        string author = comment.String("author", MaxCommentAuthor);
        DateTimeOffset? modified = null;
        if (comment.Has("modified"))
        {
            modified = DateTimeOffset.TryParseExact(comment.String("modified", 40), "o", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset when)
                ? when
                : throw new SessionFormatException("A comment's date is badly formed.");
        }

        string contents = comment.String("contents", MaxTextLength);
        bool isLocked = comment.Has("locked") && comment.Bool("locked");
        bool isContentsLocked = comment.Has("contentsLocked") && comment.Bool("contentsLocked");
        CommentStyle? style = comment.Has("style") ? ReadCommentStyle(comment.Object("style")) : null;
        NoteThread? thread = version >= 3 && comment.Has("thread") ? ReadThread(comment.Object("thread")) : null;
        comment.EnsureNoOtherProperties();
        return new Comment(sourcePage, index, name, kind, new PdfBox(rect[0], rect[1], rect[2], rect[3]), author, modified, contents, isLocked, isContentsLocked)
        {
            Style = style,
            Thread = thread,
        };
    }

    private const int MaxCommentAuthor = 1_000;

    private static string ShapeName(ShapeKind kind) => kind switch
    {
        ShapeKind.Rectangle => "rectangle",
        ShapeKind.Ellipse => "ellipse",
        ShapeKind.Line => "line",
        ShapeKind.Arrow => "arrow",
        ShapeKind.Highlight => "highlight",
        ShapeKind.Whiteout => "whiteout",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown shape."),
    };

    private static SessionRecord ReadRecord(JsonElement root)
    {
        var record = new StrictObject(root, "record");
        if (record.String("format", 64) != FormatName)
        {
            throw new SessionFormatException("Not a Chainpen record.");
        }

        int version = record.Int("version", 1, int.MaxValue);
        if (version is < SessionRecord.OldestReadVersion or > SessionRecord.CurrentVersion)
        {
            throw new SessionFormatException($"Record version {version} isn't supported.");
        }

        ByteStamp baseStamp = ReadStamp(record.Object("base"));
        ByteStamp content = ReadStamp(record.Object("content"));
        if (baseStamp.Length > content.Length)
        {
            throw new SessionFormatException("The original can't be longer than the saved file.");
        }

        int sourcePageCount = record.Int("sourcePageCount", 1, MaxPages);

        var pages = ImmutableArray.CreateBuilder<PageEntry>();
        var pageIds = new HashSet<PageId>();
        foreach (JsonElement element in record.Array("pages", 1, MaxPages))
        {
            var page = new StrictObject(element, "page");
            var id = new PageId(page.Guid("id"));
            int source = page.Int("source", 0, sourcePageCount - 1);
            int degrees = page.Int("rotation", 0, 270);
            if (degrees % 90 != 0)
            {
                throw new SessionFormatException("Page rotation must be a multiple of 90.");
            }

            page.EnsureNoOtherProperties();
            if (!pageIds.Add(id))
            {
                throw new SessionFormatException("Two pages share an id.");
            }

            pages.Add(new PageEntry(id, source, Rotation.FromDegrees(degrees)));
        }

        var images = new Dictionary<Guid, SignatureImage>();
        foreach (JsonElement element in record.Array("images", 0, MaxItems))
        {
            var image = new StrictObject(element, "image");
            Guid id = image.Guid("id");
            byte[] png = image.Base64("png", MaxImageBytes);
            if (!png.AsSpan().StartsWith(s_pngSignature))
            {
                throw new SessionFormatException("A signature image isn't a PNG.");
            }

            CheckPngSize(png);

            int width = image.Int("pixelWidth", 1, 20_000);
            int height = image.Int("pixelHeight", 1, 20_000);
            image.EnsureNoOtherProperties();
            if (!images.TryAdd(id, new SignatureImage(id, [.. png], width, height)))
            {
                throw new SessionFormatException("Two images share an id.");
            }
        }

        var items = ImmutableList.CreateBuilder<Item>();
        var itemIds = new HashSet<ItemId>();
        var annotations = ImmutableDictionary.CreateBuilder<ItemId, SavedAnnotation>();
        var annotationNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement element in record.Array("items", 0, MaxItems))
        {
            var properties = new StrictObject(element, "item");
            Item item = ReadItem(properties, pageIds, images, version, sourcePageCount, out SavedAnnotation? annotation);
            if (!itemIds.Add(item.Id))
            {
                throw new SessionFormatException("Two items share an id.");
            }

            if (annotation is { } saved)
            {
                if (!annotationNames.Add(saved.Name))
                {
                    throw new SessionFormatException("Two items share an annotation.");
                }

                annotations.Add(item.Id, saved);
            }

            items.Add(item);
        }

        var fields = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        if (record.Has("fields"))
        {
            foreach (JsonElement element in record.Array("fields", 0, MaxItems))
            {
                var field = new StrictObject(element, "field");
                string name = field.String("name", DocumentState.MaxFieldNameLength);
                string value = field.String("value", DocumentState.MaxFieldValueLength);
                field.EnsureNoOtherProperties();
                if (name.Length == 0 || !fields.TryAdd(name, value))
                {
                    throw new SessionFormatException("A form field is named twice, or not at all.");
                }
            }
        }

        var commentPages = ImmutableSortedSet.CreateBuilder<int>();
        if (version >= 2 && record.Has("commentPages"))
        {
            foreach (JsonElement element in record.Array("commentPages", 0, MaxPages))
            {
                int page = element.TryGetInt32(out int value) && value >= 0 && value < sourcePageCount
                    ? value
                    : throw new SessionFormatException("A page with comments is out of range.");
                if (!commentPages.Add(page))
                {
                    throw new SessionFormatException("A page with comments is listed twice.");
                }
            }
        }

        if (items.OfType<CommentItem>().Any(comment => !commentPages.Contains(comment.Comment.SourcePage))
            || items.OfType<NoteItem>().Any(note => note.Source is { } source && !commentPages.Contains(source.SourcePage)))
        {
            throw new SessionFormatException("A comment is on a page whose comments aren't listed.");
        }

        ImmutableSortedDictionary<int, ReadTextPage> readText = version >= SessionRecord.ReadTextVersion && record.Has("readText")
            ? ReadReadText(record, sourcePageCount)
            : ImmutableSortedDictionary<int, ReadTextPage>.Empty;

        record.EnsureNoOtherProperties();
        return new SessionRecord(baseStamp, content, sourcePageCount, new DocumentState(pages.ToImmutable(), items.ToImmutable()) { Fields = fields.ToImmutable(), CommentPages = commentPages.ToImmutable(), ReadText = readText })
        {
            Annotations = annotations.ToImmutable(),
            Version = version,
        };
    }

    /// <summary>Text read from scanned pages (version 4): each source page once, each word inside the page.</summary>
    private static ImmutableSortedDictionary<int, ReadTextPage> ReadReadText(StrictObject record, int sourcePageCount)
    {
        var pages = ImmutableSortedDictionary.CreateBuilder<int, ReadTextPage>();
        foreach (JsonElement element in record.Array("readText", 0, MaxPages))
        {
            var page = new StrictObject(element, "read text");
            int source = page.Int("source", 0, sourcePageCount - 1);
            int turn = page.Int("turn", 0, 270);
            if (turn % 90 != 0)
            {
                throw new SessionFormatException("Read text has a turn that isn't a quarter turn.");
            }

            var words = ImmutableArray.CreateBuilder<ReadWord>();
            foreach (JsonElement word in page.Array("words", 0, ReadTextPage.MaxWords))
            {
                words.Add(ReadWordOf(word));
            }

            page.EnsureNoOtherProperties();
            if (!pages.TryAdd(source, new ReadTextPage(Rotation.FromDegrees(turn), words.ToImmutable())))
            {
                throw new SessionFormatException("A page's read text is listed twice.");
            }
        }

        return pages.ToImmutable();
    }

    private static ReadWord ReadWordOf(JsonElement word)
    {
        int length = word.ValueKind == JsonValueKind.Array ? word.GetArrayLength() : 0;
        if (length is not (5 or 6) || word[0].ValueKind != JsonValueKind.String || (length == 6 && word[5].ValueKind != JsonValueKind.True))
        {
            throw new SessionFormatException("A read word is badly formed.");
        }

        string text = word[0].GetString() ?? string.Empty;
        double[] box = new double[4];
        for (int i = 0; i < 4; i++)
        {
            box[i] = word[i + 1].ValueKind == JsonValueKind.Number ? word[i + 1].GetDouble() : double.NaN;
        }

        // A share of the page: inside it, with a little room for rounding.
        const double Slack = 0.001;
        bool inside = box.All(value => double.IsFinite(value) && value >= 0 && value <= 1 + Slack)
            && box[2] > 0 && box[3] > 0 && box[0] + box[2] <= 1 + Slack && box[1] + box[3] <= 1 + Slack;
        if (text.Length is 0 or > ReadWord.MaxLength || !inside)
        {
            throw new SessionFormatException("A read word is empty, too long or outside its page.");
        }

        return new ReadWord(text, box[0], box[1], box[2], box[3], JoinsPrevious: length == 6);
    }

    private static ByteStamp ReadStamp(StrictObject stamp)
    {
        long length = stamp.Long("length", 1, long.MaxValue);
        string sha = stamp.String("sha256", 64);
        if (sha.Length != 64 || !sha.All(char.IsAsciiHexDigitLower))
        {
            throw new SessionFormatException("A fingerprint is badly formed.");
        }

        stamp.EnsureNoOtherProperties();
        return new ByteStamp(length, sha);
    }

    private static Item ReadItem(
        StrictObject item,
        HashSet<PageId> pages,
        Dictionary<Guid, SignatureImage> images,
        int version,
        int sourcePageCount,
        out SavedAnnotation? annotation)
    {
        string type = item.String("type", 16);
        var id = new ItemId(item.Guid("id"));
        var page = new PageId(item.Guid("page"));
        if (!pages.Contains(page))
        {
            throw new SessionFormatException("An item belongs to a page that doesn't exist.");
        }

        double x = item.Number("x", -MaxCoordinate, MaxCoordinate);
        double y = item.Number("y", -MaxCoordinate, MaxCoordinate);
        Item result = type switch
        {
            "text" => new TextItem(
                id,
                page,
                x,
                y,
                item.String("text", MaxTextLength),
                item.Number("fontSize", TextItem.MinFontSize, TextItem.MaxFontSize),
                item.Color("color"),
                item.Has("bold") && item.Bool("bold"),
                item.Has("align")
                    ? item.String("align", 8) switch
                    {
                        "left" => TextAlign.Left,
                        "centre" => TextAlign.Centre,
                        "right" => TextAlign.Right,
                        _ => throw new SessionFormatException("A text alignment isn't known."),
                    }
                    : TextAlign.Left),
            "mark" => new MarkItem(
                id,
                page,
                x,
                y,
                item.String("kind", 16) switch
                {
                    "tick" => MarkKind.Tick,
                    "cross" => MarkKind.Cross,
                    _ => throw new SessionFormatException("Unknown mark."),
                },
                item.Number("size", MarkItem.MinSize, MarkItem.MaxSize),
                item.Color("color")),
            "signature" => new SignatureItem(
                id,
                page,
                x,
                y,
                item.String("kind", 16) switch
                {
                    "signature" => SignatureKind.Signature,
                    "initials" => SignatureKind.Initials,
                    _ => throw new SessionFormatException("Unknown signature kind."),
                },
                images.TryGetValue(item.Guid("image"), out SignatureImage? image) ? image : throw new SessionFormatException("A signature's image is missing."),
                item.Number("width", 0.1, MaxCoordinate),
                item.Number("height", 0.1, MaxCoordinate)),
            "picture" => new PictureItem(
                id,
                page,
                x,
                y,
                images.TryGetValue(item.Guid("image"), out SignatureImage? picture) ? picture : throw new SessionFormatException("A picture's image is missing."),
                item.Number("width", 0.1, MaxCoordinate),
                item.Number("height", 0.1, MaxCoordinate)),
            "shape" => new ShapeItem(
                id,
                page,
                x,
                y,
                item.String("shape", 16) switch
                {
                    "rectangle" => ShapeKind.Rectangle,
                    "ellipse" => ShapeKind.Ellipse,
                    "line" => ShapeKind.Line,
                    "arrow" => ShapeKind.Arrow,
                    "highlight" => ShapeKind.Highlight,
                    "whiteout" => ShapeKind.Whiteout,
                    _ => throw new SessionFormatException("Unknown shape."),
                },
                item.Number("width", 0, MaxCoordinate),
                item.Number("height", 0, MaxCoordinate),
                item.Color("color"),
                item.Number("strokeWidth", InkItem.MinStrokeWidth, InkItem.MaxStrokeWidth),
                item.Bool("flipX"),
                item.Bool("flipY")),
            "ink" => ReadInk(item, id, page, x, y),
            "comment" when version >= 2 => new CommentItem(
                id,
                page,
                x,
                y,
                item.Number("width", 0, MaxCoordinate),
                item.Number("height", 0, MaxCoordinate),
                ReadComment(item.Object("comment"), sourcePageCount, version)),
            "note" when version >= 3 => ReadNote(item, id, page, x, y, sourcePageCount),
            _ => throw new SessionFormatException($"Unknown item type '{type}'."),
        };

        // Version 2 (FS-954): fixed in place (whiteout drawn into the page by an app that saved the file anew).
        if (version >= 2 && item.Has("fixed") && item.Bool("fixed"))
        {
            result = result with { IsFixed = true };
        }

        // Version 2 (FS-954): who added it in another app, if it was another app's comment.
        if (version >= 2 && item.Has("origin"))
        {
            if (result is CommentItem)
            {
                throw new SessionFormatException("A comment can't come from another app twice.");
            }

            var origin = item.Object("origin");
            string author = origin.String("author", MaxCommentAuthor);
            DateTimeOffset? modified = null;
            if (origin.Has("modified"))
            {
                modified = DateTimeOffset.TryParseExact(origin.String("modified", 40), "o", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset when)
                    ? when
                    : throw new SessionFormatException("An item's date is badly formed.");
            }

            origin.EnsureNoOtherProperties();
            result = result with { Origin = new ItemOrigin(author, modified) };
        }

        // Version 2 (FS-954): the annotation the item was saved as, if any. Whiteout never is one.
        annotation = null;
        if (version >= 2 && item.Has("annotation"))
        {
            if (result is ShapeItem { Kind: ShapeKind.Whiteout } or CommentItem or NoteItem { Source: not null })
            {
                throw new SessionFormatException("Whiteout and other apps' comments aren't saved as Chainpen's annotations.");
            }

            annotation = ReadAnnotation(item.Object("annotation"));
        }

        item.EnsureNoOtherProperties();
        return result;
    }

    private static SavedAnnotation ReadAnnotation(StrictObject annotation)
    {
        string name = annotation.String("name", MaxAnnotationName);
        double[] rect = annotation.Numbers("rect", 4, -MaxCoordinate, MaxCoordinate);
        annotation.EnsureNoOtherProperties();
        if (name.Length == 0 || rect[0] > rect[2] || rect[1] > rect[3])
        {
            throw new SessionFormatException("An annotation is badly formed.");
        }

        return new SavedAnnotation(name, new PdfBox(rect[0], rect[1], rect[2], rect[3]));
    }

    // Chainpen's own names are 41 characters; there's room for more without letting one be huge.
    private const int MaxAnnotationName = 128;

    private static InkItem ReadInk(StrictObject item, ItemId id, PageId page, double x, double y)
    {
        double width = item.Number("width", 0, MaxCoordinate);
        double height = item.Number("height", 0, MaxCoordinate);
        InkColor color = item.Color("color");
        double strokeWidth = item.Number("strokeWidth", InkItem.MinStrokeWidth, InkItem.MaxStrokeWidth);
        var strokes = ImmutableArray.CreateBuilder<ImmutableArray<PagePoint>>();
        int total = 0;
        foreach (JsonElement stroke in item.Array("strokes", 1, MaxInkPoints))
        {
            int length = stroke.GetArrayLength();
            total += length / 2;
            if (length == 0 || length % 2 != 0 || total > MaxInkPoints)
            {
                throw new SessionFormatException("A pen stroke is badly formed.");
            }

            var points = ImmutableArray.CreateBuilder<PagePoint>(length / 2);
            using var values = stroke.EnumerateArray();
            while (values.MoveNext())
            {
                double px = StrictObject.Fraction(values.Current);
                values.MoveNext();
                double py = StrictObject.Fraction(values.Current);
                points.Add(new PagePoint(px, py));
            }

            strokes.Add(points.MoveToImmutable());
        }

        return new InkItem(id, page, x, y, width, height, strokes.ToImmutable(), color, strokeWidth);
    }

    /// <summary>Reads one JSON object, insisting on the expected properties and nothing else.</summary>
    private sealed class StrictObject
    {
        private readonly JsonElement _element;
        private readonly string _what;
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

        public StrictObject(JsonElement element, string what)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new SessionFormatException($"Expected a {what} object.");
            }

            _element = element;
            _what = what;
        }

        public static double Fraction(JsonElement value)
        {
            double number = value.GetDouble();
            return number is >= 0 and <= 1 ? number : throw new SessionFormatException("A pen point is outside its drawing.");
        }

        public void EnsureNoOtherProperties()
        {
            foreach (JsonProperty property in _element.EnumerateObject())
            {
                if (!_seen.Contains(property.Name))
                {
                    throw new SessionFormatException($"Unexpected property '{property.Name}' in {_what}.");
                }
            }
        }

        public StrictObject Object(string name) => new(Get(name), name);

        public JsonElement.ArrayEnumerator Array(string name, int minLength, int maxLength)
        {
            JsonElement value = Get(name);
            int length = value.GetArrayLength();
            if (length < minLength || length > maxLength)
            {
                throw new SessionFormatException($"'{name}' has {length} entries.");
            }

            return value.EnumerateArray();
        }

        public string String(string name, int maxLength)
        {
            string value = Get(name).GetString() ?? throw new SessionFormatException($"'{name}' is missing.");
            return value.Length <= maxLength ? value : throw new SessionFormatException($"'{name}' is too long.");
        }

        public Guid Guid(string name) =>
            System.Guid.TryParseExact(String(name, 32), "N", out Guid id) ? id : throw new SessionFormatException($"'{name}' isn't an id.");

        public int Int(string name, int min, int max) =>
            Get(name).TryGetInt32(out int value) && value >= min && value <= max
                ? value
                : throw new SessionFormatException($"'{name}' is out of range.");

        public long Long(string name, long min, long max) =>
            Get(name).TryGetInt64(out long value) && value >= min && value <= max
                ? value
                : throw new SessionFormatException($"'{name}' is out of range.");

        public double Number(string name, double min, double max)
        {
            double value = Get(name).GetDouble();
            return double.IsFinite(value) && value >= min && value <= max ? value : throw new SessionFormatException($"'{name}' is out of range.");
        }

        public bool Bool(string name) => Get(name).GetBoolean();

        /// <summary>An array of exactly <paramref name="count"/> finite numbers, each in range.</summary>
        public double[] Numbers(string name, int count, double min, double max)
        {
            JsonElement value = Get(name);
            if (value.GetArrayLength() != count)
            {
                throw new SessionFormatException($"'{name}' should have {count} numbers.");
            }

            double[] numbers = [.. value.EnumerateArray().Select(number => number.GetDouble())];
            return numbers.All(number => double.IsFinite(number) && number >= min && number <= max)
                ? numbers
                : throw new SessionFormatException($"'{name}' is out of range.");
        }

        /// <summary>Whether an optional property is there (FS-952: "bold" and "align" are left out when not used).</summary>
        public bool Has(string name) => _element.TryGetProperty(name, out _);

        public InkColor Color(string name) =>
            InkColor.TryParseHex(String(name, 7), out InkColor color) ? color : throw new SessionFormatException($"'{name}' isn't a colour.");

        public byte[] Base64(string name, int maxBytes)
        {
            JsonElement value = Get(name);
            if (value.ValueKind != JsonValueKind.String || value.GetString()!.Length > ((maxBytes / 3) + 1) * 4)
            {
                throw new SessionFormatException($"'{name}' is too large.");
            }

            return value.GetBytesFromBase64();
        }

        private JsonElement Get(string name)
        {
            if (!_element.TryGetProperty(name, out JsonElement value))
            {
                throw new SessionFormatException($"'{name}' is missing from {_what}.");
            }

            _seen.Add(name);
            return value;
        }
    }
}

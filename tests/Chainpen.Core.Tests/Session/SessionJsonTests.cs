using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using Chainpen.Core.Editing;
using Chainpen.Core.Model;
using Chainpen.Core.Session;

namespace Chainpen.Core.Tests.Session;

public sealed class SessionJsonTests
{
    private static SessionRecord Sample()
    {
        DocumentState document = TestData.FourPagesWithItems();
        document = document.WithPages(document.Pages.SetItem(1, document.Pages[1] with { Rotation = Rotation.FromDegrees(270) }));
        document = ItemEdits.Add(document, new ShapeItem(ItemId.New(), document.Pages[2].Id, 1, 2, ShapeKind.Highlight, 80, 14, InkColor.Blue, 2, true, false));
        document = ItemEdits.Add(document, new TextItem(ItemId.New(), document.Pages[2].Id, 5, 6, "Bold\nright", 14, InkColor.Red, IsBold: true, Align: TextAlign.Right));
        document = ItemEdits.Add(document, new PictureItem(ItemId.New(), document.Pages[3].Id, 50, 60, TestData.Png(), 150, 50));
        document = document.WithField("A.NOM", "Lee").WithField("R.CM", "Non").WithField("Notes", "two\nlines");
        return new SessionRecord(ByteStamp.Of("original"u8), ByteStamp.Of("original plus edits"u8), 4, document);
    }

    /// <summary>A picture whose PNG is exactly <paramref name="bytes"/> long: a real header, then padding.</summary>
    private static SignatureImage PictureOf(int bytes)
    {
        SignatureImage start = TestData.PngOfSize(2000, 1500);
        return start with { Png = [.. start.Png, .. new byte[bytes - start.Png.Length]] };
    }

    [Fact]
    public void A_document_only_has_room_for_pictures_its_working_copy_can_be_read_back_with()
    {
        DocumentState document = DocumentState.ForSourcePages(1);
        Assert.True(SessionJson.HasRoomFor(document, PictureOf(SessionJson.MaxImageBytes)));
        Assert.False(SessionJson.HasRoomFor(document, PictureOf(SessionJson.MaxImageBytes + 1)), "the reader refuses a picture this large");

        // Pictures are added while there's room; the last one that fits still leaves a record the reader takes.
        int added = 0;
        for (SignatureImage next = PictureOf(SessionJson.MaxImageBytes); SessionJson.HasRoomFor(document, next); next = PictureOf(SessionJson.MaxImageBytes))
        {
            document = ItemEdits.Add(document, new PictureItem(ItemId.New(), document.Pages[0].Id, 10, 10, next, 100, 75));
            added++;
        }

        Assert.InRange(added, 2, 5);
        byte[] json = SessionJson.Write(new SessionRecord(ByteStamp.Of("a"u8), ByteStamp.Of("b"u8), 1, document));
        Assert.True(json.Length <= SessionJson.MaxRecordBytes);
        Assert.Equal(added, SessionJson.Read(json).Document.Items.Count);

        // A picture already in the document takes no more room when it's placed again.
        var placed = (PictureItem)document.Items[0];
        Assert.True(SessionJson.HasRoomFor(document, placed.Image));
    }

    [Fact]
    public void A_picture_whose_own_header_is_huge_is_refused()
    {
        // A small, highly compressible PNG can claim billions of pixels; decoding it would use up all the memory. Its
        // own header is what a decoder believes, not the size the record gives.
        DocumentState document = DocumentState.ForSourcePages(1);
        SignatureImage bomb = TestData.PngOfSize(30_000, 30_000) with { PixelWidth = 48, PixelHeight = 16 };
        document = ItemEdits.Add(document, new PictureItem(ItemId.New(), document.Pages[0].Id, 10, 10, bomb, 100, 30));
        byte[] json = SessionJson.Write(new SessionRecord(ByteStamp.Of("a"u8), ByteStamp.Of("b"u8), 1, document));
        Assert.Throws<SessionFormatException>(() => SessionJson.Read(json));

        // Large but reasonable is fine.
        DocumentState fine = DocumentState.ForSourcePages(1);
        fine = ItemEdits.Add(fine, new PictureItem(ItemId.New(), fine.Pages[0].Id, 10, 10, TestData.PngOfSize(6000, 4000), 100, 30));
        Assert.Single(SessionJson.Read(SessionJson.Write(new SessionRecord(ByteStamp.Of("a"u8), ByteStamp.Of("b"u8), 1, fine))).Document.Items);
    }

    [Fact]
    public void Round_trips_every_item_type()
    {
        SessionRecord record = Sample();
        SessionRecord back = SessionJson.Read(SessionJson.Write(record));
        Assert.Equal(record.Base, back.Base);
        Assert.Equal(record.Content, back.Content);
        Assert.Equal(record.SourcePageCount, back.SourcePageCount);
        Assert.Equal(record.Document, back.Document);
        Assert.Equal(
            record.Document.Items.OfType<SignatureItem>().Single().Image.Png,
            back.Document.Items.OfType<SignatureItem>().Single().Image.Png);
        Assert.Equal(
            record.Document.Items.OfType<PictureItem>().Single().Image.Png,
            back.Document.Items.OfType<PictureItem>().Single().Image.Png);
    }

    /// <summary>The sample with an annotation for every item but the first (FS-954).</summary>
    private static SessionRecord SampleWithAnnotations()
    {
        SessionRecord record = Sample();
        var annotations = record.Document.Items.Skip(1).Select((item, i) =>
            KeyValuePair.Create(item.Id, new SavedAnnotation(SavedAnnotation.NameFor(item.Id), new PdfBox(10 + i, 20.25, 110.5 + i, 60))));
        return record with { Annotations = annotations.ToImmutableDictionary() };
    }

    [Fact]
    public void Round_trips_the_annotation_each_item_was_saved_as()
    {
        SessionRecord record = SampleWithAnnotations();
        SessionRecord back = SessionJson.Read(SessionJson.Write(record));
        Assert.Equal(record.Document, back.Document);
        Assert.Equal(record.Annotations.OrderBy(pair => pair.Value.Name), back.Annotations.OrderBy(pair => pair.Value.Name));
        Assert.False(back.Annotations.ContainsKey(record.Document.Items[0].Id));

        JsonNode json = JsonNode.Parse(SessionJson.Write(record))!;
        Assert.Equal(3, json["version"]!.GetValue<int>());
        Assert.Null(json["items"]![0]!["annotation"]);
    }

    [Fact]
    public void A_version_1_record_still_opens_with_no_annotations()
    {
        JsonObject json = JsonNode.Parse(SessionJson.Write(Sample()))!.AsObject();
        json["version"] = 1;
        SessionRecord back = SessionJson.Read(Encoding.UTF8.GetBytes(json.ToJsonString()));
        Assert.Equal(Sample().Document.Items.Count, back.Document.Items.Count);
        Assert.Contains(back.Document.Items, item => item is PictureItem); // FS-977: version 1 files may hold pictures.
        Assert.Empty(back.Annotations);

        // Version 1 had no annotations, so one there is a damaged or tampered record.
        JsonObject withAnnotation = JsonNode.Parse(SessionJson.Write(SampleWithAnnotations()))!.AsObject();
        withAnnotation["version"] = 1;
        Assert.Throws<SessionFormatException>(() => SessionJson.Read(Encoding.UTF8.GetBytes(withAnnotation.ToJsonString())));
    }

    public static TheoryData<string, Action<JsonObject>> BadAnnotations() => new()
    {
        { "rect of three numbers", annotation => annotation["rect"] = JsonNode.Parse("[1, 2, 3]") },
        { "rect turned inside out", annotation => annotation["rect"] = JsonNode.Parse("[100, 2, 3, 40]") },
        { "rect far off the page", annotation => annotation["rect"] = JsonNode.Parse("[1, 2, 3, 1e9]") },
        { "rect of text", annotation => annotation["rect"] = JsonNode.Parse("""["a", 2, 3, 4]""") },
        { "no name", annotation => annotation["name"] = "" },
        { "huge name", annotation => annotation["name"] = new string('n', 1000) },
        { "missing rect", annotation => annotation.Remove("rect") },
        { "extra property", annotation => annotation["subtype"] = "Stamp" },
    };

    [Theory]
    [MemberData(nameof(BadAnnotations))]
    public void Rejects_bad_annotations(string why, Action<JsonObject> spoil)
    {
        JsonObject json = JsonNode.Parse(SessionJson.Write(SampleWithAnnotations()))!.AsObject();
        spoil(json["items"]![1]!["annotation"]!.AsObject());
        Assert.Throws<SessionFormatException>(() => SessionJson.Read(Encoding.UTF8.GetBytes(json.ToJsonString())));
        Assert.NotEmpty(why);
    }

    [Fact]
    public void Rejects_two_items_with_one_annotation_and_an_annotated_whiteout()
    {
        JsonObject json = JsonNode.Parse(SessionJson.Write(SampleWithAnnotations()))!.AsObject();
        JsonArray items = json["items"]!.AsArray();
        var shared = (JsonObject)json.DeepClone();
        shared["items"]![2]!["annotation"]!["name"] = items[1]!["annotation"]!["name"]!.GetValue<string>();
        Assert.Throws<SessionFormatException>(() => SessionJson.Read(Encoding.UTF8.GetBytes(shared.ToJsonString())));

        var whiteout = (JsonObject)json.DeepClone();
        JsonObject item = whiteout["items"]![1]!.AsObject();
        item["type"] = "shape";
        foreach (string key in item.Select(pair => pair.Key).Except(["type", "id", "page", "x", "y", "annotation"]).ToList())
        {
            item.Remove(key);
        }

        item["shape"] = "whiteout";
        item["width"] = 10;
        item["height"] = 10;
        item["color"] = "#ffffff";
        item["strokeWidth"] = 1;
        item["flipX"] = false;
        item["flipY"] = false;
        Assert.Throws<SessionFormatException>(() => SessionJson.Read(Encoding.UTF8.GetBytes(whiteout.ToJsonString())));
        item.Remove("annotation");
        Assert.NotNull(SessionJson.Read(Encoding.UTF8.GetBytes(whiteout.ToJsonString())));
    }

    private static SessionRecord SampleWithComments()
    {
        SessionRecord record = Sample();
        var note = new Comment(1, 3, "note-1", CommentKind.StickyNote, new PdfBox(500, 700, 520, 720), "Reception",
            new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.FromHours(10)), "Please initial page 2", IsLocked: false);
        var stamp = new Comment(1, 5, "", CommentKind.Stamp, new PdfBox(10, 20, 130, 70), "", null, "", IsLocked: true);
        var drawing = new Comment(1, 6, "ink", CommentKind.Drawing, new PdfBox(10, 20, 130, 70), "Sam", null, "")
        {
            Style = new CommentStyle(new InkColor(0, 0, 255), 2, false, 12, [[new PdfPoint(11, 21), new PdfPoint(12.5, 30)], [new PdfPoint(100, 60)]], false),
        };
        PageId page = record.Document.Pages[1].Id;
        DocumentState document = record.Document with
        {
            Items = record.Document.Items
                .InsertRange(0, [new CommentItem(ItemId.New(), page, 500, 122, 20, 20, note), new CommentItem(ItemId.New(), page, 10, 772, 120, 50, stamp), new CommentItem(ItemId.New(), page, 10, 772, 120, 50, drawing)])
                .Add(new MarkItem(ItemId.New(), page, 5, 5, MarkKind.Tick, 14, InkColor.Blue) { Origin = new ItemOrigin("Reception", new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.Zero)) }),
            CommentPages = [1, 2],
        };
        return record with { Document = document };
    }

    [Fact]
    public void Round_trips_other_apps_comments_and_the_pages_they_are_items_for()
    {
        SessionRecord record = SampleWithComments();
        SessionRecord back = SessionJson.Read(SessionJson.Write(record));
        Assert.Equal(record.Document, back.Document);
        Assert.Equal(record.Document.CommentPages, back.Document.CommentPages);
        Assert.Equal(record.Document.Items.OfType<CommentItem>(), back.Document.Items.OfType<CommentItem>());
    }

    public static TheoryData<string, Action<JsonObject>> BadComments() => new()
    {
        { "unknown kind", json => Comment(json)["kind"] = "sticker" },
        { "page past the end", json => Comment(json)["sourcePage"] = 99 },
        { "date that isn't one", json => Comment(json)["modified"] = "yesterday" },
        { "page not listed", json => json["commentPages"] = JsonNode.Parse("[2]") },
        { "page listed twice", json => json["commentPages"] = JsonNode.Parse("[1, 1]") },
        { "comment in a version 1 record", json => json["version"] = 1 },
        { "comment with an annotation of Chainpen's", json => json["items"]![0]!["annotation"] = JsonNode.Parse("""{"name":"chainpen-x","rect":[0,0,1,1]}""") },
    };

    [Theory]
    [MemberData(nameof(BadComments))]
    public void Rejects_bad_comments(string why, Action<JsonObject> spoil)
    {
        JsonObject json = JsonNode.Parse(SessionJson.Write(SampleWithComments()))!.AsObject();
        spoil(json);
        Assert.Throws<SessionFormatException>(() => SessionJson.Read(Encoding.UTF8.GetBytes(json.ToJsonString())));
        Assert.NotEmpty(why);
    }

    private static JsonObject Comment(JsonObject record) => record["items"]![0]!["comment"]!.AsObject();

    [Fact]
    public void Comments_become_items_once_with_the_same_ids_whatever_the_state()
    {
        DocumentState state = DocumentState.ForSourcePages(2);
        var comment = new Comment(0, 2, "a", CommentKind.Stamp, new PdfBox(100, 700, 200, 750), "", null, "");
        Core.Geometry.PageTransform Transform(PageEntry entry) => new(new SourcePage(new PdfBox(0, 0, 595, 842), Rotation.None), entry.Rotation);

        DocumentState once = state.WithCommentsOf(0, [comment], Transform);
        DocumentState later = ItemEdits.Add(state, new MarkItem(ItemId.New(), state.Pages[0].Id, 5, 5, MarkKind.Tick, 14, InkColor.Blue)).WithCommentsOf(0, [comment], Transform);
        CommentItem item = Assert.IsType<CommentItem>(once.Items[0]);
        Assert.Equal(item.Id, later.Items[0].Id);
        Assert.IsType<MarkItem>(later.Items[1]);
        Assert.Equal(new PageRect(100, 92, 100, 50), new PageRect(item.X, item.Y, item.Width, item.Height));
        Assert.Same(once, once.WithCommentsOf(0, [comment], Transform));
        Assert.Equal([0], once.CommentPages);
    }

    [Fact]
    public void Plain_text_leaves_out_bold_and_alignment_so_older_records_read_the_same()
    {
        string json = System.Text.Encoding.UTF8.GetString(SessionJson.Write(Sample()));
        Assert.Equal(1, CountOf(json, "\"bold\""));
        Assert.Equal(1, CountOf(json, "\"align\":\"right\""));

        static int CountOf(string text, string part) => (text.Length - text.Replace(part, "", StringComparison.Ordinal).Length) / part.Length;
    }

    [Fact]
    public void Signatures_sharing_an_image_store_it_once()
    {
        SessionRecord record = Sample();
        SignatureItem signature = record.Document.Items.OfType<SignatureItem>().Single();
        DocumentState twice = ItemEdits.Add(record.Document, signature with { Id = ItemId.New() });
        JsonNode json = JsonNode.Parse(SessionJson.Write(record with { Document = twice }))!;

        // The signature's image once, plus the sample's pasted picture.
        Assert.Equal(2, json["images"]!.AsArray().Count);
    }

    [Fact]
    public void Read_text_is_kept_and_only_makes_a_version_4_record_when_there_is_some()
    {
        SessionRecord record = Sample();
        JsonNode without = JsonNode.Parse(SessionJson.Write(record))!;
        Assert.Equal(3, without["version"]!.GetValue<int>());
        Assert.Null(without["readText"]);

        var read = ImmutableSortedDictionary.CreateRange(new Dictionary<int, ReadTextPage>
        {
            [0] = new(Rotation.None, [new ReadWord("Form", 0.1, 0.05, 0.08, 0.02), new ReadWord("W", 0.2, 0.05, 0.02, 0.02), new ReadWord("-", 0.22, 0.05, 0.01, 0.02, JoinsPrevious: true), new ReadWord("9", 0.23, 0.05, 0.02, 0.02, JoinsPrevious: true)]),
            [2] = new(Rotation.FromDegrees(90), []),
        });
        byte[] json = SessionJson.Write(record with { Document = record.Document with { ReadText = read } });
        Assert.Equal(4, JsonNode.Parse(json)!["version"]!.GetValue<int>());

        SessionRecord back = SessionJson.Read(json);
        Assert.Equal(read.Keys, back.Document.ReadText.Keys);
        Assert.Equal(read[0], back.Document.ReadText[0]);
        Assert.Equal(Rotation.FromDegrees(90), back.Document.ReadText[2].Turn);
        Assert.Empty(back.Document.ReadText[2].Words);

        // Reading a scan isn't an edit: the document counts as unchanged.
        Assert.Equal(record.Document, back.Document);
    }

    [Theory]
    [InlineData("""[{"source":9,"turn":0,"words":[]}]""")]
    [InlineData("""[{"source":0,"turn":45,"words":[]}]""")]
    [InlineData("""[{"source":0,"turn":0,"words":[["Form",0.9,0.1,0.5,0.02]]}]""")]
    [InlineData("""[{"source":0,"turn":0,"words":[["",0.1,0.1,0.1,0.02]]}]""")]
    [InlineData("""[{"source":0,"turn":0,"words":[["Form",0.1,0.1,0,0.02]]}]""")]
    [InlineData("""[{"source":0,"turn":0,"words":[["Form",0.1,0.1]]}]""")]
    [InlineData("""[{"source":0,"turn":0,"words":[["Form",0.1,0.1,0.1,0.02,false]]}]""")]
    [InlineData("""[{"source":0,"turn":0,"words":[["Form",0.1,0.1,0.1,0.02,true,1]]}]""")]
    [InlineData("""[{"source":0,"turn":0,"words":[]},{"source":0,"turn":0,"words":[]}]""")]
    [InlineData("""[{"source":0,"turn":0,"words":[],"extra":1}]""")]
    public void Rejects_bad_read_text(string readText)
    {
        JsonObject json = JsonNode.Parse(SessionJson.Write(Sample()))!.AsObject();
        json["version"] = 4;
        json["readText"] = JsonNode.Parse(readText);
        Assert.Throws<SessionFormatException>(() => SessionJson.Read(Encoding.UTF8.GetBytes(json.ToJsonString())));

        // Read text in a version 3 record is a property that version doesn't have.
        json["readText"] = JsonNode.Parse("""[{"source":0,"turn":0,"words":[]}]""");
        json["version"] = 3;
        Assert.Throws<SessionFormatException>(() => SessionJson.Read(Encoding.UTF8.GetBytes(json.ToJsonString())));
    }

    public static TheoryData<string, string> Tampering() => new()
    {
        { "unknown property", """{"surprise":1}""" },
        { "wrong format", """{"format":"something-else"}""" },
        { "future version", """{"version":5}""" },
        { "version before the first", """{"version":0}""" },
        { "page count out of range", """{"sourcePageCount":0}""" },
        { "bad fingerprint", """{"base":{"length":8,"sha256":"XYZ"}}""" },
        { "original longer than content", """{"base":{"length":99999,"sha256":"0000000000000000000000000000000000000000000000000000000000000000"}}""" },
        { "no pages", """{"pages":[]}""" },
        { "wrong type", """{"pages":"none"}""" },
        { "nested too deep", """{"items":[[[[[[[[[[[]]]]]]]]]]]}""" },
    };

    [Theory]
    [MemberData(nameof(Tampering))]
    public void Rejects_tampered_records(string why, string patch)
    {
        JsonObject json = JsonNode.Parse(SessionJson.Write(Sample()))!.AsObject();
        foreach (var (key, value) in JsonNode.Parse(patch)!.AsObject())
        {
            json[key] = value?.DeepClone();
        }

        var ex = Assert.Throws<SessionFormatException>(() => SessionJson.Read(Encoding.UTF8.GetBytes(json.ToJsonString())));
        Assert.False(string.IsNullOrEmpty(ex.Message), why);
    }

    public static TheoryData<string, Action<JsonObject>> BadItems() => new()
    {
        { "item on a missing page", item => item["page"] = Guid.NewGuid().ToString("N") },
        { "coordinate is NaN text", item => item["x"] = "NaN" },
        { "coordinate far off the page", item => item["x"] = 1e9 },
        { "unknown type", item => item["type"] = "sticker" },
        { "missing id", item => item.Remove("id") },
        { "extra property", item => item["script"] = "alert(1)" },
    };

    [Theory]
    [MemberData(nameof(BadItems))]
    public void Rejects_bad_items(string why, Action<JsonObject> spoil)
    {
        JsonObject json = JsonNode.Parse(SessionJson.Write(Sample()))!.AsObject();
        spoil(json["items"]![0]!.AsObject());
        Assert.Throws<SessionFormatException>(() => SessionJson.Read(Encoding.UTF8.GetBytes(json.ToJsonString())));
        Assert.NotEmpty(why);
    }

    [Fact]
    public void Rejects_duplicate_ids_bad_ink_and_non_png_images()
    {
        JsonObject json = JsonNode.Parse(SessionJson.Write(Sample()))!.AsObject();
        JsonArray items = json["items"]!.AsArray();

        var duplicate = (JsonObject)json.DeepClone();
        duplicate["items"]![1]!["id"] = items[0]!["id"]!.GetValue<string>();
        Assert.Throws<SessionFormatException>(() => SessionJson.Read(Encoding.UTF8.GetBytes(duplicate.ToJsonString())));

        var ink = (JsonObject)json.DeepClone();
        JsonObject inkItem = ink["items"]!.AsArray().Single(i => i!["type"]!.GetValue<string>() == "ink")!.AsObject();
        inkItem["strokes"] = JsonNode.Parse("[[0.5, 2]]");
        Assert.Throws<SessionFormatException>(() => SessionJson.Read(Encoding.UTF8.GetBytes(ink.ToJsonString())));
        inkItem["strokes"] = JsonNode.Parse("[[0.5]]");
        Assert.Throws<SessionFormatException>(() => SessionJson.Read(Encoding.UTF8.GetBytes(ink.ToJsonString())));

        var image = (JsonObject)json.DeepClone();
        image["images"]![0]!["png"] = Convert.ToBase64String("<svg/>"u8);
        Assert.Throws<SessionFormatException>(() => SessionJson.Read(Encoding.UTF8.GetBytes(image.ToJsonString())));
    }

    /// <summary>
    /// Mutates a valid record thousands of ways (flipped bytes, truncation, spliced bytes). Every result must either
    /// read cleanly or throw <see cref="SessionFormatException"/>; nothing else may escape.
    /// </summary>
    [Fact]
    public void Fuzzed_records_never_throw_anything_else()
    {
        byte[] valid = SessionJson.Write(Sample());
        var random = new Random(20261118);
        int rejected = 0;
        for (int i = 0; i < 5000; i++)
        {
            byte[] mutated = Mutate(valid, random);
            try
            {
                SessionJson.Read(mutated);
            }
            catch (SessionFormatException)
            {
                rejected++;
            }
        }

        Assert.True(rejected > 4000, $"only {rejected} of 5000 mutations were rejected");
    }

    internal static byte[] Mutate(byte[] valid, Random random)
    {
        byte[] data = (byte[])valid.Clone();
        switch (random.Next(4))
        {
            case 0:
                for (int n = random.Next(1, 4); n > 0; n--)
                {
                    data[random.Next(data.Length)] = (byte)random.Next(256);
                }

                return data;
            case 1:
                return data[..random.Next(data.Length)];
            case 2:
            {
                int at = random.Next(data.Length);
                string[] tokens = ["{", "}", "[", "]", ",", "\"", "-1e999", "null", "9999999999999999999999"];
                byte[] junk = Encoding.ASCII.GetBytes(tokens[random.Next(tokens.Length)]);
                return [.. data[..at], .. junk, .. data[at..]];
            }

            default:
            {
                // Swap two token-ish characters (often turns numbers into strings or breaks nesting).
                int a = random.Next(data.Length), b = random.Next(data.Length);
                (data[a], data[b]) = (data[b], data[a]);
                return data;
            }
        }
    }
}

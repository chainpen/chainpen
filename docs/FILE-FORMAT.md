# Chainpen working-copy format (version 4)

A Chainpen **working copy** is an ordinary PDF that other readers display normally. Each added item is a standard PDF annotation, so other apps (Acrobat, Preview, Edge) can change it too. Chainpen also stores an **editable record** inside it, so it can restore every added item exactly when the file is reopened. Final copies never contain the record, and draw every item into the page instead.

Code: `src/Chainpen.Core/Session/` (`SessionStore`, `SessionJson`, `SessionRecord`).

## Where the record lives

The record is the last **incremental update** in the file. Before it, the file holds the clean original and PDFium's incremental update with the finished pages, so other readers show every item:

```
<the clean original>                    ← "base": every opened and added page, unencrypted, nothing drawn in
<PDFium's incremental update>           ← pages reordered, rotated and duplicated; items added as annotations
                                           (the two together are "content")
N 0 obj
<</Type/ChainpenSession/Filter/FlateDecode/Length L>>
stream
<zlib-compressed JSON record>
endstream
endobj
xref
N 1
OOOOOOOOOO 00000 n
trailer
<</Size N+1 /Root … /Info … /ID … /Encrypt … /Prev P /ChainpenSession N 0 R>>
startxref
X
%%EOF
```

- `/ChainpenSession` is a private trailer key. Other readers ignore it, and the update adds no visible object, so nothing shows in attachment panels.
- `/Root`, `/Info`, `/ID` and `/Encrypt` are copied from the previous trailer. `/Prev` points at the previous cross-reference section (classic table or xref stream).
- Saving again starts from the clean original, not from the last save, so the file doesn't keep growing.
- Code that writes it: `src/Chainpen.Pdf/Export/DocumentWriter.cs`. A final copy (Export) is written by the same code as a full, compact file with no record and none of the original's unused pages.

## Items as annotations

Every item except whiteout is saved as a standard annotation with its own appearance stream, drawn exactly as a final copy would draw it into the page (the same paths, Noto subset and images). Each has `/F 4` (Print) and a `/NM` of `chainpen-` followed by the item's `id`, which the record refers to.

| Item | Annotation | Entries other apps use |
|---|---|---|
| `text` | FreeText | `/Contents` (the text), `/DA` (colour, `/Helv` at the item's size), `/IT /FreeTextTypeWriter`, `/Q` (alignment), `/BS` width 0 |
| `mark` | Stamp | `/C` |
| `signature` | Stamp | `/F` also has Locked (128), so other apps don't let it be moved or changed |
| `picture` | Stamp | |
| `shape` rectangle, ellipse | Square, Circle | `/C`, `/BS` width, `/RD` (how far inside `/Rect` the shape is drawn) |
| `shape` line, arrow | Line | `/C`, `/BS` width, `/L` (start and end), `/LE [/None /None]` or `[/None /OpenArrow]` |
| `shape` highlight | Highlight | `/C`, `/QuadPoints` (one area) |
| `ink` | Ink | `/C`, `/BS` width, `/InkList` |
| `note` | Text, `/Name /Comment`, with a Popup | `/Contents` (the words), `/T` (the name, left out when none was given), `/M`, `/CreationDate`, `/C` yellow, `/Popup`; flags Print, NoZoom, NoRotate (28). Its appearance is the pin without its number |
| a note's reply | Text with `/IRT` (the note) and `/RT /R` | `/Contents`, `/T`, `/M`, `/CreationDate`, no appearance; flags 28 (not Hidden: apps that see Hidden hide the reply from their comment lists too) |
| a note's review state | Text with `/IRT`, `/StateModel /Review`, `/State /Completed` (resolved) or `/None` (reopened) | `/T` (who), `/M` (when); flags 30 (Hidden as well) |

- **Whiteout** is drawn into the page content, never an annotation. So is anything a later whiteout on the same page overlaps, so other apps hide it under the whiteout as Chainpen does; neither has an annotation in the record.
- Annotations are added to the page's `/Annots` in the items' order, so they stack as in Chainpen, above any the page already had.
- PDFium only builds appearances from page objects for stamps and ink, so each annotation is made as one of those with a private `/ChainpenPending` placeholder, then given its real subtype and the entries above in the same update (`src/Chainpen.Pdf/Export/AnnotationFinisher.cs`). No placeholder is left in a saved file.
- References between annotations (a note's `/Popup`, the popup's `/Parent`, a reply's `/IRT`) are written the same way, once the update says which object each annotation is. A reply Chainpen adds to another app's note points at that app's Text annotation: while saving, the note carries a private `/ChainpenTarget` mark so its object can be found, and the mark is blanked out with spaces before the file is written.
- A note's popup is named `chainpen-<id>-popup`, a reply `chainpen-<id>-r<reply id>` and a review state `chainpen-<id>-state`. Replies and states also carry `/ChainpenPart`, their own name, so they're still known as Chainpen's after an app drops `/NM` (A11).
- Another app's note stays that app's annotation: the working copy moves it (with its popup), changes its `/Contents` (and `/M`) when its words were changed here, removes the replies deleted here, and adds Chainpen's own replies and state beside it. Deleting the note removes it with its popup and every annotation in its thread.

## Detecting changes by other apps

PDFium and some other writers keep unknown trailer keys when they resave a file, so the key surviving proves nothing. On open, Chainpen checks:

1. `content.sha256` matches the first `content.length` bytes of the file, and
2. Chainpen's update is the only one after those bytes, and
3. `base.sha256` matches the first `base.length` bytes (the clean original, needed to restore clean pages).

All three → **Intact**: restore. Otherwise → **ChangedElsewhere** (FS-954): open the file as it is now. Chainpen's annotations (found by `/NM`) become its items again, with the other app's changes: a moved annotation moves its item; a resized one stretches it the same way (shapes, highlights, drawings, signatures and pictures take the new size; a tick or cross stays square, the size of its smaller side; text and notes only move, since resizing a text box changes the box, not its words); new words come from `/Contents`; a note keeps its own replies that are still there (with any new words), and replies and review states another app added to it become part of it (the latest state wins) and leave the file; and a text item's new size or colour from `/DA`. They are taken out of the file shown and saved from; items whose annotation is gone are deleted; other apps' comments, new ones included, are read again; whiteout stays an item over the whiteout now drawn into the page, so a final copy still removes what it covers. When the clean original is still at the start of the file (check 3), undo brings back the earlier save; when it isn't (another app saved the whole file anew), it can't. If the record can't be read → **Damaged**: open as a normal PDF.

Whiteout from a file opened this way is fixed in place (`"fixed": true`): it's drawn into the page by then, so it can't be moved, resized or deleted, and a final copy still removes what it covers.

### Saved by Preview (A11)

macOS PDFKit, which Preview saves through, rewrites the whole file and drops the record's trailer key, every `/NM`, and private keys everywhere except on annotations. So each of Chainpen's annotations also carries `/ChainpenItem`: the item as the record writes it (UTF-8 JSON, base64 in a literal string), and page 1 carries one more annotation, `/Subtype /Square`, `/NM (chainpen-record)`, `/F 226` (Hidden, NoView, ReadOnly, Locked: never shown or printed), whose `/ChainpenRecord` is the whole record compressed with zlib, in base64. Its `base` and `content` are both the clean original's fingerprint: the file it's read back from has been saved anew anyway. A record whose key would be longer than 48 MB isn't copied this way.

On open, a file with no record whose Info `/Producer` contains `Quartz PDFContext` and that has a `/ChainpenRecord` is read as **SavedByPreview**: the record is read strictly from it (size-limited like the record, and refused as a whole if anything is wrong), and items are matched to their annotations by the id in `/ChainpenItem` (base64 of at most 4 MB, parsed as JSON for its `id` only), then handled as for ChangedElsewhere: moves, resizes, new words and new text sizes or colours applied, items whose annotation is gone deleted, whiteout fixed in place. The earlier save can't come back. Without a readable record the file opens as an ordinary PDF and the annotations are other apps' comments.

## The JSON record

UTF-8 JSON. The reader is strict. It rejects the whole record on an unknown or missing property, a wrong type, an out-of-range number, a duplicate id or a dangling reference. Limits: 64 MB per record, 10,000 pages, 100,000 items, 10,000 characters per text item, 200,000 pen points, 8 MB per signature image, 20,000 read words per page and 200 characters per read word.

```json
{
  "format": "chainpen-session",
  "version": 3,
  "base": { "length": 12345, "sha256": "<64 lowercase hex>" },
  "content": { "length": 23456, "sha256": "<64 lowercase hex>" },
  "sourcePageCount": 4,
  "pages": [ { "id": "<32 hex>", "source": 0, "rotation": 90 } ],
  "images": [ { "id": "<32 hex>", "png": "<base64>", "pixelWidth": 480, "pixelHeight": 160 } ],
  "items": [ … ],
  "fields": [ { "name": "A.NOM", "value": "Lee" } ],
  "commentPages": [ 0, 1 ],
  "readText": [ { "source": 2, "turn": 0, "words": [ ["Form", 0.0812, 0.0431, 0.0601, 0.0152] ] } ]
}
```

- `pages` is the page list in display order. `source` is a 0-based page index in the clean original. `rotation` is the extra clockwise rotation added in Chainpen (0, 90, 180 or 270).
- Any item may have `"fixed": true` (version 2): whiteout from a file another app saved anew, drawn into the page, so it can't be moved, resized or deleted.
- Any item may have `origin` (version 2): `{ "author": "…", "modified": "…" }`, when it was another app's comment changed in Chainpen (its `/T` and `/M`; `modified` is optional). It's saved as Chainpen's annotation with that author, and drawn into a final copy like everything else.
- `commentPages` (optional, version 2) lists the source pages whose comments from other apps are `comment` items (FS-954), or notes with a `source` (version 3). Each comment on those pages that's still in the document is an item; a working copy moves each one to where its item is and removes the ones whose item was deleted. Comments on pages not listed (they hadn't loaded when the file was saved) are left exactly as the file has them, and become items when Chainpen next opens it. Left out when empty.
- `fields` (optional) holds values typed into the PDF's own form fields, by full field name: the text, the chosen option (a multi-select list's chosen options one per line, separated by `\n`), or for check boxes and radio buttons their on-value or `Off`. Only fields changed in Chainpen are listed; it's left out when there are none. Names are up to 1,000 characters and unique.
- `readText` (optional, version 4) is the text read from scanned pages (FS-953), so they aren't read again. Each entry is one source page (`source`, a 0-based page index in the clean original, listed once) and `turn`, the extra clockwise rotation (0, 90, 180 or 270) on top of the page's own /Rotate that the page was read at; sideways scans are read upright. `words` are in reading order, each `[text, left, top, width, height]`, or with a sixth element `true` for a piece that follows the one before with no space between: the text (1–200 characters) and its box as fractions (0–1) of the width and height of the page as it was read, from its top-left corner, rounded to 5 decimal places. Words are split from the punctuation around them so each has its own box: `$120.00` is `$`, `120`, `.` and `00`, the last three joined. An entry with no words is a page that was read where no text was found. It isn't something the person changed, so it doesn't make a document count as changed. Pages that have been deleted aren't listed. Left out when there's none.
- Every item has `type`, `id`, `page` (a page `id`), and `x`, `y`. Coordinates are PDF points from the top-left of the page as displayed, with y pointing down.
- An item saved as an annotation also has `annotation`: `{ "name": "chainpen-<id>", "rect": [left, bottom, right, top] }`, the annotation's `/NM` and its `/Rect` when saved, in PDF user space of the saved page, to a hundredth of a point. Names are up to 128 characters and unique; whiteout never has one. Other apps may drop private keys when they rewrite an annotation, so the match is by `/NM`, and the saved `rect` tells a moved annotation from one that's unchanged.

| `type` | Other properties |
|---|---|
| `text` | `text` (lines separated by `\n`), `fontSize` (6–72), `color` (`#rrggbb`); optional `bold` (`true`) and `align` (`centre` or `right`), left out for regular, left-aligned text. `x`, `y` is the top-left of the first line; each line is `1.2 × fontSize` tall with its baseline at the line's top plus the Noto Sans ascent, unkerned. Aligned lines start where a shorter line leaves space within the longest line's width. Bold is the same glyphs outlined with a stroke `0.05 × fontSize` wide, so it measures like regular text |
| `mark` | `kind` (`tick` or `cross`), `size` (6–72), `color` |
| `signature` | `kind` (`signature` or `initials`), `image` (an `images` id), `width`, `height` |
| `picture` | `image` (an `images` id), `width`, `height`. A picture pasted from another app. It was added to version 1 without a version change (FS-977), so Chainpen versions before it reject such records as unknown |
| `shape` | `shape` (`rectangle`, `ellipse`, `line`, `arrow`, `highlight`, `whiteout`), `width`, `height`, `color`, `strokeWidth` (0.5–20), `flipX`, `flipY` |
| `ink` | `width`, `height`, `color`, `strokeWidth`, `strokes`: arrays of flat `[x0, y0, x1, y1, …]` fractions (0–1) of `width` and `height` |
| `note` | Version 3. A note: `text` (lines separated by `\n`, up to 10,000 characters), `author` (empty when no name was given); optional `created` and `modified` (ISO 8601; `created` is missing only for another app's note that didn't say), `replies`, `status` and `source`. `x`, `y` is the pin's top-left; the pin is 20 points square. Each reply: `id` (32 hex, unique in the note), `author`, `text`, optional `created`, and `source`, the index of another app's reply annotation it was read from. Up to 1,000 replies. `status`: `resolved` (`true` or `false`), `author`, optional `changed`, and `source` for another app's state annotation. `source` is another app's note (N6), as a `comment` object of kind `stickyNote`; it has no `annotation` |
| `comment` | Version 2. Another app's comment or mark, kept as that app drew it: `width`, `height` (its box on the page as displayed) and `comment`: `sourcePage`, `index` (its place in that page's `/Annots` in the clean original), `name` (its `/NM`, or empty), `kind` (`textBox`, `drawing`, `rectangle`, `ellipse`, `line`, `highlight`, `stamp`, `stickyNote`, `textMarkup`, `polygon`, `other`), `rect` (its `/Rect` in the clean original), `author` (`/T`), `contents` (`/Contents`); optional `modified` (`/M`, ISO 8601), `locked` and `contentsLocked` (`true`), for a note (version 3) `thread`: its `replies` and `status` as the clean original has them (as for `note`), optional `created`, and `members`, the indexes of every reply and state annotation in its thread, and for kinds that can be changed `style`: `strokeWidth`, `fontSize`, `points` (flat `[x0, y0, x1, y1, …]` runs in PDF user space: a line's two ends, each pen stroke, or each highlight area's four corners) and optional `color`, `filled` and `arrow`. It has no `annotation`: it stays the other app's annotation |

## Versioning

`version` changes whenever a reader of the previous version would misread a record. Readers reject versions they don't know, and the file then opens as a normal PDF.

| Version | What changed |
|---|---|
| 1 | The first. Items were drawn into the page content. Later version 1 records can also hold `picture` items. |
| 2 | Items are saved as annotations (FS-954): items have `annotation`, other apps' comments are `comment` items, and `commentPages` lists their pages. |
| 3 | Notes: `note` items, and `thread` on another app's note. In version 2 another app's note was a `comment` of kind `stickyNote`, and it still reads as one. |
| 4 | `readText`: text read from scanned pages (FS-953). |

Chainpen reads versions 1 to 4. It writes version 4 when the record has `readText`, and version 3 otherwise, so a working copy with no read text still opens in Chainpen versions that read version 3. A version 1 record opens with no annotations; `annotation` in a version 1 record rejects it. `readText` in a record before version 4 rejects it.

---

# Saved signatures file (version 1)

Signatures and initials the person chose to keep live in `signatures.dat` in the app data folder (`~/Library/Application Support/Chainpen`, `%APPDATA%\Chainpen`, `$XDG_CONFIG_HOME/Chainpen`). It never leaves the computer, and it isn't part of any PDF.

Code: `src/Chainpen.App/Platform/Signatures/` (`SavedSignatureStore`, the key vaults).

## Layout

```
"FSSIG" 0x01      magic and format version (6 bytes)
mode              0 = plain JSON follows, 1 = encrypted (1 byte)
mode 1 only:      nonce (12 bytes), tag (16 bytes), ciphertext
```

- Encryption is AES-256-GCM. The associated data is the 7-byte header, so the mode can't be changed without the tag failing.
- The 32-byte key lives in the system's secret store: the login Keychain on macOS (generic password, service `Chainpen`, account `Saved signatures key`), a DPAPI-protected `signatures.key` beside the file on Windows, and the Secret Service via `secret-tool` on Linux (attributes `application=chainpen`, `purpose=saved-signatures-key`). Without a secret store (Linux with no keyring), the file is plain.
- The file is created readable and writable by its owner only, and replaced atomically (written to `.tmp`, then moved).

## Reading

- **Key store locked or refused** (for example Keychain access denied): nothing is shown and the file is left untouched; keeping new signatures is off until the key is available again.
- **No key can open it** (the tag fails, the key is gone, or the file is damaged): it's renamed `signatures.dat.unreadable` and the person starts with none.
- A plain file is encrypted the next time it's written, once a secret store is available.

## The JSON

```json
{
  "items": [
    { "id": "<32 hex>", "kind": "signature", "method": "drawn", "png": "<base64>", "pixelWidth": 480, "pixelHeight": 120, "lastUsed": "2026-11-18T02:15:00+00:00" }
  ]
}
```

- `kind` is `signature` or `initials`; `method` is `drawn`, `typed` or `photo`. Records with an unknown value, a bad id or size, or a PNG over 8 MB are skipped.
- Up to 6 of each kind. Keeping a seventh drops the one with the oldest `lastUsed`, and placing a saved one updates its `lastUsed`.
- `id` is also the image id placed items refer to in a working copy, so a placed signature and its saved original share an id. Removing a saved one doesn't touch documents.

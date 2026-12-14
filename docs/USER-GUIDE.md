# Chainpen user guide

Chainpen fills in and signs documents, especially scans and photos of paper forms that have no fillable fields. Everything stays on your computer: there's no account and nothing is uploaded.

## Try it first

The first time you open Chainpen, the start screen offers **Try it with a practice form**. The practice form is an example of a scanned paper form, and a note at the top says so. Like most forms you'll fill in, its boxes and lines are only part of the picture, so you choose a tool and then click where each answer goes. A guide in the corner takes you through it one step at a time: tick a box, write your name, sign and export. It lights up the button to choose in orange with an arrow pointing at it (the arrow bounces briefly, unless your computer is set to reduce motion), then outlines the place to click, and moves on as you do each step. **Skip guide** closes it. **Help → Try the practice form** opens the practice form and its guide again whenever you like (in a new window if a document is open).

## Open a document

- **Open…** (⌘O / Ctrl+O), drop files on the window, or pick one from **Recent** on the start screen or **File › Open recent**, which shows the file's folder when you point at it.
- PDFs, JPGs, PNGs and other pictures all work. Several files open as one document, in the order you chose.
- If a document is already open, Chainpen asks whether to add the pages to it or open them in a new window. It never replaces what you're working on.
- If the file's owner protected it against changes, Chainpen says so and asks: **View only**, **Edit anyway** (if you're allowed to fill it in), or **Don't open**. In View only, nothing can be added or saved until you choose **Edit anyway** in the bar above the page.
- The window can be as small as 400 × 400. In a narrow one the toolbar shows icons only, keeps Undo, Redo, Save and Export in the menus (Save and Export are also under **More**), and the Pages panel hides to leave room for the page; **View › Show or hide pages** brings it back.

## Find words

- **Find** (⌘F / Ctrl+F), the magnifying glass on the toolbar, or Edit → **Find…** opens a find bar above the page. Type the words you're looking for.
- Every match is highlighted on the pages, the current one in a deeper colour with an outline, and the Pages panel and **Organise pages** show how many matches each page has. The bar says which match you're on, such as "2 of 5".
- **Return** or **Next** (⌘G / Ctrl+G, or F3) goes to the next match; **Shift+Return** or **Previous** (⇧⌘G / Ctrl+Shift+G, or Shift+F3) goes back. Find starts from the page you're on.
- Capital letters and accents don't matter, and words that wrap onto the next line are still found. Text you've typed in Chainpen is searched as well as the document's own.
- Scans and photos are pictures of paper, so they have no text to search until it's read. On a Mac and on Windows, Chainpen reads them in the background once a document opens, with the system's own text recognition, on your computer: a page at a time, about a second or two each, and a scan lying on its side or upside down is read the right way round. The status bar shows how far it's got; so does the find bar while it's open, with **Stop reading**. Matches appear as pages are read. Their words are then found and highlighted like any other text, and saving keeps what was read in your working copy, so it isn't read again. To read pages only when you ask, turn off **Settings → Scanned pages → Read the text on scanned pages**; the find bar then says which pages it couldn't search and offers **Read text on scanned pages**. On Windows it reads the languages whose text recognition is installed, normally your display language (Settings → Time & language → Language & region → language options → Optical character recognition). It waits while your Mac is in Low Power Mode or Windows battery saver is on. Reading isn't available on Linux yet, so there the bar says which pages it couldn't search.
- **Esc** or **Close find** closes the bar and takes you back to the page. Your words are kept for the next time.

## Fill it in

Choose a tool on the toolbar, then click on the page:

| Tool | What it does |
|---|---|
| **Text** | Click and type. Enter starts a new line; Esc or a click elsewhere finishes. **B** (⌘B / Ctrl+B) makes it bold. |
| **Tick** / **Cross** | Click each box. The tool stays on until you choose another or press Esc. |
| **Date** | Adds today's date in the format chosen in **Settings → Date format**, then goes back to Select with the date selected so you can nudge it into place. |
| **Sign** | Choose or make a signature, then click where it goes. |
| **Shapes** | Rectangle, ellipse, line, arrow, highlight or whiteout: drag, or click for a standard size. Drag either end of a selected line or arrow to point it any way. |
| **Draw** | Freehand. Strokes join into one drawing until you press Done or Esc. |

Each tool also has a letter: **V** Select, **T** Text, **C** Tick, **X** Cross, **D** Date, **S** Sign, **R** Shapes, **P** Draw. They're off unless you turn them on in **Settings → Keyboard**.

**Forms with fillable fields**: fields are tinted blue, and a note says how many there are when the form opens. With Select or Text, click one to fill it (Tick and Cross tick the form's own boxes too): type into a text field (Enter finishes), click a check box or radio button, or pick from a list (in a list that allows several answers, each click adds or removes one). The keyboard works as in a web browser. Tab moves from field to field in the order the form sets (a group of radio buttons is one stop), and selects a text field's contents so typing replaces them. Space or Enter ticks a box, chooses a radio button or opens a list. The arrow keys move round a question's radio buttons and change a list's or drop-down's choice. In a list that allows several answers, the arrows move the dotted outline, Space ticks or unticks that row, and Shift+arrows choose a run of rows. Filled fields are kept in the working copy and the final copy, where they still work in other PDF apps. Read-only fields, such as totals a form works out, can't be changed, and form buttons such as Reset or Submit don't run in Chainpen. Click a signature field to sign straight into it. Some drop-downs also take an answer of your own: choose **Type an answer…**. Empty fields show up in the gap hints before you export. When you export, **Lock the form's fields** (ticked unless you untick it) makes the answers read-only in the final copy, so the person you send it to can't change them. With a screen reader, each field is read out as you reach it, with its answer, and the fields near the page in view can be explored and filled with the screen reader's own commands. The bar above the page shows the field in use and the keys that work in it.

On the practice form, clicking an empty part of the page with **Select** does nothing to the page itself, so Chainpen says to choose a tool first and lights up **Tick**, **Text** and **Sign**. On your own documents that click just clears the selection.

With **Select**, click anything you added to move, resize, recolour or delete it. Shift- or ⌘/Ctrl-click adds to the selection; drag on empty paper to select several. On the page, Tab steps through what you've added; arrow keys nudge (Shift for bigger steps). Every change can be undone (⌘Z / Ctrl+Z), and right after deleting, a note at the bottom offers **Undo** too.

**Paste** (⌘V / Ctrl+V) brings in text or a picture copied from another app. A picture lands in the middle of the page in view; drag a corner to size it.

## Notes

A note is a numbered pin on the page that opens to its words, so it never covers the form. Other PDF apps (Acrobat, Preview, Edge) show your notes as their own comments.

- **Add one:** choose **Note** on the toolbar or **Notes → Add a note** (⌘⇧N / Ctrl+Shift+N, or N with single-letter tools on), click where it belongs, and write. ⌘Enter / Ctrl+Enter or **Done** finishes; Enter starts a new line. A note left empty goes away. The first note asks for the name shown on your notes; it's optional, kept on this computer and changed in **Settings → Notes**. Chainpen never takes it from your account.
- **Open one:** click its pin, select it and choose **Open** in the bar under the toolbar (which also has **Resolve** and **Delete**), or Tab to it on the page (a preview shows its first words) and press Enter. Screen readers find each pin as a button named with its number, who wrote it, whether it's resolved and how many replies it has. An open note shows who wrote it and when, its replies, and a **Reply** box (Return adds a line; the **Reply** button or ⌘Enter / Ctrl+Enter sends). Its **⋯** menu has **Resolve** (or **Reopen**), **Edit words** and **Delete note**; a resolved note also shows **Reopen** beside its **Resolved** label. Esc closes it back to its pin. Deleting a note offers Undo.
- **Notes panel:** the note count in the status bar, or **Notes → Show or hide notes** in the menu bar (⌘⇧L / Ctrl+Shift+L), lists them by page, with **Open**, **Resolved** and **All**. Choose one to go to it, or resolve or reopen it from its entry. The note you're on is always listed, and an open note moves into view beside the panel. **Previous note** and **Next note**, or ⌘⇧↑ / ⌘⇧↓ (Ctrl+Shift+↑ / ↓) when you're not typing, step through them in page order. F6 reaches the panel too.
- A note written here without a name shows as **You**; another app's note without one shows as **Unknown author**, as it does on the final copy's notes page.
- **Notes from other apps** are notes here too, marked **From another app**: you can reply, resolve, move or delete them, and change their words with **Edit words**.
- In the smallest windows an open note becomes a sheet along the bottom with Previous and Next, and the panel covers the page.

## Signatures and initials

**Sign** opens the signature window. Switch between **Signature** and **Initials** at the top, then:

- **Draw** with a mouse, trackpad, pen (pressure works) or finger;
- **Type** your name and pick a handwriting style; or
- **Photo or scan**: Chainpen removes the paper so only the ink remains (untick it if parts disappear).

Tick **Keep … on this computer** to reuse it next time. Kept signatures are encrypted with your computer's keychain and never leave it. On Linux without a keyring they're kept unencrypted, readable only by you, and Chainpen says so before you keep one. Remove them in **Settings**. If the keychain won't hand over their key, Chainpen keeps them locked rather than losing them; if the key never comes back, **Start again without them…** in Settings lets you keep new ones.

## Organise pages

Switch to **Organise pages** at the top left. Click pages to select them (Shift-click for a range, ⌘/Ctrl-click to add), then rotate, duplicate, move or delete them from the violet bar, the page's **⋯** menu, or by right-clicking. Drag pages to reorder them, or drop files between pages to insert them. A document always keeps at least one page.

## Save and send

- **Save** (⌘S / Ctrl+S) keeps your **working copy**. Reopen it in Chainpen later and everything you added can still be changed. Other PDF readers show the finished pages, and in apps such as Acrobat, Preview and Edge your text, ticks, shapes, highlights, drawings and pictures are comments and marks that can be changed there too. Your signature and initials are locked there, and whiteout is part of the page. The first time you save something you've added, a note under the toolbar says so; selecting a signature or initials says it's locked in other apps, though you can still change it in Chainpen.
- **Export final copy…** (⌘E / Ctrl+E) makes the **file to send**. It looks the same in every PDF reader and can't be changed. This is the one to email or upload, especially when it contains your signature. It needs a name of its own: Chainpen won't let it replace the file you opened or your working copy.
- **Comments and marks from other apps.** When a PDF you open has comments that another app added (text boxes, drawings, stamps, notes and the like), a bar under the toolbar says how many comments and marks and how many notes, and **What can I change?** lists each kind and what you can do with it. Each shows as its app drew it. Select one to see who added it and when. Text boxes, drawings, rectangles, ellipses, lines and highlights can be changed like anything you add: double-click a text box (or press Enter) to change its words, or change a colour, size or shape, and it's redrawn in Chainpen's style, keeping its own colour as a fourth swatch and who added it. Stamps can be moved or deleted, and notes another app added are notes here too, with their replies and whether they're resolved (select one to copy its words, move it or delete it with its replies). Underlines and other kinds can be deleted, and ones their author locked can't be moved, changed or deleted. Undo works as for anything you add, and saving the working copy keeps the rest as they were. A form whose fields are all locked says so when it opens; you can still add ticks, text and a signature on top.
- **A working copy changed in another app.** If someone changes your working copy in another PDF app (moves or resizes a tick, a shape or your signature, retypes your text, adds a note) and you open it again, Chainpen opens it as it is now and lists what changed. Your ticks, text, shapes and signature can still be changed, with the other app's changes; **Show changes on the page** selects them. Whiteout is now part of the page, but what it covers is still removed when you export a final copy. **Undo** brings back your earlier save instead. If the other app saved the whole file anew, a note says so, and the earlier save can't come back. If the working copy was saved in **Preview**, which keeps less of what Chainpen writes, a note says so: Chainpen finds your edits again as you left them in Preview: moved, resized, retyped, set in another size or colour, or deleted. Resizing a text box in Preview changes the box, not the words, so text keeps its size unless you chose a new one, but whiteout is fixed in place and your earlier saves can't come back. **What came back?** lists what was found, what's fixed, and what Preview added. The status line says "Working copy · saved by Preview" until you save.
- Comments and marks that other apps added to the PDF (text boxes, stamps, highlights and the like) are drawn into the final copy's pages where they are now, like your own edits, so they can't be changed; your working copy keeps them as comments. The Export dialog says how many, and **See what they are** lists them. Links and the form's own fields keep working.
- **Notes** aren't drawn in: a note's words only show when it's opened. By default the final copy has a small number where each note was and a page at the end that lists every note, with its page, who wrote it and when, and its replies. Choose **Leave them out** in the Export dialog to send the form without them; your working copy keeps them either way. Resolved notes are left out unless you tick **Include resolved notes**.
- After exporting on a Mac, **Share…** on the notice sends the final copy with Mail, Messages, AirDrop and more.
- **Print…** (⌘P / Ctrl+P) prints the document as the final copy looks, through your computer's print dialog (on Linux it opens in your PDF viewer to print from there).
- Before exporting, Chainpen lists **possible gaps** on the pages you've added to: boxes with none ticked, and blanks after labels like "Name:" or "Date:" or along a line, with nothing in them. **Show me** takes you to each one with the right tool ready; **Next gap** moves on and **Back to export** returns. They're hints: Chainpen can't tell what's meant to be filled, and it doesn't look at pages you haven't touched or at boxes and blanks drawn only as table cells.
- Whiteout removes what it covers from the final copy: covered text is deleted and covered parts of a scan are made white, so nothing can be copied or uncovered. If it only partly covers some text, a line or a picture with see-through parts, that whole page is saved as a picture, so its text can't be searched or copied. Your working copy keeps everything, so the whiteout can still be moved.

If Chainpen closes unexpectedly, your unsaved changes are offered back the next time you start it. Recovery copies are kept for 30 days (change this in Settings). If you saved the file again after the recovery copy was kept, the file is the newer of the two: it opens as usual from Recent, the older unsaved changes have a row of their own, and saving them asks for a new name so neither replaces the other.

## Settings

**Settings** (⌘, / Ctrl+,, or the button on the start screen): language, appearance (match your computer, light or dark), saved signatures and initials, how long recovery copies are kept, the date format, the name shown on your notes, single-letter tool keys, and crash reports. Chainpen speaks English, German (Deutsch) and Japanese (日本語). It follows your computer's language, or the one you choose under **Language**, which applies straight away to every open window without closing your documents. The German and Japanese translations are drafts still being checked by native speakers. The `chainpen` command always speaks English. The date format (DD/MM/YYYY, MM/DD/YYYY, YYYY-MM-DD, YYYY/MM/DD or DD.MM.YYYY) starts as the one closest to your computer's region, and applies to dates you add with the Date tool and dates Chainpen shows; dates already on a document don't change. Crash reports are off unless you turn them on (Chainpen also asks once, on its second start). When on, a short report is kept on this computer if something goes wrong. It holds the app version, your system and the code that failed, never your documents, signatures or file names. Next start, **Review and send…** opens it as a GitHub issue you can read before sending.

## Keyboard

The keyboard button on the toolbar (or Help → Keyboard shortcuts) lists every shortcut. F6 moves between the toolbar, page list, page and status bar.

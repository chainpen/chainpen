# Translations

Chainpen's interface is in English, German and Japanese. It follows the computer's language, or the one chosen in
**Settings → Language**, which rebuilds the open windows in it straight away (a toast or dialog already showing keeps
its wording until it next appears). The `chainpen` command and its MCP server stay in English.

| Language | Interface | Practice form | User guide | Status |
|---|---|---|---|---|
| English (`en`) | `Strings.resx` | `practice-form.pdf` | `USER-GUIDE.md` | Source |
| German (`de`) | `Strings.de.resx` | `practice-form.de.pdf` | not yet | Draft: needs a native speaker's review |
| Japanese (`ja`) | `Strings.ja.resx` | `practice-form.ja.pdf` | not yet | Draft: needs a native speaker's review |

The strings live in `src/Chainpen.App/Localization/` and `src/Chainpen.Pdf/Localization/`. The practice forms are made
by `build/make-practice-form.py`, and the practice guide quotes their wording (`Editor_Guide*` keys).

## Reviewing a translation

- Every key in `Strings.resx` needs a value in each translation. `TranslationTests` fails if one is missing, or if a
  translation changes a placeholder (`{0}`), a `Mod` shortcut token or a tool letter such as "(T)".
- `_One` and `_Other` keys are the singular and plural of one message. Japanese uses the same text for both.
- `Mod` becomes ⌘ on a Mac and Ctrl (German: Strg) elsewhere, so keep it as it is.
- The toolbar collapses to fit its labels, but shorter labels keep more of it visible. At 1024 × 720 German no
  longer shows every label: Undo and Redo go into the Edit menu and some tools become icons, but Text, Tick, Sign,
  Note and Export keep theirs (a test checks Export in all three languages). Check German at 1024 × 720 after changing
  a toolbar label.

German glossary: Arbeitskopie (working copy), Endfassung (final copy), exportieren, Wiederherstellungskopie, Häkchen,
Kreuz, Unterschrift, Initialen, Formularfeld, Lücke (gap); "Sie" throughout.

Japanese glossary: 作業用コピー (working copy), 最終版 (final copy), 書き出す (export), 復元用コピー (recovery copy),
チェック / バツ, 署名, イニシャル, 入力欄 (form field), 未記入箇所 (gap); です・ます in sentences.

## What isn't translated

- Gap hints recognise labels by their words. English, German and Japanese label words are known; other languages still
  get boxes and underscore lines.
- Typed signatures use Latin-script handwriting styles. Names in other scripts (Japanese, Chinese) are drawn in an
  installed font that has every character, not in a handwriting style.
- Crash reports stay in English, as they go into a GitHub issue.
- Labels Chainpen makes for an open document's form fields ("Deceased, part 2") are made when it opens, so they keep
  the language they were made in until the document is opened again.

## Waiting for review

New keys since the translations were drafted, to check with the rest:

- FS-954 (editable in other PDF apps): `Editor_SavedForOtherApps`, `Editor_OtherAppsCanChangeEdits`,
  `Editor_ToSendACopyNoOneCanChange`, `Editor_LockedInOtherApps`, `Editor_SignatureLockedInOtherAppsDetail`,
  `Comment_*` (kinds of comment and what can be done with them), `Export_CommentsDrawnIn_One`,
  `Export_CommentsDrawnIn_Other`, `Export_SeeWhatTheyAre`, `Export_HideTheList`,
  `Editor_PdfHasCommentsFromAnotherApp_One`, `Editor_PdfHasCommentsFromAnotherApp_Other`,
  `Editor_SelectOneToSeeWhatYouCanDo`, `Editor_WhatCanIChange`, `Editor_CommentDeleted`, `Editor_SeveralComments`,
  `Editor_FormFieldsAreLocked`, `Editor_FormFieldsAreLockedDetail`, `Comment_TextBoxDetail`,
  `Comment_CanChangeDetail`, `Editor_ItsOwnColour`, `Editor_YouCanChangeMostOfThem`, `RoundTrip_*` (reopening after
  changes in another app), `Item_Signature`, `Item_Picture`, `Editor_WorkingCopyChangedElsewhere`,
  `Editor_SavedByPreview`, `Editor_SavedByPreviewDetail`, `Editor_WhatCameBack`, `Editor_WorkingCopySavedByPreview`,
  `Editor_FoundAgainAfterPreview`, `Editor_WhiteoutFixedDetail`, `CameBack_*`.
- Notes: `Item_Note`, `Editor_NoteSelected`, `Editor_NoteDeleted`, `Editor_SeveralNotes`, `Export_NotesCount`,
  `Export_NotesCountFromOtherApps_One`, `Export_NotesCountFromOtherApps_Other`, `Export_AddTheirWordsOnALastPage`,
  `Export_AddTheirWordsDetail`, `Export_LeaveThemOut`, `Export_LeaveThemOutDetail`, `Export_IncludeResolvedNotes`, and in
  `Chainpen.Pdf` the final copy's notes page: `NotesPage_*`.
- Notes in the editor: `Notes_*` (the Note tool, an open note, the Notes panel, what's announced), `Shortcuts_NoteTool`,
  `Shortcuts_ShowOrHideNotes`, `Shortcuts_NextPreviousNote`, `Shortcuts_FinishANoteOrReply`, `Shortcuts_CloseANote`,
  `Notes_EnterToOpen`, `Notes_PreviewHeading`, `Notes_SendReply`, `Notes_ModEnterToSend`, `Notes_AddANote`, `Notes_Count_One`, `Notes_Count_Other`, `Notes_ResolveNote`, `Notes_ReopenNote`, `Settings_Notes`, `Settings_NameOnYourNotes`, `Settings_NameOnYourNotesDetail`, and the changed
  `Settings_ChooseToolsWithSingleLettersV` and `Shortcuts_DateSignShapesDraw` (N added).
- Notes review fixes (05/12/2026): new `Comment_ReplyOrResolve`, `Editor_PdfHasNotesFromAnotherApp_One`,
  `Editor_PdfHasNotesFromAnotherApp_Other`, `Editor_PdfHasCommentsAndNotes_OneOne`, `_OneOther`, `_OtherOne`,
  `_OtherOther`, `Export_NotesAllFromAnotherApp`, `Export_NotesAllFromOtherApps`, `Notes_UnknownAuthor`,
  `Notes_OpenNote`, `Notes_OpenTip`, `Editor_ToolHintChooseAToolShort`, and in `Chainpen.Pdf` `NotesPage_UnknownAuthor`;
  changed `Comment_StickyNote` (now "Note"), `Comment_StickyNoteDetail`, `Export_NotesCountFromOtherApps_One` and
  `_Other`; removed `Notes_NoName`.
- Reading text on scans (FS-953): `Find_ReadTextOnScannedPages`, `Find_ReadingPercent`, `Find_ReadingScannedPages`, `Find_Percent`, `Find_MatchOfCountSoFar`, and changed
  `Find_NoTextReadOnPage`, `Find_NoTextReadOnPages` and `Settings_ReadTextOnScannedPagesDetail` (12/12/2026), `Find_StopReading`,
  `Find_NoTextReadOnPage`, `Find_NoTextReadOnPages`, `Settings_ScannedPages`, `Settings_ReadTextOnScannedPages`,
  `Settings_ReadTextOnScannedPagesDetail`.

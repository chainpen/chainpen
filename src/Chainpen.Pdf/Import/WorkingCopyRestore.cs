using Chainpen.Core.Model;

namespace Chainpen.Pdf.Import;

/// <summary>What was found when a Chainpen working copy was opened (FR-9.2–9.6).</summary>
public enum RestoreKind
{
    /// <summary>The file is as Chainpen saved it: the clean pages and every item were restored (FR-9.2).</summary>
    Restored,

    /// <summary>
    /// Another app changed the file after Chainpen saved it. It was opened as it is now; the Chainpen edits can be
    /// restored as a deliberate choice that discards the other app's changes (FR-9.6).
    /// </summary>
    ChangedElsewhere,

    /// <summary>
    /// FS-954 (A11): Preview (macOS PDFKit) saved the working copy, dropping Chainpen's record and annotation names.
    /// The record was found again in the hidden annotation that carries a copy, and the items in their annotations'
    /// private keys; the earlier save can't come back.
    /// </summary>
    SavedByPreview,
}

/// <summary>
/// A working copy's editable record. For <see cref="RestoreKind.Restored"/> the document already shows it; for
/// <see cref="RestoreKind.ChangedElsewhere"/>, <see cref="CleanSource"/> and <see cref="Document"/> are what restoring
/// would bring back.
/// </summary>
/// <param name="CleanSource">The clean original stored at the start of the working copy.</param>
/// <param name="SavedAt">When the working copy was last written (the file's modified time), for the notice.</param>
public sealed record WorkingCopyRestore(RestoreKind Kind, DocumentState Document, byte[] CleanSource, DateTimeOffset? SavedAt)
{
    /// <summary>
    /// For <see cref="RestoreKind.ChangedElsewhere"/>: the file as it is now, with Chainpen's annotations as its items
    /// again (FS-954, A8, A9). The document opens as this.
    /// </summary>
    public RoundTrip? Now { get; init; }

    /// <summary>
    /// Whether the earlier save can be brought back: its clean original is still at the start of the file. Not when
    /// another app saved the whole file anew (A9).
    /// </summary>
    public bool CanGoBack => CleanSource.Length > 0;
}

using System.Runtime.InteropServices;

namespace Chainpen.Pdf.Ocr;

/// <summary>
/// One word, or piece of one, read from an image, with its box as a share of the image's width and height from its
/// top-left corner, so it doesn't depend on the resolution the page was read at. <paramref name="JoinsPrevious"/> is
/// set when it follows the piece before with no space between, as "120" and ".00" do in "$120.00".
/// </summary>
public sealed record RecognisedWord(int Line, string Text, double Left, double Top, double Width, double Height, float Confidence, bool JoinsPrevious = false);

/// <summary>Reads the words in a picture of a page (FS-953). Each platform has its own engine.</summary>
public interface ITextRecogniser
{
    /// <summary>The words in a BGRA image (premultiplied, as PDFium renders it), in reading order.</summary>
    IReadOnlyList<RecognisedWord> Read(ReadOnlySpan<byte> bgra, int width, int height, int stride);
}

/// <summary>The text recogniser this computer has, if any.</summary>
public static class TextRecognition
{
    private static readonly Lazy<ITextRecogniser?> s_forThisComputer = new(Find);

    /// <summary>
    /// Apple Vision on macOS, Windows.Media.Ocr on Windows, and Tesseract on Linux, bundled in its packages. Null when
    /// there's nothing to read text with: the Vision library or Tesseract is missing, or Windows has no OCR language
    /// for this person.
    /// </summary>
    public static ITextRecogniser? ForThisComputer => s_forThisComputer.Value;

    /// <summary>
    /// Whether the computer is saving power (macOS Low Power Mode, Windows battery saver), so pages shouldn't be read
    /// without being asked. Always false where there's no recogniser.
    /// </summary>
    public static bool IsSavingPower => s_forThisComputer.Value switch
    {
        null => false,
        VisionRecogniser => VisionRecogniser.IsLowPowerMode(),
        WindowsOcrRecogniser when OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240) => WindowsOcrRecogniser.IsBatterySaverOn(),
        _ => false,
    };

    private static ITextRecogniser? Find()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240))
        {
            return WindowsOcrRecogniser.TryCreate();
        }

        if (OperatingSystem.IsLinux())
        {
            return TesseractRecogniser.TryCreate();
        }

        if (!OperatingSystem.IsMacOS())
        {
            return null;
        }

        // Missing only in a build made without the Swift compiler; then the app simply doesn't offer to read text.
        return NativeLibrary.TryLoad(VisionRecogniser.Library, typeof(TextRecognition).Assembly, DllImportSearchPath.AssemblyDirectory, out _)
            ? new VisionRecogniser()
            : null;
    }
}

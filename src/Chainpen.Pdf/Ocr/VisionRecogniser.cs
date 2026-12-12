using System.Globalization;
using System.Runtime.InteropServices;

namespace Chainpen.Pdf.Ocr;

/// <summary>
/// Apple Vision's accurate text recogniser, through libchainpen-vision (Ocr/Vision/ChainpenVision.swift). The spike
/// found it the best of the engines tried on scans and phone photos, and it reads on the computer, with no download.
/// </summary>
internal sealed partial class VisionRecogniser : ITextRecogniser
{
    public const string Library = "chainpen-vision";

    public unsafe IReadOnlyList<RecognisedWord> Read(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (bgra.Length < stride * height)
        {
            throw new ArgumentException("Buffer is smaller than stride × height.", nameof(bgra));
        }

        nint text;
        int status;
        fixed (byte* pixels = bgra)
        {
            status = Recognise(pixels, width, height, stride, out text);
        }

        if (status != 0)
        {
            throw new InvalidOperationException($"Apple Vision couldn't read the page ({status}).");
        }

        try
        {
            return Parse(Marshal.PtrToStringUTF8(text) ?? string.Empty);
        }
        finally
        {
            Free(text);
        }
    }

    /// <summary>Reads the library's lines: line, left, top, width, height, confidence, joined and the piece, split by tabs.</summary>
    internal static List<RecognisedWord> Parse(string text)
    {
        var words = new List<RecognisedWord>();
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split('\t', 8);
            if (parts.Length < 8 || parts[7].Length == 0)
            {
                continue;
            }

            words.Add(new RecognisedWord(
                int.Parse(parts[0], CultureInfo.InvariantCulture),
                parts[7],
                double.Parse(parts[1], CultureInfo.InvariantCulture),
                double.Parse(parts[2], CultureInfo.InvariantCulture),
                double.Parse(parts[3], CultureInfo.InvariantCulture),
                double.Parse(parts[4], CultureInfo.InvariantCulture),
                float.Parse(parts[5], CultureInfo.InvariantCulture),
                parts[6] == "1"));
        }

        return words;
    }

    [LibraryImport(Library, EntryPoint = "chainpen_vision_recognise")]
    private static unsafe partial int Recognise(byte* pixels, int width, int height, int stride, out nint text);

    /// <summary>Whether the Mac is in Low Power Mode.</summary>
    public static bool IsLowPowerMode() => LowPower() != 0;

    [LibraryImport(Library, EntryPoint = "chainpen_vision_low_power")]
    private static partial int LowPower();

    [LibraryImport(Library, EntryPoint = "chainpen_vision_free")]
    private static partial void Free(nint text);
}

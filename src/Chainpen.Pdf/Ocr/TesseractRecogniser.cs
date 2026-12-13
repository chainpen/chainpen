using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Chainpen.Pdf.Ocr;

/// <summary>
/// Tesseract on Linux (FS-953), which has no text recognition of its own: libtesseract through its C API, bundled in
/// the Linux packages with the fast English model (build/build-tesseract.sh). As the OCR spike found, it needs Sauvola
/// thresholding (thresholding_method=2) or it reads paper grain as letters, and its words below 60 confidence are
/// mostly junk, so they're dropped.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed partial class TesseractRecogniser : ITextRecogniser, IDisposable
{
    private const string Library = "tesseract";
    private const int WordLevel = 3; // RIL_WORD
    private const int LineLevel = 2; // RIL_TEXTLINE

    /// <summary>Words Tesseract is less sure of than this (0–100) are left out.</summary>
    public const float MinConfidence = 60;

    // The bundled library's file name. Its soname is the same, so libleptonica beside it is found through its RPATH.
    private const string BundledFile = "libtesseract.so.5";

    private static nint s_library;

    private readonly Lock _lock = new();
    private readonly nint _api;

    private TesseractRecogniser(nint api) => _api = api;

    /// <summary>
    /// A recogniser using the library and model beside the app, or the system's when running from source; null when
    /// either is missing.
    /// </summary>
    public static TesseractRecogniser? TryCreate()
    {
        string folder = AppContext.BaseDirectory;
        if (!TryLoad(folder))
        {
            return null;
        }

        string? tessdata = new[] { Path.Combine(folder, "tessdata"), "/usr/share/tesseract-ocr/5/tessdata", "/usr/share/tessdata" }
            .FirstOrDefault(path => File.Exists(Path.Combine(path, "eng.traineddata")));
        if (tessdata is null)
        {
            return null;
        }

        try
        {
            nint api = TessBaseAPICreate();
            if (TessBaseAPIInit3(api, tessdata, "eng") != 0 || !TessBaseAPISetVariable(api, "thresholding_method", "2"))
            {
                TessBaseAPIDelete(api);
                return null;
            }

            return new TesseractRecogniser(api);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    public unsafe IReadOnlyList<RecognisedWord> Read(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (bgra.Length < stride * height)
        {
            throw new ArgumentException("Buffer is smaller than stride × height.", nameof(bgra));
        }

        // Greyscale, as the spike measured it: Tesseract makes it black and white itself, with Sauvola.
        byte[] gray = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = bgra.Slice(y * stride, width * 4);
            for (int x = 0; x < width; x++)
            {
                gray[(y * width) + x] = (byte)(((row[(x * 4) + 2] * 77) + (row[(x * 4) + 1] * 150) + (row[x * 4] * 29)) >> 8);
            }
        }

        lock (_lock)
        {
            fixed (byte* pixels = gray)
            {
                TessBaseAPISetImage(_api, pixels, width, height, 1, width);
            }

            TessBaseAPISetSourceResolution(_api, (int)PageReader.ReadingDpi);
            if (TessBaseAPIRecognize(_api, 0) != 0)
            {
                throw new InvalidOperationException("Tesseract couldn't read the page.");
            }

            var words = new List<RecognisedWord>();
            nint iterator = TessBaseAPIGetIterator(_api);
            if (iterator == 0)
            {
                return words;
            }

            try
            {
                nint page = TessResultIteratorGetPageIterator(iterator);
                int line = -1;
                do
                {
                    if (TessPageIteratorIsAtBeginningOf(page, LineLevel))
                    {
                        line++;
                    }

                    float confidence = TessResultIteratorConfidence(iterator, WordLevel);
                    if (confidence < MinConfidence || !TessPageIteratorBoundingBox(page, WordLevel, out int left, out int top, out int right, out int bottom))
                    {
                        continue;
                    }

                    string text = TakeText(TessResultIteratorGetUTF8Text(iterator, WordLevel)).Trim();
                    if (text.Length > 0 && right > left && bottom > top)
                    {
                        words.Add(new RecognisedWord(Math.Max(line, 0), text, (double)left / width, (double)top / height, (double)(right - left) / width, (double)(bottom - top) / height, confidence / 100));
                    }
                }
                while (TessResultIteratorNext(iterator, WordLevel));
            }
            finally
            {
                TessResultIteratorDelete(iterator);
                TessBaseAPIClear(_api);
            }

            return words;
        }
    }

    public void Dispose()
    {
        TessBaseAPIEnd(_api);
        TessBaseAPIDelete(_api);
    }

    /// <summary>The bundled library first, then the system's, made the one "tesseract" resolves to.</summary>
    private static bool TryLoad(string folder)
    {
        if (s_library != 0)
        {
            return true;
        }

        string bundled = Path.Combine(folder, BundledFile);
        if (!(File.Exists(bundled) && NativeLibrary.TryLoad(bundled, out s_library)) && !NativeLibrary.TryLoad(BundledFile, out s_library))
        {
            return false;
        }

        // Chainpen.Pdf's only resolver: every other native library here goes by the runtime's own rules.
        NativeLibrary.SetDllImportResolver(typeof(TesseractRecogniser).Assembly, static (name, _, _) => name == Library ? s_library : 0);
        QuietenLeptonica(folder);
        return true;
    }

    /// <summary>
    /// Leptonica warns on standard error for every page that it has no PNG support (the bundled build leaves image
    /// formats out, as the app hands it pixels). Only its errors are worth seeing.
    /// </summary>
    private static unsafe void QuietenLeptonica(string folder)
    {
        const int ErrorsOnly = 5; // L_SEVERITY_ERROR
        string bundled = Path.Combine(folder, "libleptonica.so.6");
        if (((File.Exists(bundled) && NativeLibrary.TryLoad(bundled, out nint leptonica)) || NativeLibrary.TryLoad("libleptonica.so.6", out leptonica))
            && NativeLibrary.TryGetExport(leptonica, "setMsgSeverity", out nint setMsgSeverity))
        {
            _ = ((delegate* unmanaged<int, int>)setMsgSeverity)(ErrorsOnly);
        }
    }

    private static string TakeText(nint text)
    {
        if (text == 0)
        {
            return string.Empty;
        }

        string result = Marshal.PtrToStringUTF8(text) ?? string.Empty;
        TessDeleteText(text);
        return result;
    }

    [LibraryImport(Library)] private static partial nint TessBaseAPICreate();
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] private static partial int TessBaseAPIInit3(nint api, string dataPath, string language);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TessBaseAPISetVariable(nint api, string name, string value);
    [LibraryImport(Library)] private static unsafe partial void TessBaseAPISetImage(nint api, byte* data, int width, int height, int bytesPerPixel, int bytesPerLine);
    [LibraryImport(Library)] private static partial void TessBaseAPISetSourceResolution(nint api, int ppi);
    [LibraryImport(Library)] private static partial int TessBaseAPIRecognize(nint api, nint monitor);
    [LibraryImport(Library)] private static partial void TessBaseAPIClear(nint api);
    [LibraryImport(Library)] private static partial void TessDeleteText(nint text);
    [LibraryImport(Library)] private static partial nint TessBaseAPIGetIterator(nint api);
    [LibraryImport(Library)] private static partial nint TessResultIteratorGetPageIterator(nint iterator);
    [LibraryImport(Library)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TessResultIteratorNext(nint iterator, int level);
    [LibraryImport(Library)] private static partial void TessResultIteratorDelete(nint iterator);
    [LibraryImport(Library)] private static partial float TessResultIteratorConfidence(nint iterator, int level);
    [LibraryImport(Library)] private static partial nint TessResultIteratorGetUTF8Text(nint iterator, int level);
    [LibraryImport(Library)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TessPageIteratorIsAtBeginningOf(nint iterator, int level);
    [LibraryImport(Library)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TessPageIteratorBoundingBox(nint iterator, int level, out int left, out int top, out int right, out int bottom);
    [LibraryImport(Library)] private static partial void TessBaseAPIEnd(nint api);
    [LibraryImport(Library)] private static partial void TessBaseAPIDelete(nint api);
}

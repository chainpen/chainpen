using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Chainpen.Pdf.Pdfium;

namespace Chainpen.App.Platform;

/// <summary>
/// Windows: the system print dialog, with the pages drawn by PDFium. Asking the default PDF app to print (the shell's
/// "print" verb) can't be relied on: when Chainpen is that app, or the app has no Print command, Windows opens the
/// file instead, and Chainpen opened a new window of itself rather than printing.
/// </summary>
public static partial class Printing
{
    private const uint PD_PAGENUMS = 0x2;
    private const uint PD_NOSELECTION = 0x4;
    private const uint PD_RETURNDC = 0x100;
    private const uint PD_USEDEVMODECOPIESANDCOLLATE = 0x40000;
    private const uint PD_NOCURRENTPAGE = 0x800000;
    private const uint PD_RESULT_PRINT = 1;
    private const uint START_PAGE_GENERAL = 0xFFFFFFFF;
    private const int MaxPageRanges = 32;

    private const int HORZRES = 8;
    private const int VERTRES = 10;
    private const int LOGPIXELSX = 88;
    private const int LOGPIXELSY = 90;
    private const int HALFTONE = 4;
    private const uint DIB_RGB_COLORS = 0;
    private const uint SRCCOPY = 0x00CC0020;

    // Plenty for paper, and keeps each page's bitmap to tens of megabytes on a 600 or 1200 dpi printer.
    private const double MaxRenderDpi = 300;

    [SupportedOSPlatform("windows")]
    private static PrintOutcome PrintOnWindows(string path, nint hwnd)
    {
        byte[] pdf = File.ReadAllBytes(path);
        int pageCount;
        using (PdfiumDocument document = PdfiumDocument.Open(pdf))
        {
            pageCount = document.PageCount;
        }

        if (pageCount < 1)
        {
            return PrintOutcome.Failed;
        }

        nint ranges = Marshal.AllocHGlobal(MaxPageRanges * Unsafe.SizeOf<PageRange>());
        var dialog = new PrintDlgExW
        {
            lStructSize = (uint)Unsafe.SizeOf<PrintDlgExW>(),
            hwndOwner = hwnd,
            Flags = PD_RETURNDC | PD_NOSELECTION | PD_NOCURRENTPAGE | PD_USEDEVMODECOPIESANDCOLLATE,
            nMaxPageRanges = MaxPageRanges,
            lpPageRanges = ranges,
            nMinPage = 1,
            nMaxPage = (uint)pageCount,
            nCopies = 1,
            nStartPage = START_PAGE_GENERAL,
        };

        try
        {
            int result = PrintDlgEx(ref dialog);
            if (result != 0)
            {
                Trace.TraceWarning($"The print dialog couldn't open (0x{result:X8}).");
                return PrintOutcome.Failed;
            }

            if (dialog.dwResultAction != PD_RESULT_PRINT || dialog.hDC == 0)
            {
                // Cancelled: the dialog was shown and nothing more is needed.
                return PrintOutcome.DialogShown;
            }

            List<int> pages = PagesToPrint(dialog, ranges, pageCount);
            nint hdc = dialog.hDC;
            dialog.hDC = 0;
            string title = Path.GetFileNameWithoutExtension(path);

            // Drawing and spooling every page takes a while, so it happens off the interface thread. The printer's DC
            // is used only there from now on.
            _ = Task.Run(() => Spool(hdc, pdf, pages, title));
            return PrintOutcome.DialogShown;
        }
        finally
        {
            if (dialog.hDC != 0)
            {
                _ = DeleteDC(dialog.hDC);
            }

            if (dialog.hDevMode != 0)
            {
                _ = GlobalFree(dialog.hDevMode);
            }

            if (dialog.hDevNames != 0)
            {
                _ = GlobalFree(dialog.hDevNames);
            }

            Marshal.FreeHGlobal(ranges);
        }
    }

    private static List<int> PagesToPrint(in PrintDlgExW dialog, nint ranges, int pageCount)
    {
        var pages = new List<int>();
        if ((dialog.Flags & PD_PAGENUMS) == 0)
        {
            for (int i = 0; i < pageCount; i++)
            {
                pages.Add(i);
            }

            return pages;
        }

        for (int r = 0; r < dialog.nPageRanges && r < MaxPageRanges; r++)
        {
            PageRange range = Marshal.PtrToStructure<PageRange>(ranges + (r * Unsafe.SizeOf<PageRange>()));
            uint from = Math.Max(1, Math.Min(range.nFromPage, range.nToPage));
            uint to = Math.Min((uint)pageCount, Math.Max(range.nFromPage, range.nToPage));
            for (uint page = from; page <= to; page++)
            {
                pages.Add((int)page - 1);
            }
        }

        return pages;
    }

    [SupportedOSPlatform("windows")]
    private static void Spool(nint hdc, byte[] pdf, List<int> pages, string title)
    {
        nint name = Marshal.StringToHGlobalUni(title);
        bool started = false;
        try
        {
            var info = new DocInfoW { cbSize = Unsafe.SizeOf<DocInfoW>(), lpszDocName = name };
            if (StartDoc(hdc, ref info) <= 0)
            {
                Trace.TraceWarning("The printer wouldn't start the document.");
                return;
            }

            started = true;
            using PdfiumDocument document = PdfiumDocument.Open(pdf);
            foreach (int page in pages)
            {
                if (StartPage(hdc) <= 0 || !DrawPage(hdc, document, page) || EndPage(hdc) <= 0)
                {
                    Trace.TraceWarning($"Page {page + 1} couldn't be printed.");
                    _ = AbortDoc(hdc);
                    started = false;
                    return;
                }
            }

            _ = EndDoc(hdc);
            started = false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OutOfMemoryException or PdfOpenException)
        {
            Trace.TraceError($"Printing stopped: {ex}");
        }
        finally
        {
            if (started)
            {
                _ = AbortDoc(hdc);
            }

            _ = DeleteDC(hdc);
            Marshal.FreeHGlobal(name);
        }
    }

    /// <summary>
    /// Draws one page centred in the printable area, turned to match the paper and scaled down to fit, as the macOS
    /// print panel does.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static unsafe bool DrawPage(nint hdc, PdfiumDocument document, int pageIndex)
    {
        int areaWidth = GetDeviceCaps(hdc, HORZRES);
        int areaHeight = GetDeviceCaps(hdc, VERTRES);
        int dpiX = GetDeviceCaps(hdc, LOGPIXELSX);
        int dpiY = GetDeviceCaps(hdc, LOGPIXELSY);
        if (areaWidth < 1 || areaHeight < 1 || dpiX < 1 || dpiY < 1)
        {
            return false;
        }

        PdfPageInfo page = document.GetPageInfo(pageIndex);
        double width = page.Width / 72.0;
        double height = page.Height / 72.0;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        double areaInchesWide = (double)areaWidth / dpiX;
        double areaInchesHigh = (double)areaHeight / dpiY;
        int turns = 0;
        if ((width > height) != (areaInchesWide > areaInchesHigh))
        {
            turns = 1;
            (width, height) = (height, width);
        }

        double scale = Math.Min(1, Math.Min(areaInchesWide / width, areaInchesHigh / height));
        width *= scale;
        height *= scale;

        int destWidth = Math.Max(1, (int)Math.Round(width * dpiX));
        int destHeight = Math.Max(1, (int)Math.Round(height * dpiY));
        double renderDpi = Math.Min(MaxRenderDpi, Math.Max(dpiX, dpiY));
        int pixelWidth = Math.Max(1, (int)Math.Round(width * renderDpi));
        int pixelHeight = Math.Max(1, (int)Math.Round(height * renderDpi));
        int stride = pixelWidth * 4;

        byte[] bgra = new byte[checked(stride * pixelHeight)];
        document.RenderPage(pageIndex, bgra, pixelWidth, pixelHeight, stride, turns);

        var header = new BitmapInfoHeader
        {
            biSize = (uint)Unsafe.SizeOf<BitmapInfoHeader>(),
            biWidth = pixelWidth,
            biHeight = -pixelHeight, // top-down, as PDFium draws it
            biPlanes = 1,
            biBitCount = 32,
        };

        _ = SetStretchBltMode(hdc, HALFTONE);
        _ = SetBrushOrgEx(hdc, 0, 0, 0);
        fixed (byte* bits = bgra)
        {
            int lines = StretchDIBits(
                hdc,
                (areaWidth - destWidth) / 2,
                (areaHeight - destHeight) / 2,
                destWidth,
                destHeight,
                0,
                0,
                pixelWidth,
                pixelHeight,
                (nint)bits,
                ref header,
                DIB_RGB_COLORS,
                SRCCOPY);
            return lines > 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PrintDlgExW
    {
        public uint lStructSize;
        public nint hwndOwner;
        public nint hDevMode;
        public nint hDevNames;
        public nint hDC;
        public uint Flags;
        public uint Flags2;
        public uint ExclusionFlags;
        public uint nPageRanges;
        public uint nMaxPageRanges;
        public nint lpPageRanges;
        public uint nMinPage;
        public uint nMaxPage;
        public uint nCopies;
        public nint hInstance;
        public nint lpPrintTemplateName;
        public nint lpCallback;
        public uint nPropertyPages;
        public nint lphPropertyPages;
        public uint nStartPage;
        public uint dwResultAction;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PageRange
    {
        public uint nFromPage;
        public uint nToPage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DocInfoW
    {
        public int cbSize;
        public nint lpszDocName;
        public nint lpszOutput;
        public nint lpszDatatype;
        public uint fwType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [LibraryImport("comdlg32.dll", EntryPoint = "PrintDlgExW")]
    private static partial int PrintDlgEx(ref PrintDlgExW dialog);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint memory);

    [LibraryImport("gdi32.dll", EntryPoint = "StartDocW")]
    private static partial int StartDoc(nint hdc, ref DocInfoW info);

    [LibraryImport("gdi32.dll")]
    private static partial int StartPage(nint hdc);

    [LibraryImport("gdi32.dll")]
    private static partial int EndPage(nint hdc);

    [LibraryImport("gdi32.dll")]
    private static partial int EndDoc(nint hdc);

    [LibraryImport("gdi32.dll")]
    private static partial int AbortDoc(nint hdc);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteDC(nint hdc);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDeviceCaps(nint hdc, int index);

    [LibraryImport("gdi32.dll")]
    private static partial int SetStretchBltMode(nint hdc, int mode);

    [LibraryImport("gdi32.dll")]
    private static partial int SetBrushOrgEx(nint hdc, int x, int y, nint previous);

    [LibraryImport("gdi32.dll")]
    private static partial int StretchDIBits(
        nint hdc,
        int xDest,
        int yDest,
        int destWidth,
        int destHeight,
        int xSrc,
        int ySrc,
        int srcWidth,
        int srcHeight,
        nint bits,
        ref BitmapInfoHeader info,
        uint usage,
        uint rop);
}

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Chainpen.Pdf.Pdfium;

/// <summary>Creating and reading markup annotations (fpdf_annot.h), for edits other apps can change (FS-954).</summary>
internal static partial class PdfiumNative
{
    // FPDF_ANNOTATION_SUBTYPE.
    public const int FPDF_ANNOT_TEXT = 1;
    public const int FPDF_ANNOT_LINK = 2;
    public const int FPDF_ANNOT_FREETEXT = 3;
    public const int FPDF_ANNOT_LINE = 4;
    public const int FPDF_ANNOT_SQUARE = 5;
    public const int FPDF_ANNOT_CIRCLE = 6;
    public const int FPDF_ANNOT_HIGHLIGHT = 9;
    public const int FPDF_ANNOT_STAMP = 13;
    public const int FPDF_ANNOT_INK = 15;
    public const int FPDF_ANNOT_POPUP = 16;

    // Annotation flags (/F).
    public const int FPDF_ANNOT_FLAG_PRINT = 1 << 2;
    public const int FPDF_ANNOT_FLAG_READONLY = 1 << 6;
    public const int FPDF_ANNOT_FLAG_LOCKED = 1 << 7;

    // FPDFANNOT_COLORTYPE.
    public const int FPDFANNOT_COLORTYPE_Color = 0;
    public const int FPDFANNOT_COLORTYPE_InteriorColor = 1;

    // FPDF_ANNOT_APPEARANCEMODE.
    public const int FPDF_ANNOT_APPEARANCEMODE_NORMAL = 0;

    /// <summary>FS_POINTF.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FsPointF
    {
        public float X;
        public float Y;
    }

    /// <summary>Adds one stroke to an ink annotation's /InkList; returns its index, or -1.</summary>
    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial int FPDFAnnot_AddInkStroke(nint annotation, FsPointF* points, nuint count);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint FPDFPage_CreateAnnot(nint page, int subtype);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int FPDFPage_GetAnnotIndex(nint page, nint annotation);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FPDFAnnot_SetRect(nint annotation, in FsRectF rect);

    /// <summary>The object becomes the annotation's when this succeeds; otherwise it's still the caller's.</summary>
    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FPDFAnnot_AppendObject(nint annotation, nint pageObject);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FPDFAnnot_SetFlags(nint annotation, int flags);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int FPDFAnnot_GetFlags(nint annotation);

    /// <summary>Fails once the annotation has an appearance stream, so it's set first.</summary>
    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FPDFAnnot_SetColor(nint annotation, int type, uint r, uint g, uint b, uint a);

    /// <summary>The value is UTF-16LE (FPDF_WIDESTRING).</summary>
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool FPDFAnnot_SetStringValue(nint annotation, string key, char* value);

    /// <summary>Returns the bytes needed, including the two-byte terminator; the value is UTF-16LE.</summary>
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial CULong FPDFAnnot_GetStringValue(nint annotation, string key, char* buffer, CULong bufferBytes);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FPDFAnnot_HasKey(nint annotation, string key);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int FPDFAnnot_GetObjectCount(nint annotation);

    /// <summary>FS_QUADPOINTSF.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FsQuadPointsF
    {
        public float X1;
        public float Y1;
        public float X2;
        public float Y2;
        public float X3;
        public float Y3;
        public float X4;
        public float Y4;
    }

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nuint FPDFAnnot_CountAttachmentPoints(nint annotation);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FPDFAnnot_GetAttachmentPoints(nint annotation, nuint index, out FsQuadPointsF quad);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FPDFAnnot_SetAttachmentPoints(nint annotation, nuint index, in FsQuadPointsF quad);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial CULong FPDFAnnot_GetInkListCount(nint annotation);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial CULong FPDFAnnot_GetInkListPath(nint annotation, CULong pathIndex, FsPointF* buffer, CULong length);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FPDFAnnot_RemoveInkList(nint annotation);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint FPDFAnnot_GetObject(nint annotation, int index);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FPDFAnnot_GetLine(nint annotation, out FsPointF start, out FsPointF end);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FPDFPageObj_GetStrokeColor(nint pageObject, out uint r, out uint g, out uint b, out uint a);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FPDFPageObj_GetFillColor(nint pageObject, out uint r, out uint g, out uint b, out uint a);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FPDFPageObj_GetStrokeWidth(nint pageObject, out float width);

    /// <summary>A template that draws <paramref name="sourcePage"/> of another document as a form XObject in this one.</summary>
    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint FPDF_NewXObjectFromPage(nint destination, nint source, int sourcePage);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint FPDF_NewFormObjectFromXObject(nint xobject);

    [LibraryImport(Lib)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void FPDF_CloseXObject(nint xobject);

    /// <summary>An entry of the document's Info dictionary, UTF-16LE; returns the bytes needed with the terminator.</summary>
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial CULong FPDF_GetMetaText(nint document, string tag, char* buffer, CULong bufferBytes);
}

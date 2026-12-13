using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Chainpen.Pdf.Ocr;

/// <summary>
/// Windows' own text recognition, Windows.Media.Ocr (FS-953), called through its WinRT interfaces directly: the app is
/// one net11.0 build with no Windows target framework, so there's no CsWinRT projection, and no native library to
/// build or ship. It reads the languages whose OCR is installed, normally the person's display language, on the
/// computer. Interface IDs and method order are from the Windows SDK (windows.media.ocr, windows.graphics.imaging,
/// windows.foundation); a slot is the method's place in the interface's vtable, after IInspectable's six.
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
internal sealed unsafe partial class WindowsOcrRecogniser : ITextRecogniser
{
    private const string OcrEngineClass = "Windows.Media.Ocr.OcrEngine";
    private const string SoftwareBitmapClass = "Windows.Graphics.Imaging.SoftwareBitmap";

    private static readonly Guid IOcrEngineStatics = new("5bffa85a-3384-3540-9940-699120d428a8");
    private static readonly Guid ISoftwareBitmapFactory = new("c99feb69-2d62-4d47-a6b3-4fdb6a07fdf8");
    private static readonly Guid IMemoryBuffer = new("fbc4dd2a-245b-11e4-af98-689423260cf8");
    private static readonly Guid IMemoryBufferByteAccess = new("5b0d3235-4dba-4d44-865e-8f1d0e4fd04d");
    private static readonly Guid IClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");
    private static readonly Guid IAsyncInfo = new("00000036-0000-0000-c000-000000000046");

    private const int Bgra8 = 87;
    private const int Premultiplied = 0;
    private const int WriteAccess = 2;
    private const int AsyncStarted = 0;
    private const int AsyncCompleted = 1;

    /// <summary>
    /// A recogniser, or null when Windows has no OCR language for this person (none of their languages has its OCR
    /// feature installed) or the API isn't there.
    /// </summary>
    public static WindowsOcrRecogniser? TryCreate()
    {
        try
        {
            using var apartment = new Apartment();
            nint engine = CreateEngine();
            if (engine == 0)
            {
                return null;
            }

            Release(engine);
            return new WindowsOcrRecogniser();
        }
        catch (Exception exception) when (exception is COMException or DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    public IReadOnlyList<RecognisedWord> Read(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (bgra.Length < stride * height)
        {
            throw new ArgumentException("Buffer is smaller than stride × height.", nameof(bgra));
        }

        using var apartment = new Apartment();
        nint engine = 0, bitmap = 0, operation = 0, result = 0;
        try
        {
            engine = CreateEngine();
            if (engine == 0)
            {
                throw new InvalidOperationException("Windows has no text recognition for this person's languages.");
            }

            bitmap = CreateBitmap(bgra, width, height, stride);

            // IOcrEngine.RecognizeAsync (slot 6) → IAsyncOperation<OcrResult>, waited for by polling IAsyncInfo.
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(engine, 6))(engine, bitmap, &operation));
            Wait(operation);

            // IAsyncOperation<T>.GetResults (slot 8) → OcrResult, whose default interface is IOcrResult.
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(operation, 8))(operation, &result));
            return Words(result, width, height);
        }
        finally
        {
            Release(result);
            Close(operation);
            Release(operation);
            Close(bitmap);
            Release(bitmap);
            Release(engine);
        }
    }

    /// <summary>Whether Windows is saving power (battery saver), when pages shouldn't be read without being asked.</summary>
    public static bool IsBatterySaverOn() => GetSystemPowerStatus(out SystemPowerStatus status) && status.SystemStatusFlag == 1;

    /// <summary>IOcrEngineStatics.TryCreateFromUserProfileLanguages (slot 10): null when no language can be read.</summary>
    private static nint CreateEngine()
    {
        nint statics = Factory(OcrEngineClass, IOcrEngineStatics);
        try
        {
            nint engine = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(statics, 10))(statics, &engine));
            return engine;
        }
        finally
        {
            Release(statics);
        }
    }

    /// <summary>A SoftwareBitmap holding the pixels, copied row by row into the bitmap's own buffer.</summary>
    private static nint CreateBitmap(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        nint factory = Factory(SoftwareBitmapClass, ISoftwareBitmapFactory);
        nint bitmap = 0, buffer = 0, memory = 0, reference = 0, access = 0;
        try
        {
            // ISoftwareBitmapFactory.CreateWithAlpha (slot 7).
            Check(((delegate* unmanaged[Stdcall]<nint, int, int, int, int, nint*, int>)Slot(factory, 7))(factory, Bgra8, width, height, Premultiplied, &bitmap));

            // ISoftwareBitmap.LockBuffer (slot 15), then IBitmapBuffer.GetPlaneDescription (slot 7) for its layout.
            Check(((delegate* unmanaged[Stdcall]<nint, int, nint*, int>)Slot(bitmap, 15))(bitmap, WriteAccess, &buffer));
            PlaneDescription plane;
            Check(((delegate* unmanaged[Stdcall]<nint, int, PlaneDescription*, int>)Slot(buffer, 7))(buffer, 0, &plane));

            // IMemoryBuffer.CreateReference (slot 6), then IMemoryBufferByteAccess.GetBuffer (IUnknown-based, slot 3).
            memory = QueryInterface(buffer, IMemoryBuffer);
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(memory, 6))(memory, &reference));
            access = QueryInterface(reference, IMemoryBufferByteAccess);
            byte* pixels;
            uint capacity;
            Check(((delegate* unmanaged[Stdcall]<nint, byte**, uint*, int>)Slot(access, 3))(access, &pixels, &capacity));

            int row = width * 4;
            if (plane.Stride < row || (long)plane.StartIndex + ((long)plane.Stride * (height - 1)) + row > capacity)
            {
                throw new InvalidOperationException("The bitmap's buffer is smaller than the page.");
            }

            var target = new Span<byte>(pixels + plane.StartIndex, (int)capacity - plane.StartIndex);
            for (int y = 0; y < height; y++)
            {
                bgra.Slice(y * stride, row).CopyTo(target.Slice(y * plane.Stride, row));
            }

            nint done = bitmap;
            bitmap = 0;
            return done;
        }
        finally
        {
            // The bitmap is unlocked when its buffer and the reference are closed.
            Release(access);
            Close(reference);
            Release(reference);
            Release(memory);
            Close(buffer);
            Release(buffer);
            Close(bitmap);
            Release(bitmap);
            Release(factory);
        }
    }

    private static void Wait(nint operation)
    {
        nint info = QueryInterface(operation, IAsyncInfo);
        try
        {
            // IAsyncInfo.Status (slot 7) and ErrorCode (slot 8). A page takes well under a second, so polling is fine.
            int status;
            while (true)
            {
                Check(((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(info, 7))(info, &status));
                if (status != AsyncStarted)
                {
                    break;
                }

                Thread.Sleep(5);
            }

            if (status != AsyncCompleted)
            {
                int error;
                Check(((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(info, 8))(info, &error));
                throw new InvalidOperationException($"Windows couldn't read the page (status {status}, 0x{error:X8}).");
            }
        }
        finally
        {
            Release(info);
        }
    }

    /// <summary>OcrResult.Lines (slot 6) → each OcrLine.Words (slot 6) → each OcrWord's BoundingRect and Text.</summary>
    private static List<RecognisedWord> Words(nint result, int width, int height)
    {
        var words = new List<RecognisedWord>();
        nint lines = 0;
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(result, 6))(result, &lines));
            uint lineCount = Size(lines);
            for (uint l = 0; l < lineCount; l++)
            {
                nint line = At(lines, l), lineWords = 0;
                try
                {
                    Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(line, 6))(line, &lineWords));
                    uint wordCount = Size(lineWords);
                    for (uint w = 0; w < wordCount; w++)
                    {
                        nint word = At(lineWords, w);
                        try
                        {
                            // IOcrWord.BoundingRect (slot 6), in pixels, and Text (slot 7).
                            Rect box;
                            Check(((delegate* unmanaged[Stdcall]<nint, Rect*, int>)Slot(word, 6))(word, &box));
                            nint text = 0;
                            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(word, 7))(word, &text));
                            string value = TakeString(text);
                            if (value.Length > 0)
                            {
                                words.Add(new RecognisedWord((int)l, value, box.X / width, box.Y / height, box.Width / width, box.Height / height, 1));
                            }
                        }
                        finally
                        {
                            Release(word);
                        }
                    }
                }
                finally
                {
                    Release(lineWords);
                    Release(line);
                }
            }
        }
        finally
        {
            Release(lines);
        }

        return words;
    }

    /// <summary>IVectorView&lt;T&gt;.Size (slot 7).</summary>
    private static uint Size(nint vector)
    {
        uint size;
        Check(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(vector, 7))(vector, &size));
        return size;
    }

    /// <summary>IVectorView&lt;T&gt;.GetAt (slot 6).</summary>
    private static nint At(nint vector, uint index)
    {
        nint item = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(vector, 6))(vector, index, &item));
        return item;
    }

    private static nint Factory(string runtimeClass, Guid iid)
    {
        nint name = 0;
        fixed (char* chars = runtimeClass)
        {
            Check(WindowsCreateString(chars, (uint)runtimeClass.Length, &name));
        }

        try
        {
            nint factory;
            Check(RoGetActivationFactory(name, &iid, &factory));
            return factory;
        }
        finally
        {
            _ = WindowsDeleteString(name);
        }
    }

    private static string TakeString(nint hstring)
    {
        if (hstring == 0)
        {
            return string.Empty;
        }

        try
        {
            uint length;
            char* chars = WindowsGetStringRawBuffer(hstring, &length);
            return new string(chars, 0, (int)length);
        }
        finally
        {
            _ = WindowsDeleteString(hstring);
        }
    }

    private static void* Slot(nint instance, int slot) => (*(void***)instance)[slot];

    private static nint QueryInterface(nint instance, Guid iid)
    {
        nint result;
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(instance, 0))(instance, &iid, &result));
        return result;
    }

    private static void Release(nint instance)
    {
        if (instance != 0)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);
        }
    }

    /// <summary>IClosable.Close (slot 6), for the objects that hold a lock or memory until closed.</summary>
    private static void Close(nint instance)
    {
        if (instance == 0)
        {
            return;
        }

        nint closable = 0;
        Guid iid = IClosable;
        if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(instance, 0))(instance, &iid, &closable) >= 0 && closable != 0)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, int>)Slot(closable, 6))(closable);
            Release(closable);
        }
    }

    private static void Check(int hresult)
    {
        if (hresult < 0)
        {
            Marshal.ThrowExceptionForHR(hresult);
        }
    }

    /// <summary>WinRT needs the thread in an apartment; pages are read on thread-pool threads, which may not be yet.</summary>
    private readonly struct Apartment : IDisposable
    {
        private readonly bool _entered;

        public Apartment() => _entered = RoInitialize(1 /* RO_INIT_MULTITHREADED */) >= 0;

        public void Dispose()
        {
            if (_entered)
            {
                RoUninitialize();
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PlaneDescription
    {
        public int StartIndex;
        public int Width;
        public int Height;
        public int Stride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [LibraryImport("combase.dll")]
    private static partial int RoInitialize(int initType);

    [LibraryImport("combase.dll")]
    private static partial void RoUninitialize();

    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(nint activatableClassId, Guid* iid, nint* factory);

    [LibraryImport("combase.dll")]
    private static partial int WindowsCreateString(char* sourceString, uint length, nint* hstring);

    [LibraryImport("combase.dll")]
    private static partial int WindowsDeleteString(nint hstring);

    [LibraryImport("combase.dll")]
    private static partial char* WindowsGetStringRawBuffer(nint hstring, uint* length);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SystemPowerStatus status);
}

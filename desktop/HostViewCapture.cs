using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Studio;

internal static class HostViewCapture
{
    static int busy;

    internal static async Task<byte[]?> Capture(ActiveDocumentSnapshot snapshot, CancellationToken cancellation)
    {
        // A driver or busy host can stall PrintWindow. Keep at most one native capture in flight.
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return null;
        var capture = Task.Run(() =>
        {
            try { return CaptureWindow(snapshot); }
            finally { Interlocked.Exchange(ref busy, 0); }
        });
        return await capture.WaitAsync(TimeSpan.FromSeconds(4), cancellation);
    }

    static byte[]? CaptureWindow(ActiveDocumentSnapshot snapshot)
    {
        string processName = Workspace.HostName(snapshot.Target) switch
        {
            "3ds Max" => "3dsmax",
            "AutoCAD" => "acad",
            "Rhino" or "Grasshopper" => "Rhino",
            var host => host
        };
        var processes = Process.GetProcessesByName(processName);
        try
        {
            var matching = snapshot.ProcessId is int pid
                ? processes.Where(process => process.Id == pid).ToArray()
                : processes.Where(process => snapshot.Document is { Length: > 0 } document
                    && process.MainWindowTitle.Contains(document, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matching.Length != 1) return null;
            var window = matching[0].MainWindowHandle;
            if (window == IntPtr.Zero || IsIconic(window) || !IsWindowVisible(window) ||
                !GetClientRect(window, out var rect) || rect.Right < 96 || rect.Bottom < 96 ||
                rect.Right > 7680 || rect.Bottom > 4320) return null;
            return CaptureClient(window, matching[0].Id, rect.Right, rect.Bottom);
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    static byte[]? CaptureClient(IntPtr window, int processId, int width, int height)
    {
        var dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return null;
        var header = new BitmapInfo
        {
            Size = (uint)Marshal.SizeOf<BitmapInfo>(), Width = width, Height = -height, Planes = 1, BitCount = 32
        };
        var bitmap = CreateDIBSection(dc, ref header, 0, out var pixels, IntPtr.Zero, 0);
        IntPtr previous = IntPtr.Zero;
        try
        {
            if (bitmap == IntPtr.Zero || pixels == IntPtr.Zero) return null;
            previous = SelectObject(dc, bitmap);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) return null;
            GetWindowThreadProcessId(window, out int owner);
            // Ask the verified window to render its client area. Never copy pixels from the desktop.
            if (owner != processId || !PrintWindow(window, dc, 3)) return null;
            GetWindowThreadProcessId(window, out owner);
            if (owner != processId) return null;
            var frame = new byte[width * height * 4];
            Marshal.Copy(pixels, frame, 0, frame.Length);
            var colors = new HashSet<int>();
            for (int row = 0; row < height && colors.Count < 8; row += Math.Max(1, height / 48))
                for (int col = 0; col < width && colors.Count < 8; col += Math.Max(1, width / 48))
                {
                    var i = (row * width + col) * 4;
                    colors.Add(frame[i] | frame[i + 1] << 8 | frame[i + 2] << 16);
                }
            if (colors.Count < 8) return null;
            BitmapSource image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, frame, width * 4);
            double scale = Math.Min(1, 1536d / Math.Max(width, height));
            if (scale < 1) image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var output = new MemoryStream();
            encoder.Save(output);
            return output.Length <= 6_000_000 ? output.ToArray() : null;
        }
        finally
        {
            if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(dc, previous);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPixelsPerMeter, YPixelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr pixels, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
}

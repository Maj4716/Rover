using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RoverPet
{
    internal sealed class LayeredCanvas : IDisposable
    {
        private IntPtr memoryDc;
        private IntPtr dib;
        private IntPtr original;
        private IntPtr pixels;
        private Bitmap bitmap;
        public readonly Graphics Graphics;
        public readonly Size Size;

        public LayeredCanvas(Size size)
        {
            Size = size;
            try
            {
                memoryDc = Native.CreateCompatibleDC(IntPtr.Zero);
                if (memoryDc == IntPtr.Zero)
                    throw new Win32Exception();
                var info = new Native.BitmapInfo { HeaderSize = 40, Width = size.Width, Height = -size.Height, Planes = 1, Bits = 32 };
                dib = Native.CreateDIBSection(memoryDc, ref info, 0, out pixels, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero)
                    throw new Win32Exception();
                original = Native.SelectObject(memoryDc, dib);
                if (original == IntPtr.Zero || original == new IntPtr(-1))
                    throw new Win32Exception();
                bitmap = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, pixels);
                Graphics = Graphics.FromImage(bitmap);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public bool TryPresent(IntPtr window, Point position, byte opacity)
        {
            Graphics.Flush();
            var origin = Point.Empty;
            var size = Size;
            var blend = new Native.AlphaBlend { GlobalAlpha = opacity, AlphaFormat = 1 };
            return Native.UpdateLayeredWindow(window, IntPtr.Zero, ref position, ref size, memoryDc, ref origin, 0, ref blend, 2);
        }

        public unsafe void MoveNonInputPixels(LayeredCanvas decoration, bool acceptsInput)
        {
            if (Size != decoration.Size)
                throw new ArgumentException("Layered surfaces must have matching dimensions.", "decoration");
            Graphics.Flush();
            int count = Size.Width * Size.Height;
            uint* body = (uint*)pixels;
            uint* artwork = (uint*)decoration.pixels;
            for (int i = 0; i < count; i++)
            {
                uint pixel = body[i];
                bool hit = acceptsInput && (pixel >> 24) >= 104;
                artwork[i] = hit ? 0 : pixel;
                if (!hit) body[i] = 0;
            }
        }

        public void Dispose()
        {
            if (Graphics != null)
                Graphics.Dispose();
            if (bitmap != null)
                bitmap.Dispose();
            if (original != IntPtr.Zero && original != new IntPtr(-1))
                Native.SelectObject(memoryDc, original);
            if (dib != IntPtr.Zero)
                Native.DeleteObject(dib);
            if (memoryDc != IntPtr.Zero)
                Native.DeleteDC(memoryDc);
        }
    }

    internal sealed class DecorationWindow : NativeWindow, IDisposable
    {
        public DecorationWindow(IntPtr owner)
        {
            const int popup = unchecked((int)0x80000000), transparent = 0x20;
            CreateHandle(new CreateParams { Parent = owner, Style = popup, ExStyle = Native.PetWindowStyle | transparent });
        }

        private bool shown;

        public void SetVisible(bool visible)
        {
            if (visible == shown)
                return;
            Native.ShowWindow(Handle, visible ? 4 : 0);
            shown = visible;
        }

        public void Move(Point location)
        {
            Native.SetWindowPos(Handle, IntPtr.Zero, location.X, location.Y, 0, 0, Native.MoveOnly);
        }

        public bool MoveWithOwner(IntPtr owner, Point location)
        {
            return Native.MoveTogether(owner, Handle, location);
        }

        public void SetStayOnTop(bool enabled)
        {
            const uint noSize = 0x0001, noMove = 0x0002, noActivate = 0x0010, noOwnerZOrder = 0x0200;
            Native.SetWindowPos(Handle, new IntPtr(enabled ? -1 : -2), 0, 0, 0, 0,
                                noSize | noMove | noActivate | noOwnerZOrder);
        }

        public void Dispose() { DestroyHandle(); }
    }

    internal static class Native
    {
        public const int ShowPetMessage = 0x8000 + 43;
        internal const int PetWindowStyle = 0x00080000 | 0x00000080 | 0x08000000;
        public const int DisplayChange = 0x007e;
        public const int SettingChange = 0x001a;
        public const int DpiChanged = 0x02e0;
        internal const uint MoveOnly = 0x0001 | 0x0004 | 0x0010 | 0x0200;

        internal static bool MoveTogether(IntPtr owner, IntPtr decoration, Point point)
        {
            IntPtr batch = BeginDeferWindowPos(2);
            if (batch == IntPtr.Zero)
                return false;
            batch = DeferWindowPos(batch, owner, IntPtr.Zero, point.X, point.Y, 0, 0, MoveOnly);
            if (batch == IntPtr.Zero)
                return false;
            batch = DeferWindowPos(batch, decoration, IntPtr.Zero, point.X, point.Y, 0, 0, MoveOnly);
            return batch != IntPtr.Zero && EndDeferWindowPos(batch);
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct WindowRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        internal static int WindowDpi(IntPtr window, int fallback)
        {
            try
            {
                uint dpi = GetDpiForWindow(window);
                if (dpi != 0)
                    return (int)dpi;
            }
            catch (EntryPointNotFoundException) { }
            return fallback;
        }

        internal static int MonitorDpi(Point point)
        {
            try
            {
                uint x, y;
                IntPtr monitor = MonitorFromPoint(point, 2);
                if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0, out x, out y) == 0 && x != 0)
                    return (int)x;
            }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
            using (var graphics = Graphics.FromHwnd(IntPtr.Zero))
                return (int)Math.Round(graphics.DpiX);
        }

        internal static string MonitorId(string screenName)
        {
            var device = new DisplayDevice { Size = Marshal.SizeOf(typeof(DisplayDevice)) };
            const uint deviceInterfaceName = 1;
            if (EnumDisplayDevices(screenName, 0, ref device, deviceInterfaceName) && !String.IsNullOrEmpty(device.Id))
                return device.Id;
            return screenName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DisplayDevice
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint State;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct BitmapInfo
        {
            public uint HeaderSize;
            public int Width;
            public int Height;
            public ushort Planes;
            public ushort Bits;
            public uint Compression;
            public uint ImageSize;
            public int XResolution;
            public int YResolution;
            public uint ColorsUsed;
            public uint ColorsImportant;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        internal struct AlphaBlend
        {
            public byte Operation;
            public byte Flags;
            public byte GlobalAlpha;
            public byte AlphaFormat;
        }

        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern IntPtr CreateCompatibleDC(IntPtr source);

        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);

        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

        [DllImport("gdi32.dll")]
        internal static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll")]
        internal static extern bool DeleteDC(IntPtr dc);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool UpdateLayeredWindow(IntPtr window, IntPtr destDc, ref Point dest, ref Size size,
            IntPtr sourceDc, ref Point source, int colorKey, ref AlphaBlend blend, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr FindWindow(string windowClass, string title);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice result, uint flags);

        [DllImport("user32.dll")]
        internal static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        internal static extern short GetAsyncKeyState(int key);

        [DllImport("user32.dll")]
        internal static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        internal static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr BeginDeferWindowPos(int count);

        [DllImport("user32.dll")]
        private static extern IntPtr DeferWindowPos(IntPtr batch, IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern bool EndDeferWindowPos(IntPtr batch);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(Point point, uint flags);

        [DllImport("Shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr window);
    }
}

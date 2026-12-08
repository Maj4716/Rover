using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RoverPet
{
    internal static class RawKeyboard
    {
        public const int InputMessage = 0x00FF;
        public const int DeviceMessage = 0x00FE;
        private const uint InputData = 0x10000003;
        private const uint InputSink = 0x100;
        private const uint DeviceNotify = 0x2000;
        private const uint Remove = 0x01;
        private const ushort KeyUp = 0x01;
        private const ushort Extended = 0x06;

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceRegistration
        {
            public ushort Page, Usage;
            public uint Flags;
            public IntPtr Target;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Header
        {
            public uint Type, Size;
            public IntPtr Device, WParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Packet
        {
            public Header Header;
            public ushort Scan, Flags, Reserved, VirtualKey;
            public uint Message, Extra;
        }

        public static bool Register(IntPtr window)
        {
            var registration = new DeviceRegistration
            {
                Page = 1, Usage = 6, Target = window,
                Flags = window == IntPtr.Zero ? Remove : InputSink | DeviceNotify
            };
            return RegisterRawInputDevices(ref registration, 1, (uint)Marshal.SizeOf(typeof(DeviceRegistration)));
        }

        public static unsafe bool Read(IntPtr handle, out PhysicalKey physical, out Keys key, out bool down)
        {
            physical = default(PhysicalKey);
            key = Keys.None;
            down = false;
            const uint rawKeyboardType = 1;
            byte* buffer = stackalloc byte[128];
            uint size = 128;
            uint copied = GetRawInputData(handle, InputData, (IntPtr)buffer, ref size, (uint)sizeof(Header));
            if (copied == uint.MaxValue || copied < sizeof(Packet))
                return false;
            Packet packet = *(Packet*)buffer;
            if (packet.Header.Type != rawKeyboardType || packet.VirtualKey == 0 || packet.VirtualKey == 0xFF)
                return false;
            int scan = packet.Scan == 0 ? 0x10000 | packet.VirtualKey : packet.Scan | (packet.Flags & Extended) << 16;
            physical = new PhysicalKey(packet.Header.Device, scan);
            key = (Keys)packet.VirtualKey;
            down = (packet.Flags & KeyUp) == 0;
            return true;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(ref DeviceRegistration device, uint count, uint elementSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(IntPtr signal, uint command, IntPtr data, ref uint size, uint headerSize);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();
    }
}

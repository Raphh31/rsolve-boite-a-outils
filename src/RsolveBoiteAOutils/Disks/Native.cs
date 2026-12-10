using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Rsolve.Disks
{
    /// <summary>Appels Windows bas niveau pour parler directement aux disques.</summary>
    internal static class Native
    {
        public const uint GENERIC_READ = 0x80000000;
        public const uint GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 1;
        public const uint FILE_SHARE_WRITE = 2;
        public const uint OPEN_EXISTING = 3;

        public const uint SMART_RCV_DRIVE_DATA = 0x0007C088;
        public const uint IOCTL_ATA_PASS_THROUGH = 0x0004D02C;
        public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
            uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] inBuffer, int inSize,
            byte[] outBuffer, int outSize, out int returned, IntPtr overlapped);

        public static SafeFileHandle OpenDisk(int number, bool write = true)
        {
            var h = CreateFile(@"\\.\PhysicalDrive" + number,
                write ? GENERIC_READ | GENERIC_WRITE : GENERIC_READ,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid)
            {
                var err = Marshal.GetLastWin32Error();
                h.Dispose();
                throw new Win32Exception(err);
            }
            return h;
        }

        /// <summary>Envoie un ordre au disque. Retourne null si le pilote refuse.</summary>
        public static byte[] Ioctl(SafeFileHandle h, uint code, byte[] input, int outSize)
        {
            var output = new byte[outSize];
            return DeviceIoControl(h, code, input, input?.Length ?? 0, output, outSize, out _, IntPtr.Zero) ? output : null;
        }

        public static void PutUInt(byte[] b, int offset, uint v) => BitConverter.GetBytes(v).CopyTo(b, offset);
    }
}

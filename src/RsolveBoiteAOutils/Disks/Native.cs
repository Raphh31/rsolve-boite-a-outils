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

        public const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0;

        /// <summary>
        /// Taille d'un secteur logique du disque (512 ou 4096 octets), null si le pilote ne répond pas.
        /// Les tables de partitions comptent en secteurs : on ne clone pas entre deux tailles différentes.
        /// </summary>
        public static int? LogicalSectorSize(int number)
        {
            try
            {
                using (var h = OpenDisk(number, false))
                {
                    var g = Ioctl(h, IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 256);
                    if (g == null) return null;
                    var bps = BitConverter.ToInt32(g, 20);   // DISK_GEOMETRY.BytesPerSector
                    return bps >= 512 && bps <= 65536 && (bps & (bps - 1)) == 0 ? bps : (int?)null;
                }
            }
            catch { return null; }
        }

        public static void PutUInt(byte[] b, int offset, uint v) => BitConverter.GetBytes(v).CopyTo(b, offset);

        // ---------- Lecture / écriture directe (test de surface, clonage) ----------

        public const uint FILE_FLAG_NO_BUFFERING = 0x20000000;
        public const uint FILE_FLAG_WRITE_THROUGH = 0x80000000;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint type, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualFree(IntPtr address, UIntPtr size, uint type);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadFile(SafeFileHandle h, IntPtr buffer, int toRead, out int read, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteFile(SafeFileHandle h, IntPtr buffer, int toWrite, out int written, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetFilePointerEx(SafeFileHandle h, long distance, out long newPos, uint method);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr inBuffer, int inSize,
            IntPtr outBuffer, int outSize, out int returned, IntPtr overlapped);

        public const uint FSCTL_GET_VOLUME_BITMAP = 0x0009006F;
        public const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C;

        /// <summary>Carte des clusters occupés d'un volume NTFS ouvert (un bit par cluster). Null si le système de fichiers refuse.</summary>
        public static (byte[] bitmap, long clusters)? VolumeBitmap(SafeFileHandle volume)
        {
            const int Out = 8 * 1024 * 1024 + 16;
            var output = Marshal.AllocHGlobal(Out);
            var input = Marshal.AllocHGlobal(8);
            try
            {
                byte[] all = null;
                long clusters = 0, at = 0;
                while (true)
                {
                    Marshal.WriteInt64(input, at);
                    var ok = DeviceIoControl(volume, FSCTL_GET_VOLUME_BITMAP, input, 8, output, Out, out var got, IntPtr.Zero);
                    if (!ok && Marshal.GetLastWin32Error() != 234) return null;   // 234 : il y a une suite
                    long start = Marshal.ReadInt64(output, 0), rest = Marshal.ReadInt64(output, 8);
                    if (all == null) { clusters = start + rest; all = new byte[(clusters + 7) / 8]; }
                    var bytes = (int)Math.Min(got - 16, all.Length - start / 8);
                    Marshal.Copy(IntPtr.Add(output, 16), all, (int)(start / 8), bytes);
                    if (ok) return (all, clusters);
                    at = start + (long)bytes * 8;
                    if (bytes <= 0) return null;
                }
            }
            finally { Marshal.FreeHGlobal(output); Marshal.FreeHGlobal(input); }
        }

        /// <summary>Taille exacte du disque en octets, null si le pilote ne répond pas.</summary>
        public static long? DiskLength(int number)
        {
            try
            {
                using (var h = OpenDisk(number, false))
                {
                    var r = Ioctl(h, IOCTL_DISK_GET_LENGTH_INFO, null, 8);
                    return r == null ? (long?)null : BitConverter.ToInt64(r, 0);
                }
            }
            catch { return null; }
        }

        /// <summary>Ouvre un volume par son chemin (« \\?\Volume{…}\ » ou « C:\ »). Null si impossible.</summary>
        public static SafeFileHandle TryOpenVolume(string path)
        {
            path = path.TrimEnd('\\');
            if (path.Length == 2 && path[1] == ':') path = @"\\.\" + path;
            var h = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (!h.IsInvalid) return h;
            h.Dispose();
            return null;
        }

        public const uint FSCTL_LOCK_VOLUME = 0x00090018;
        public const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;
        public const uint IOCTL_DISK_UPDATE_PROPERTIES = 0x00070140;

        public static bool SimpleIoctl(SafeFileHandle h, uint code)
            => DeviceIoControl(h, code, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);

        /// <summary>Ouvre un disque physique pour une lecture ou écriture directe, sans cache Windows.</summary>
        public static SafeFileHandle OpenRaw(int number, bool write)
        {
            var h = CreateFile(@"\\.\PhysicalDrive" + number,
                write ? GENERIC_READ | GENERIC_WRITE : GENERIC_READ,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING,
                FILE_FLAG_NO_BUFFERING | (write ? FILE_FLAG_WRITE_THROUGH : 0), IntPtr.Zero);
            if (h.IsInvalid)
            {
                var err = Marshal.GetLastWin32Error();
                h.Dispose();
                throw new Win32Exception(err);
            }
            return h;
        }

        public static SafeFileHandle OpenVolume(char letter)
        {
            var h = CreateFile(@"\\.\" + letter + ":", GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid)
            {
                var err = Marshal.GetLastWin32Error();
                h.Dispose();
                throw new Win32Exception(err);
            }
            return h;
        }

        /// <summary>Mémoire alignée sur une page (obligatoire pour la lecture sans cache).</summary>
        public static IntPtr AllocAligned(int size) => VirtualAlloc(IntPtr.Zero, (UIntPtr)size, 0x3000, 0x04);
        public static void FreeAligned(IntPtr p) { if (p != IntPtr.Zero) VirtualFree(p, UIntPtr.Zero, 0x8000); }
    }
}

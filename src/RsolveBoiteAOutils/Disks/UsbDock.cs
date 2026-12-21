using System;
using System.Linq;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Rsolve.Disks
{
    /// <summary>
    /// Disque SATA dans un boîtier ou un dock USB. Le dock cache le disque (« ASMT 2115 SCSI Disk Device ») et refuse les commandes
    /// SMART habituelles, mais presque tous acceptent la commande standard « ATA PASS-THROUGH » (norme SAT). Lecture seule.
    /// Pas pour les boîtiers NVMe : chaque puce a sa propre commande.
    /// </summary>
    public static class UsbDock
    {
        const uint IOCTL_SCSI_PASS_THROUGH = 0x0004D004;

        /// <summary>Vrai modèle, numéro de série, firmware et type (tours/min : 1 = SSD, 0 = inconnu) du disque derrière le dock.</summary>
        public class Identity { public string Model = "", Serial = "", Firmware = ""; public int Rotation; }

        /// <summary>
        /// Commande SCSI qui transporte une commande ATA de lecture de 512 octets. long16 : variante 16 octets,
        /// certains docks n'acceptent que l'une des deux.
        /// </summary>
        public static byte[] Cdb(byte command, byte feature, bool long16)
        {
            bool smart = command == 0xB0;
            byte mid = smart ? (byte)0x4F : (byte)0, high = smart ? (byte)0xC2 : (byte)0;
            // 0x08 : lecture (PIO Data-In) ; 0x0E : du disque vers le PC, en blocs, longueur dans le nombre de secteurs
            return long16
                ? new byte[] { 0x85, 0x08, 0x0E, 0, feature, 0, 1, 0, 0, 0, mid, 0, high, 0xA0, command, 0 }
                : new byte[] { 0xA1, 0x08, 0x0E, feature, 1, 0, mid, high, 0xA0, command, 0, 0 };
        }

        /// <summary>Bloc SMART valable : pas vide, et somme de contrôle juste (un dock peut répondre n'importe quoi).</summary>
        public static bool IsValidSmart(byte[] b) => b != null && b.Length == 512 && b.Any(x => x != 0) && b.Sum(x => x) % 256 == 0;

        public static Identity ParseIdentify(byte[] b)
        {
            if (b == null || b.Length != 512) return null;
            // Textes ATA : deux caractères par mot, inversés
            string Text(int word, int words)
            {
                var sb = new StringBuilder();
                for (int i = 0; i < words; i++)
                    foreach (var c in new[] { b[(word + i) * 2 + 1], b[(word + i) * 2] })
                    {
                        if (c == 0) continue;
                        if (c < 32 || c > 126) return "";
                        sb.Append((char)c);
                    }
                return sb.ToString().Trim();
            }
            var id = new Identity { Model = Text(27, 20), Serial = Text(10, 10), Firmware = Text(23, 4), Rotation = BitConverter.ToUInt16(b, 217 * 2) };
            return id.Model.Length < 3 ? null : id;
        }

        public static byte[] ReadSmart(SafeFileHandle h, byte feature)
        {
            var data = Send(h, 0xB0, feature);
            return IsValidSmart(data) ? data : null;
        }

        public static Identity Identify(SafeFileHandle h) => ParseIdentify(Send(h, 0xEC, 0));

        /// <summary>Clé USB ou lecteur de carte (support amovible) : pas de SMART, et certaines supportent mal les commandes inconnues.</summary>
        public static bool IsRemovableMedia(SafeFileHandle h)
        {
            var query = new byte[12];   // StorageDeviceProperty, PropertyStandardQuery
            var d = Native.Ioctl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, query, 1024);
            return d == null || d[10] != 0;   // STORAGE_DEVICE_DESCRIPTOR.RemovableMedia
        }

        static byte[] Send(SafeFileHandle h, byte command, byte feature) => Send(h, Cdb(command, feature, false)) ?? Send(h, Cdb(command, feature, true));

        static byte[] Send(SafeFileHandle h, byte[] cdb)
        {
            // SCSI_PASS_THROUGH : 56 octets en 64 bits, 44 en 32 bits ; puis 32 octets pour le détail d'erreur, puis les données
            bool x64 = IntPtr.Size == 8;
            int header = x64 ? 56 : 44, sense = header, data = header + 32 + (x64 ? 8 : 4);
            var buf = new byte[data + 512];
            BitConverter.GetBytes((ushort)header).CopyTo(buf, 0);
            buf[6] = (byte)cdb.Length;
            buf[7] = 32;
            buf[8] = 1;                          // SCSI_IOCTL_DATA_IN : on ne fait que lire
            Native.PutUInt(buf, 12, 512);
            Native.PutUInt(buf, 16, 5);          // secondes
            if (x64) BitConverter.GetBytes((ulong)data).CopyTo(buf, 24); else Native.PutUInt(buf, 20, (uint)data);
            Native.PutUInt(buf, x64 ? 32 : 24, (uint)sense);
            cdb.CopyTo(buf, x64 ? 36 : 28);
            var output = Native.Ioctl(h, IOCTL_SCSI_PASS_THROUGH, buf, buf.Length);
            if (output == null || output[2] != 0) return null;   // ScsiStatus : 0 = accepté
            var result = new byte[512];
            Array.Copy(output, data, result, 0, 512);
            return result.Any(b => b != 0) ? result : null;
        }
    }
}

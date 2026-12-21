using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32.SafeHandles;

namespace Rsolve.Disks
{
    /// <summary>Un attribut SMART d'un disque SATA.</summary>
    public class SmartAttribute
    {
        public byte Id;
        public byte Current;
        public byte Worst;
        public byte Threshold;
        public long Raw;
        public byte[] RawBytes = new byte[6];

        public string IdHex => Id.ToString("X2");
        public string Name => SmartNames.Get(Id);
        public bool IsCritical => SmartNames.Critical.Contains(Id);

        /// <summary>Valeur normalisée passée sous le seuil du fabricant : panne annoncée.</summary>
        public bool BelowThreshold => Threshold > 0 && Threshold < 254 && Current <= Threshold;
    }

    /// <summary>Journal de santé d'un SSD NVMe (page 02h).</summary>
    public class NvmeHealth
    {
        public byte CriticalWarning;
        public int TemperatureC;
        public int AvailableSpare;
        public int SpareThreshold;
        public int PercentageUsed;
        public decimal DataUnitsRead;
        public decimal DataUnitsWritten;
        public decimal PowerCycles;
        public decimal PowerOnHours;
        public decimal UnsafeShutdowns;
        public decimal MediaErrors;
        public decimal ErrorLogEntries;
        public long WarningTempMinutes;
        public long CriticalTempMinutes;

        public long BytesRead => (long)Math.Min(DataUnitsRead * 512000m, long.MaxValue);
        public long BytesWritten => (long)Math.Min(DataUnitsWritten * 512000m, long.MaxValue);
    }

    public static class SmartReader
    {
        // ---------- SATA / ATA ----------

        /// <summary>Lit les attributs SMART (et leurs seuils) d'un disque SATA.</summary>
        public static List<SmartAttribute> ReadAta(int diskNumber, bool usb, out UsbDock.Identity behindDock, out string error)
        {
            error = null;
            behindDock = null;
            try
            {
                using (var h = Native.OpenDisk(diskNumber))
                {
                    if (usb)
                    {
                        if (UsbDock.IsRemovableMedia(h)) { error = "Une clé USB ou une carte mémoire ne donne pas d'informations de santé"; return null; }
                        behindDock = UsbDock.Identify(h);
                        var smart = UsbDock.ReadSmart(h, 0xD0);
                        if (smart != null) return Parse(smart, UsbDock.ReadSmart(h, 0xD1));
                    }
                    var values = SmartRcv(h, 0xD0) ?? AtaPassThrough(h, 0xD0);
                    if (values == null)
                    {
                        error = usb ? "Ce boîtier USB ne laisse pas passer les données de santé. Essaie un autre dock, ou branche le disque en SATA dans un PC"
                                    : "Le contrôleur ne transmet pas les données SMART (RAID ou pilote fabricant)";
                        return null;
                    }
                    var thresholds = SmartRcv(h, 0xD1) ?? AtaPassThrough(h, 0xD1);
                    return Parse(values, thresholds);
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        /// <summary>Méthode classique SMART_RCV_DRIVE_DATA.</summary>
        static byte[] SmartRcv(SafeFileHandle h, byte feature)
        {
            var input = new byte[32];
            Native.PutUInt(input, 0, 512);   // cBufferSize
            input[4] = feature;              // bFeaturesReg : D0 = valeurs, D1 = seuils
            input[5] = 1;                    // bSectorCountReg
            input[6] = 1;                    // bSectorNumberReg
            input[7] = 0x4F;                 // bCylLowReg (signature SMART)
            input[8] = 0xC2;                 // bCylHighReg
            input[9] = 0xA0;                 // bDriveHeadReg
            input[10] = 0xB0;                // bCommandReg = SMART
            var output = Native.Ioctl(h, Native.SMART_RCV_DRIVE_DATA, input, 16 + 512);
            if (output == null) return null;
            var data = new byte[512];
            Array.Copy(output, 16, data, 0, 512);
            return data.Any(b => b != 0) ? data : null;
        }

        /// <summary>Méthode de secours : commande ATA directe (contrôleurs récents).</summary>
        static byte[] AtaPassThrough(SafeFileHandle h, byte feature)
        {
            // ATA_PASS_THROUGH_EX : 40 octets en 32 bits, 48 en 64 bits (DataBufferOffset = ULONG_PTR)
            int header = IntPtr.Size == 8 ? 48 : 40;
            int tfOffset = IntPtr.Size == 8 ? 32 : 24;
            var buf = new byte[header + 512];
            BitConverter.GetBytes((ushort)header).CopyTo(buf, 0);       // Length
            BitConverter.GetBytes((ushort)0x03).CopyTo(buf, 2);         // AtaFlags = DRDY_REQUIRED | DATA_IN
            Native.PutUInt(buf, 8, 512);                                // DataTransferLength
            Native.PutUInt(buf, 12, 10);                                // TimeOutValue (s)
            if (IntPtr.Size == 8) BitConverter.GetBytes((ulong)header).CopyTo(buf, 24);
            else Native.PutUInt(buf, 20, (uint)header);                 // DataBufferOffset
            // CurrentTaskFile
            buf[tfOffset + 8 + 0] = feature;
            buf[tfOffset + 8 + 1] = 1;
            buf[tfOffset + 8 + 2] = 1;
            buf[tfOffset + 8 + 3] = 0x4F;
            buf[tfOffset + 8 + 4] = 0xC2;
            buf[tfOffset + 8 + 5] = 0xA0;
            buf[tfOffset + 8 + 6] = 0xB0;
            var output = Native.Ioctl(h, Native.IOCTL_ATA_PASS_THROUGH, buf, buf.Length);
            if (output == null) return null;
            var data = new byte[512];
            Array.Copy(output, header, data, 0, 512);
            return data.Any(b => b != 0) ? data : null;
        }

        static List<SmartAttribute> Parse(byte[] values, byte[] thresholds)
        {
            var list = new List<SmartAttribute>();
            for (int i = 0; i < 30; i++)
            {
                int o = 2 + i * 12;
                byte id = values[o];
                if (id == 0) continue;
                var a = new SmartAttribute { Id = id, Current = values[o + 3], Worst = values[o + 4] };
                Array.Copy(values, o + 5, a.RawBytes, 0, 6);
                long raw = 0;
                for (int b = 5; b >= 0; b--) raw = (raw << 8) | a.RawBytes[b];
                a.Raw = raw;
                if (thresholds != null)
                {
                    for (int j = 0; j < 30; j++)
                    {
                        int t = 2 + j * 12;
                        if (thresholds[t] == id) { a.Threshold = thresholds[t + 1]; break; }
                    }
                }
                list.Add(a);
            }
            return list;
        }

        // ---------- NVMe ----------

        public static NvmeHealth ReadNvme(int diskNumber, out string error)
        {
            error = null;
            try
            {
                using (var h = Native.OpenDisk(diskNumber))
                {
                    // STORAGE_PROPERTY_QUERY (8 o) + STORAGE_PROTOCOL_SPECIFIC_DATA (40 o) + journal (512 o)
                    var buf = new byte[8 + 40 + 512];
                    Native.PutUInt(buf, 0, 50);   // StorageDeviceProtocolSpecificProperty
                    Native.PutUInt(buf, 4, 0);    // PropertyStandardQuery
                    Native.PutUInt(buf, 8, 3);    // ProtocolTypeNvme
                    Native.PutUInt(buf, 12, 2);   // NVMeDataTypeLogPage
                    Native.PutUInt(buf, 16, 2);   // page 02h : SMART / Health Information
                    Native.PutUInt(buf, 20, 0);
                    Native.PutUInt(buf, 24, 40);  // ProtocolDataOffset
                    Native.PutUInt(buf, 28, 512); // ProtocolDataLength

                    var output = Native.Ioctl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, buf, buf.Length);
                    if (output == null)
                    {
                        error = "Le pilote NVMe ne transmet pas le journal de santé (Windows 10 minimum, ou pilote fabricant)";
                        return null;
                    }
                    // STORAGE_PROTOCOL_DATA_DESCRIPTOR : Version, Size, puis la structure de 40 o
                    int dataOffset = (int)BitConverter.ToUInt32(output, 8 + 16);
                    int start = 8 + (dataOffset > 0 ? dataOffset : 40);
                    if (start + 512 > output.Length) start = 48;
                    var d = new byte[512];
                    Array.Copy(output, start, d, 0, 512);
                    if (d.All(b => b == 0))
                    {
                        error = "Journal de santé NVMe vide";
                        return null;
                    }

                    return new NvmeHealth
                    {
                        CriticalWarning = d[0],
                        TemperatureC = BitConverter.ToUInt16(d, 1) - 273,
                        AvailableSpare = d[3],
                        SpareThreshold = d[4],
                        PercentageUsed = d[5],
                        DataUnitsRead = U128(d, 32),
                        DataUnitsWritten = U128(d, 48),
                        PowerCycles = U128(d, 112),
                        PowerOnHours = U128(d, 128),
                        UnsafeShutdowns = U128(d, 144),
                        MediaErrors = U128(d, 160),
                        ErrorLogEntries = U128(d, 176),
                        WarningTempMinutes = BitConverter.ToUInt32(d, 192),
                        CriticalTempMinutes = BitConverter.ToUInt32(d, 196),
                    };
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        /// <summary>Entier 128 bits little-endian (on garde les 12 premiers octets, largement suffisant).</summary>
        static decimal U128(byte[] b, int o)
        {
            decimal v = 0;
            for (int i = 11; i >= 0; i--) v = v * 256 + b[o + i];
            return v;
        }
    }

    /// <summary>Noms français des attributs SMART courants.</summary>
    public static class SmartNames
    {
        /// <summary>Attributs qui signalent une usure ou une casse réelle de la surface.</summary>
        public static readonly HashSet<byte> Critical = new HashSet<byte> { 0x05, 0x0A, 0xB8, 0xBB, 0xC4, 0xC5, 0xC6 };

        static readonly Dictionary<byte, string> Names = new Dictionary<byte, string>
        {
            { 0x01, "Taux d'erreurs de lecture" },
            { 0x02, "Performances de débit" },
            { 0x03, "Temps de démarrage du moteur" },
            { 0x04, "Démarrages / arrêts du moteur" },
            { 0x05, "Secteurs réalloués" },
            { 0x07, "Taux d'erreurs de positionnement" },
            { 0x08, "Performances de positionnement" },
            { 0x09, "Heures d'utilisation" },
            { 0x0A, "Tentatives de démarrage du moteur" },
            { 0x0B, "Tentatives de recalibrage" },
            { 0x0C, "Cycles d'alimentation" },
            { 0x0D, "Erreurs de lecture logicielles" },
            { 0x16, "Niveau d'hélium" },
            { 0xA0, "Secteurs non corrigibles (variante)" },
            { 0xA1, "Blocs de réserve valides" },
            { 0xA3, "Blocs défectueux initiaux" },
            { 0xA4, "Total des effacements" },
            { 0xA5, "Effacements maximum" },
            { 0xA7, "Effacements moyens" },
            { 0xA9, "Durée de vie restante" },
            { 0xAA, "Blocs de réserve disponibles" },
            { 0xAB, "Échecs de programmation" },
            { 0xAC, "Échecs d'effacement" },
            { 0xAD, "Nivellement d'usure (effacements moyens)" },
            { 0xAE, "Coupures de courant imprévues" },
            { 0xAF, "Échecs de programmation (puce)" },
            { 0xB0, "Échecs d'effacement (puce)" },
            { 0xB1, "Nivellement d'usure" },
            { 0xB2, "Blocs de réserve utilisés (puce)" },
            { 0xB3, "Blocs de réserve utilisés" },
            { 0xB4, "Blocs de réserve restants" },
            { 0xB5, "Échecs de programmation" },
            { 0xB6, "Échecs d'effacement" },
            { 0xB7, "Erreurs SATA (rétrogradation)" },
            { 0xB8, "Erreurs bout à bout" },
            { 0xBB, "Erreurs non corrigibles signalées" },
            { 0xBC, "Commandes expirées" },
            { 0xBD, "Écritures en hauteur anormale" },
            { 0xBE, "Température (flux d'air)" },
            { 0xBF, "Chocs détectés" },
            { 0xC0, "Arrêts d'urgence (coupures)" },
            { 0xC1, "Cycles de parking des têtes" },
            { 0xC2, "Température" },
            { 0xC3, "Corrections ECC matérielles" },
            { 0xC4, "Événements de réallocation" },
            { 0xC5, "Secteurs en attente de réallocation" },
            { 0xC6, "Secteurs non corrigibles" },
            { 0xC7, "Erreurs CRC (câble ou connecteur)" },
            { 0xC8, "Taux d'erreurs d'écriture" },
            { 0xCA, "Durée de vie utilisée / erreurs d'adresse" },
            { 0xCE, "Hauteur de vol des têtes" },
            { 0xD2, "Vérifications RAIN réussies" },
            { 0xDC, "Décalage des plateaux" },
            { 0xE1, "Écritures de l'hôte" },
            { 0xE2, "Temps de charge" },
            { 0xE7, "Durée de vie restante (SSD)" },
            { 0xE8, "Réserve disponible" },
            { 0xE9, "Indicateur d'usure" },
            { 0xEA, "Lectures totales (Go)" },
            { 0xEB, "Blocs récupérés / coupures" },
            { 0xF0, "Temps de vol des têtes" },
            { 0xF1, "Total des données écrites" },
            { 0xF2, "Total des données lues" },
            { 0xF9, "Écritures NAND (Go)" },
            { 0xFE, "Chutes détectées" },
        };

        public static string Get(byte id) => Names.TryGetValue(id, out var n) ? n : "Attribut fabricant";
    }
}

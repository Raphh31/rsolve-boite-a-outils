using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using Rsolve.Core;

namespace Rsolve.Disks
{
    /// <summary>Liste les disques physiques et lit tout ce qu'ils savent dire sur eux-mêmes.</summary>
    public static class DiskScanner
    {
        /// <summary>Dernière lecture complète (reprise dans la fiche du PC au moment du rapport).</summary>
        public static List<DiskInfo> Last { get; private set; }

        /// <summary>Compare avec les passages précédents sur ce PC : une valeur qui bouge compte plus qu'une valeur élevée.</summary>
        static void ApplyTrend(DiskInfo d)
        {
            if (!d.HasSmart && !d.LifeLeft.HasValue) return;
            var now = DiskRecord.Of(d);
            var change = DiskRecord.Compare(DiskRecord.Reference(ClientFiles.DiskRecords(ClientFiles.Current), now), now);
            if (change == null) return;
            d.Trend = change.Value.text;
            if (!change.Value.worse) return;
            d.Problems.Insert(0, "Le disque se dégrade. " + d.Trend);
            if (d.Level == HealthLevel.Good) d.Level = HealthLevel.Caution;
        }

        public static List<DiskInfo> Scan(Action<string> log)
        {
            var disks = ListDisks(log);
            foreach (var d in disks)
            {
                try { ReadSmart(d); }
                catch (Exception ex) { d.SmartError = ex.Message; }
                try { ReadReliability(d); } catch { }
                try { ReadVolumes(d); } catch { }
                HealthEvaluator.Evaluate(d);
                try { FirmwareAdvisor.Apply(d); } catch { }
                try { ApplyTrend(d); } catch { }
                log?.Invoke("Disque " + d.Number + " : " + d.Title + " · santé " + (d.Level == HealthLevel.Unknown ? "inconnue" : d.Health + " %"));
            }
            Last = disks.OrderBy(d => d.Number).ToList();
            return Last;
        }

        static List<DiskInfo> ListDisks(Action<string> log)
        {
            var list = new List<DiskInfo>();

            // Windows 8 et plus (et WinPE avec le composant StorageWMI) : infos précises
            try
            {
                foreach (var p in Wmi.Query("SELECT * FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage"))
                {
                    int n;
                    if (!int.TryParse(Wmi.Str(p, "DeviceId"), out n)) continue;
                    var bus = BusName(Wmi.Long(p, "BusType") ?? 0);
                    var media = Wmi.Long(p, "MediaType") ?? 0;   // 3 = HDD, 4 = SSD, 5 = SCM
                    var d = new DiskInfo
                    {
                        Number = n,
                        Model = Wmi.Str(p, "FriendlyName"),
                        Serial = Wmi.Str(p, "SerialNumber"),
                        Firmware = Wmi.Str(p, "FirmwareVersion"),
                        Bus = bus,
                        Size = Wmi.Long(p, "Size") ?? 0,
                        IsSsd = media == 4 || media == 5 || bus == "NVMe",
                        IsHdd = media == 3,
                        IsRemovable = bus == "USB" || bus == "SD" || bus == "MMC",
                        WindowsHealth = HealthName(Wmi.Long(p, "HealthStatus") ?? -1),
                    };
                    list.Add(d);
                }
            }
            catch (Exception ex) { log?.Invoke("Stockage Windows indisponible, mode compatible : " + ex.Message); }

            // Windows 7 ou WinPE minimal : Win32_DiskDrive
            if (list.Count == 0)
            {
                foreach (var p in Wmi.Query("SELECT Index, Model, SerialNumber, FirmwareRevision, InterfaceType, Size, MediaType FROM Win32_DiskDrive"))
                {
                    var iface = Wmi.Str(p, "InterfaceType");
                    var model = Wmi.Str(p, "Model");
                    var d = new DiskInfo
                    {
                        Number = (int)(Wmi.Long(p, "Index") ?? 0),
                        Model = model,
                        Serial = Wmi.Str(p, "SerialNumber"),
                        Firmware = Wmi.Str(p, "FirmwareRevision"),
                        Bus = iface == "IDE" ? "SATA" : iface,
                        Size = Wmi.Long(p, "Size") ?? 0,
                        IsRemovable = iface == "USB" || Wmi.Str(p, "MediaType").IndexOf("Removable", StringComparison.OrdinalIgnoreCase) >= 0,
                    };
                    if (model.IndexOf("NVMe", StringComparison.OrdinalIgnoreCase) >= 0) { d.Bus = "NVMe"; d.IsSsd = true; }
                    else if (model.IndexOf("SSD", StringComparison.OrdinalIgnoreCase) >= 0) d.IsSsd = true;
                    list.Add(d);
                }
            }

            foreach (var d in list) d.Kind = KindName(d);
            return list;
        }

        static void ReadSmart(DiskInfo d)
        {
            string err;
            if (d.IsNvme)
            {
                d.Nvme = SmartReader.ReadNvme(d.Number, out err);
                d.SmartError = err;
                if (d.Nvme != null)
                {
                    var n = d.Nvme;
                    d.TemperatureC = n.TemperatureC;
                    d.PowerOnHours = (long)n.PowerOnHours;
                    d.PowerCycles = (long)n.PowerCycles;
                    d.BytesWritten = n.BytesWritten;
                    d.BytesRead = n.BytesRead;
                    d.LifeLeft = Math.Max(0, 100 - n.PercentageUsed);
                    d.MediaErrors = (long)n.MediaErrors;
                    d.UnsafeShutdowns = (long)n.UnsafeShutdowns;
                }
                return;
            }

            d.Attributes = SmartReader.ReadAta(d.Number, d.Bus == "USB", out var real, out err);
            d.SmartError = err;
            if (real != null)
            {
                // Derrière un dock : le vrai disque, pas le nom du dock
                d.Model = real.Model;
                if (real.Serial.Length > 0) d.Serial = real.Serial;
                if (real.Firmware.Length > 0) d.Firmware = real.Firmware;
                d.IsSsd = real.Rotation == 1 || d.IsSsd && real.Rotation == 0;
                d.IsHdd = real.Rotation > 1 || d.IsHdd && real.Rotation == 0;
                d.Kind = KindName(d);
            }
            if (d.Attributes == null) return;

            var a = d.Attributes.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
            long? Raw(byte id, int bytes = 6)
            {
                if (!a.TryGetValue(id, out var x)) return null;
                long v = 0;
                for (int b = bytes - 1; b >= 0; b--) v = (v << 8) | x.RawBytes[b];
                return v;
            }

            // Pas de champ « SSD » sur Windows 7 : des attributs typiques le trahissent
            if (!d.IsSsd && !d.IsHdd)
            {
                if (a.ContainsKey(0x03) || a.ContainsKey(0x0A) || a.ContainsKey(0xC1)) d.IsHdd = true;
                else if (a.ContainsKey(0xE7) || a.ContainsKey(0xE9) || a.ContainsKey(0xB1) || a.ContainsKey(0xA9) || a.ContainsKey(0xAD)) d.IsSsd = true;
                d.Kind = KindName(d);
            }

            // Température : octet bas de C2 (ou BE)
            var temp = Raw(0xC2, 1) ?? Raw(0xBE, 1);
            if (temp.HasValue && temp > 0 && temp < 100) d.TemperatureC = (int)temp;

            d.PowerOnHours = Raw(0x09, 4);
            d.PowerCycles = Raw(0x0C, 4);
            d.Reallocated = Raw(0x05, 4);
            d.Pending = Raw(0xC5, 4);
            d.Uncorrectable = Raw(0xC6, 4) ?? Raw(0xBB, 4);
            d.CrcErrors = Raw(0xC7, 4);
            d.UnsafeShutdowns = Raw(0xC0, 4) ?? Raw(0xAE, 4);

            if (d.IsSsd)
            {
                // Durée de vie restante : valeur normalisée du premier attribut d'usure présent
                foreach (var id in new byte[] { 0xE7, 0xE9, 0xA9, 0xB1, 0xAD, 0xCA })
                {
                    if (!a.TryGetValue(id, out var x)) continue;
                    if (id == 0xCA && x.Raw <= 100) { d.LifeLeft = 100 - (int)x.Raw; break; }   // Crucial : % utilisé en brut
                    if (x.Current > 0 && x.Current <= 100) { d.LifeLeft = x.Current; break; }
                }

                // Données écrites : F1 en secteurs de 512 o, sauf certaines marques qui comptent en Go
                var f1 = Raw(0xF1);
                if (f1.HasValue && f1 > 0)
                {
                    var bytes = f1.Value * 512;
                    if (bytes < 1_000_000_000L * 50 && (d.PowerOnHours ?? 0) > 500) bytes = f1.Value * 1_073_741_824L;
                    d.BytesWritten = bytes;
                }
            }
        }

        /// <summary>Compteurs fournis par Windows : complète la température et l'usure quand SMART est muet.</summary>
        static void ReadReliability(DiskInfo d)
        {
            var disk = Wmi.Query("SELECT * FROM MSFT_PhysicalDisk WHERE DeviceId='" + d.Number + "'", @"root\Microsoft\Windows\Storage").FirstOrDefault() as ManagementObject;
            if (disk == null) return;
            foreach (ManagementObject c in disk.GetRelated("MSFT_StorageReliabilityCounter"))
            {
                var t = Wmi.Long(c, "Temperature");
                var tMax = Wmi.Long(c, "TemperatureMax");
                var wear = Wmi.Long(c, "Wear");
                var hours = Wmi.Long(c, "PowerOnHours");
                if (!d.TemperatureC.HasValue && t > 0 && t < 120) d.TemperatureC = (int)t;
                if (tMax > 0 && tMax < 150) d.TemperatureMaxC = (int)tMax;
                if (!d.LifeLeft.HasValue && d.IsSsd && wear.HasValue && wear >= 0 && wear <= 100) d.LifeLeft = 100 - (int)wear;
                if (!d.PowerOnHours.HasValue && hours > 0) d.PowerOnHours = hours;
            }
        }

        static void ReadVolumes(DiskInfo d)
        {
            var drive = @"\\\\.\\PHYSICALDRIVE" + d.Number;
            foreach (var part in Wmi.Query("ASSOCIATORS OF {Win32_DiskDrive.DeviceID='" + drive + "'} WHERE AssocClass = Win32_DiskDriveToDiskPartition"))
            {
                var partId = Wmi.Str(part, "DeviceID");
                foreach (var ld in Wmi.Query("ASSOCIATORS OF {Win32_DiskPartition.DeviceID='" + partId + "'} WHERE AssocClass = Win32_LogicalDiskToPartition"))
                {
                    d.Volumes.Add(new VolumeInfo
                    {
                        Letter = Wmi.Str(ld, "DeviceID"),
                        Label = Wmi.Str(ld, "VolumeName"),
                        FileSystem = Wmi.Str(ld, "FileSystem"),
                        Size = Wmi.Long(ld, "Size") ?? 0,
                        Free = Wmi.Long(ld, "FreeSpace") ?? 0,
                    });
                }
            }
        }

        static string BusName(long bus)
        {
            switch (bus)
            {
                case 1: return "SCSI";
                case 3: return "ATA";
                case 6: return "Fibre";
                case 7: return "USB";
                case 8: return "RAID";
                case 10: return "SAS";
                case 11: return "SATA";
                case 12: return "SD";
                case 13: return "MMC";
                case 15: return "Virtuel";
                case 17: return "NVMe";
                default: return "";
            }
        }

        static string HealthName(long h)
        {
            switch (h)
            {
                case 0: return "Sain";
                case 1: return "Avertissement";
                case 2: return "Défaillant";
                default: return "";
            }
        }

        static string KindName(DiskInfo d)
        {
            if (d.IsNvme) return "SSD NVMe";
            if (d.IsRemovable) return d.IsSsd ? "SSD externe" : d.IsHdd ? "Disque dur externe" : "Stockage externe";
            if (d.IsSsd) return "SSD SATA";
            if (d.IsHdd) return "Disque dur";
            return "Disque";
        }
    }
}

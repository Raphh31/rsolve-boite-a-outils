using System.Collections.Generic;
using Rsolve.Core;

namespace Rsolve.Disks
{
    public enum HealthLevel { Good, Caution, Bad, Unknown }

    public class VolumeInfo
    {
        public string Letter = "";
        public string Label = "";
        public string FileSystem = "";
        public long Size;
        public long Free;
        public double UsedRatio => Size > 0 ? 1.0 - (double)Free / Size : 0;
    }

    public class DiskInfo
    {
        public int Number;
        public string Model = "";
        public string Serial = "";
        public string Firmware = "";
        public string Bus = "";
        public string Kind = "";          // SSD NVMe, SSD SATA, Disque dur, Clé / carte…
        public long Size;
        public string WindowsHealth = "";  // avis de Windows (Storage Spaces)

        public bool IsNvme => Bus == "NVMe";
        public bool IsSsd;
        public bool IsHdd;
        public bool IsRemovable;

        public List<SmartAttribute> Attributes;
        public NvmeHealth Nvme;
        public string SmartError;
        public bool HasSmart => Attributes != null || Nvme != null;

        // Valeurs utiles, quelle que soit la source
        public int? TemperatureC;
        public int? TemperatureMaxC;
        public long? PowerOnHours;
        public long? PowerCycles;
        public long? BytesWritten;
        public long? BytesRead;
        public int? LifeLeft;             // SSD : % de durée de vie restante
        public long? Reallocated;
        public long? Pending;
        public long? Uncorrectable;
        public long? CrcErrors;
        public long? MediaErrors;
        public long? UnsafeShutdowns;

        public int Health;                // 0 à 100
        public HealthLevel Level = HealthLevel.Unknown;
        public List<string> Problems = new List<string>();
        /// <summary>Évolution depuis un passage précédent (« Depuis le 12/03/2026 : +8 secteurs réalloués »).</summary>
        public string Trend = "";
        public List<string> Advice = new List<string>();
        /// <summary>Alerte si le firmware est connu pour un défaut grave (vide sinon).</summary>
        public string FirmwareWarning = "";

        public List<VolumeInfo> Volumes = new List<VolumeInfo>();

        public string Title => string.IsNullOrEmpty(Model) ? "Disque " + Number : Model;
        public string SubTitle => Kind + " · " + Fmt.Size(Size) + (string.IsNullOrEmpty(Bus) ? "" : " · " + Bus);

        public string LevelText
        {
            get
            {
                switch (Level)
                {
                    case HealthLevel.Good: return "Bon";
                    case HealthLevel.Caution: return "Prudence";
                    case HealthLevel.Bad: return "Mauvais";
                    default: return "Inconnu";
                }
            }
        }
    }
}

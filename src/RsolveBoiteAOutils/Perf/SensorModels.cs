using System;
using System.Collections.Generic;
using System.Globalization;

namespace Rsolve.Perf
{
    /// <summary>Une valeur de capteur, déjà convertie en unités lisibles.</summary>
    public class SensorReading
    {
        public string Hardware;
        public string HardwareKind;
        public string Name;
        public string Kind;
        public string Unit;
        public string Id;
        public float? Value;
        public float? Min;
        public float? Max;

        public string Format(float? v)
        {
            if (!v.HasValue || float.IsNaN(v.Value)) return "";
            var x = v.Value;
            var f = Math.Abs(x) >= 100 || Unit == "tr/min" || Unit == "MHz" ? "0" : Math.Abs(x) >= 10 ? "0.#" : "0.##";
            return x.ToString(f, CultureInfo.GetCultureInfo("fr-FR")) + (string.IsNullOrEmpty(Unit) ? "" : " " + Unit);
        }
    }

    /// <summary>Les chiffres qui comptent, extraits de tous les capteurs.</summary>
    public class KeyMetrics
    {
        public DateTime Time;
        public string CpuName = "";
        public string GpuName = "";
        public float? CpuTemp, CpuLoad, CpuClock, CpuPower;
        public float? GpuTemp, GpuHotSpot, GpuLoad, GpuClock, GpuMemClock, GpuPower, GpuFanRpm, GpuFanPercent, VramUsedMb, VramTotalMb;
        public float? RamUsedGb, RamAvailableGb, RamLoad;
        public float? MaxDiskTemp;
        public string MaxDiskTempName = "";
    }

    public class MonitorSnapshot
    {
        public List<SensorReading> All = new List<SensorReading>();
        public KeyMetrics Key = new KeyMetrics();
    }
}

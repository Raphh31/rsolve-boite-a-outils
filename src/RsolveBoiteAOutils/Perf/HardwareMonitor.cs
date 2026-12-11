using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using LibreHardwareMonitor.Hardware;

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

    /// <summary>
    /// Lecture des capteurs en arrière-plan (un seul thread, une mesure par seconde).
    /// LibreHardwareMonitor n'est touché que dans <see cref="LhmBackend"/> : si la bibliothèque
    /// ne se charge pas, le reste de la boîte à outils continue de marcher.
    /// </summary>
    public static class HardwareMonitor
    {
        static Thread _thread;
        static volatile MonitorSnapshot _last;
        static volatile bool _stop;

        public static volatile string Status = "Capteurs pas encore démarrés";
        public static volatile bool Ready;
        public static volatile bool Failed;
        public static int IntervalMs = 1000;

        public static MonitorSnapshot Last => _last;

        /// <summary>Démarre la lecture (sans effet si elle tourne déjà).</summary>
        static bool _exitHooked;

        public static void Start()
        {
            if (_thread != null) return;
            _stop = false;
            Ready = false;
            Failed = false;
            Status = "Démarrage des capteurs…";
            _thread = new Thread(SafeLoop) { IsBackground = true, Name = "Rsolve capteurs", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
            if (!_exitHooked)
            {
                _exitHooked = true;
                System.Windows.Forms.Application.ApplicationExit += (s, e) => Shutdown();
            }
        }

        public static void Shutdown()
        {
            _stop = true;
            try { _thread?.Join(3000); } catch { }
            _thread = null;
        }

        /// <summary>Relance la lecture (après l'installation de PawnIO, pour profiter des nouveaux capteurs).</summary>
        public static void Restart()
        {
            Shutdown();
            _last = null;
            Start();
        }

        static void SafeLoop()
        {
            try
            {
                Loop();
            }
            catch (Exception ex)
            {
                Failed = true;
                Status = "Capteurs indisponibles : " + Describe(ex);
            }
        }

        static string Describe(Exception ex)
        {
            while (ex is System.Reflection.TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
            if (ex is System.IO.FileNotFoundException || ex is TypeLoadException || ex is System.IO.FileLoadException)
                return "bibliothèque de capteurs introuvable (" + ex.Message + ")";
            return ex.Message;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Loop()
        {
            var backend = new LhmBackend();
            backend.Open();
            Ready = true;
            Status = "Capteurs actifs";
            int errors = 0;
            while (!_stop)
            {
                var t0 = Environment.TickCount;
                try
                {
                    _last = backend.Read();
                    errors = 0;
                }
                catch (Exception ex)
                {
                    if (++errors >= 5) Status = "Lecture des capteurs en erreur : " + ex.Message;
                }
                var wait = IntervalMs - (Environment.TickCount - t0);
                for (int slept = 0; slept < Math.Max(100, wait) && !_stop; slept += 100) Thread.Sleep(100);
            }
            backend.Close();
        }
    }

    /// <summary>Tout ce qui parle à LibreHardwareMonitor.</summary>
    internal sealed class LhmBackend
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        Computer _computer;

        public void Open()
        {
            _computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMemoryEnabled = true,
                IsMotherboardEnabled = true,
                IsStorageEnabled = true,
                IsBatteryEnabled = true,
                // Pas de contrôleurs USB (NZXT, Corsair…) ni d'alims connectées : on ne touche pas aux périphériques des autres logiciels
                IsControllerEnabled = false,
                IsPsuEnabled = false,
                IsNetworkEnabled = false,
            };
            _computer.Open();
        }

        public void Close()
        {
            try { _computer?.Close(); } catch { }
        }

        public MonitorSnapshot Read()
        {
            var snap = new MonitorSnapshot();
            var all = new List<(IHardware hw, ISensor s)>();
            foreach (var hw in _computer.Hardware)
                Collect(hw, all);

            foreach (var (hw, s) in all)
            {
                snap.All.Add(new SensorReading
                {
                    Hardware = hw.Name,
                    HardwareKind = KindName(hw.HardwareType),
                    Name = s.Name,
                    Kind = TypeName(s.SensorType),
                    Unit = Unit(s.SensorType),
                    Id = s.Identifier.ToString(),
                    Value = Convert(s.SensorType, s.Value),
                    Min = Convert(s.SensorType, s.Min),
                    Max = Convert(s.SensorType, s.Max),
                });
            }
            snap.Key = Extract(all);
            snap.Key.Time = DateTime.Now;
            return snap;
        }

        static void Collect(IHardware hw, List<(IHardware, ISensor)> into)
        {
            try { hw.Update(); } catch { }
            foreach (var s in hw.Sensors) into.Add((hw, s));
            foreach (var sub in hw.SubHardware) Collect(sub, into);
        }

        static float? Convert(SensorType t, float? v)
        {
            if (!v.HasValue || float.IsNaN(v.Value) || float.IsInfinity(v.Value)) return null;
            // Débit en octets/s : on l'affiche en Mo/s
            if (t == SensorType.Throughput) return v.Value / 1000000f;
            return v.Value;
        }

        static string Unit(SensorType t)
        {
            switch (t)
            {
                case SensorType.Temperature: return "°C";
                case SensorType.Load:
                case SensorType.Control:
                case SensorType.Level:
                case SensorType.Humidity: return "%";
                case SensorType.Clock: return "MHz";
                case SensorType.Power: return "W";
                case SensorType.Fan: return "tr/min";
                case SensorType.Voltage: return "V";
                case SensorType.Current: return "A";
                case SensorType.Data: return "Go";
                case SensorType.SmallData: return "Mo";
                case SensorType.Throughput: return "Mo/s";
                case SensorType.Frequency: return "Hz";
                case SensorType.Flow: return "L/h";
                case SensorType.Energy: return "mWh";
                case SensorType.TimeSpan: return "s";
                case SensorType.Timing: return "ns";
                case SensorType.Noise: return "dBA";
                default: return "";
            }
        }

        static string TypeName(SensorType t)
        {
            switch (t)
            {
                case SensorType.Temperature: return "Température";
                case SensorType.Load: return "Charge";
                case SensorType.Clock: return "Fréquence";
                case SensorType.Power: return "Puissance";
                case SensorType.Fan: return "Ventilateur";
                case SensorType.Voltage: return "Tension";
                case SensorType.Current: return "Courant";
                case SensorType.Data: return "Données";
                case SensorType.SmallData: return "Mémoire";
                case SensorType.Throughput: return "Débit";
                case SensorType.Control: return "Commande ventilo";
                case SensorType.Level: return "Niveau";
                case SensorType.Frequency: return "Fréquence";
                case SensorType.Factor: return "Facteur";
                case SensorType.Energy: return "Énergie";
                case SensorType.TimeSpan: return "Durée";
                case SensorType.Timing: return "Timing";
                default: return t.ToString();
            }
        }

        static string KindName(HardwareType t)
        {
            switch (t)
            {
                case HardwareType.Cpu: return "Processeur";
                case HardwareType.GpuAmd:
                case HardwareType.GpuNvidia:
                case HardwareType.GpuIntel: return "Carte graphique";
                case HardwareType.Memory: return "Mémoire";
                case HardwareType.Motherboard: return "Carte mère";
                case HardwareType.SuperIO: return "Carte mère (capteurs)";
                case HardwareType.Storage: return "Disque";
                case HardwareType.Battery: return "Batterie";
                case HardwareType.EmbeddedController: return "Contrôleur";
                default: return t.ToString();
            }
        }

        static bool IsGpu(HardwareType t) => t == HardwareType.GpuAmd || t == HardwareType.GpuNvidia || t == HardwareType.GpuIntel;

        static float? Find(IEnumerable<(IHardware hw, ISensor s)> list, SensorType type, params string[] names)
        {
            foreach (var n in names)
            {
                foreach (var x in list)
                    if (x.s.SensorType == type && string.Equals(x.s.Name, n, StringComparison.OrdinalIgnoreCase) && x.s.Value.HasValue && !float.IsNaN(x.s.Value.Value))
                        return x.s.Value;
            }
            return null;
        }

        static KeyMetrics Extract(List<(IHardware hw, ISensor s)> all)
        {
            var k = new KeyMetrics();

            // ----- Processeur -----
            var cpuHw = all.Select(x => x.hw).FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
            if (cpuHw != null)
            {
                var cpu = all.Where(x => x.hw == cpuHw).ToList();
                k.CpuName = cpuHw.Name;
                k.CpuTemp = Find(cpu, SensorType.Temperature, "Core (Tctl/Tdie)", "CCDs Max (Tdie)", "Core (Tdie)", "Core (Tctl)", "CPU Package", "Core Max", "CPU Cores", "Core Average")
                            ?? cpu.Where(x => x.s.SensorType == SensorType.Temperature && x.s.Value.HasValue).Select(x => x.s.Value).FirstOrDefault();
                k.CpuLoad = Find(cpu, SensorType.Load, "CPU Total");
                k.CpuPower = Find(cpu, SensorType.Power, "Package", "CPU Package");
                k.CpuClock = Find(cpu, SensorType.Clock, "Cores (Average)");
                if (!k.CpuClock.HasValue)
                {
                    var re = new Regex(@"^Core #\d+$");
                    var clocks = cpu.Where(x => x.s.SensorType == SensorType.Clock && re.IsMatch(x.s.Name) && x.s.Value > 0).Select(x => x.s.Value.Value).ToList();
                    if (clocks.Count > 0) k.CpuClock = clocks.Average();
                }
            }

            // ----- Carte graphique : on prend la dédiée quand il y a aussi un iGPU -----
            var gpus = all.Select(x => x.hw).Where(h => IsGpu(h.HardwareType)).Distinct().ToList();
            IHardware gpuHw = null;
            int best = int.MinValue;
            foreach (var g in gpus)
            {
                var gs = all.Where(x => x.hw == g).ToList();
                var mem = Find(gs, SensorType.SmallData, "GPU Memory Total", "D3D Dedicated Memory Total") ?? 0;
                int score = 0;
                if (g.HardwareType != HardwareType.GpuIntel) score += 2;
                if (mem > 2048) score += 3;
                var n = g.Name ?? "";
                if (n.IndexOf("(TM) Graphics", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("UHD", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.IndexOf("Iris", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Vega", StringComparison.OrdinalIgnoreCase) >= 0) score -= 2;
                if (score > best) { best = score; gpuHw = g; }
            }
            if (gpuHw != null)
            {
                var gpu = all.Where(x => x.hw == gpuHw).ToList();
                k.GpuName = gpuHw.Name;
                k.GpuTemp = Find(gpu, SensorType.Temperature, "GPU Core");
                k.GpuHotSpot = Find(gpu, SensorType.Temperature, "GPU Hot Spot");
                k.GpuLoad = Find(gpu, SensorType.Load, "GPU Core", "D3D 3D");
                k.GpuClock = Find(gpu, SensorType.Clock, "GPU Core");
                k.GpuMemClock = Find(gpu, SensorType.Clock, "GPU Memory");
                k.GpuPower = Find(gpu, SensorType.Power, "GPU Package", "GPU Power", "GPU Total", "GPU PPT", "GPU Core");
                k.GpuFanRpm = Find(gpu, SensorType.Fan, "GPU Fan", "GPU", "GPU Fan 1");
                k.GpuFanPercent = Find(gpu, SensorType.Control, "GPU Fan", "GPU Fan 1");
                k.VramUsedMb = Find(gpu, SensorType.SmallData, "GPU Memory Used", "D3D Dedicated Memory Used");
                k.VramTotalMb = Find(gpu, SensorType.SmallData, "GPU Memory Total", "D3D Dedicated Memory Total");
            }

            // ----- Mémoire -----
            var memHw = all.Select(x => x.hw).FirstOrDefault(h => h.HardwareType == HardwareType.Memory);
            if (memHw != null)
            {
                var mem = all.Where(x => x.hw == memHw).ToList();
                k.RamUsedGb = Find(mem, SensorType.Data, "Memory Used");
                k.RamAvailableGb = Find(mem, SensorType.Data, "Memory Available");
                k.RamLoad = Find(mem, SensorType.Load, "Memory");
            }

            // ----- Disques : le plus chaud -----
            foreach (var x in all)
            {
                if (x.hw.HardwareType != HardwareType.Storage || x.s.SensorType != SensorType.Temperature || !x.s.Value.HasValue) continue;
                if (!k.MaxDiskTemp.HasValue || x.s.Value > k.MaxDiskTemp)
                {
                    k.MaxDiskTemp = x.s.Value;
                    k.MaxDiskTempName = x.hw.Name;
                }
            }
            return k;
        }
    }
}

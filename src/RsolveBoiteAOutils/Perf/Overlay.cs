using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Rsolve.Core;

namespace Rsolve.Perf
{
    /// <summary>Ce qu'on affiche dans le jeu (réglages enregistrés dans Config\overlay.txt).</summary>
    public class OverlayOptions
    {
        public bool Fps = true;
        public bool FrameTime = true;
        public bool CpuTemp = true;
        public bool CpuLoad = true;
        public bool CpuClock = false;
        public bool CpuPower = false;
        public bool GpuTemp = true;
        public bool GpuHotSpot = false;
        public bool GpuLoad = true;
        public bool GpuClock = true;
        public bool GpuPower = true;
        public bool GpuFan = false;
        public bool Vram = true;
        public bool Ram = true;
        public bool Time = false;

        static string FilePath => Path.Combine(Env.DataDir("Config"), "overlay.txt");

        public static OverlayOptions Load()
        {
            var o = new OverlayOptions();
            try
            {
                if (!File.Exists(FilePath)) return o;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var i = line.IndexOf('=');
                    if (i <= 0) continue;
                    var f = typeof(OverlayOptions).GetField(line.Substring(0, i).Trim());
                    if (f != null && f.FieldType == typeof(bool)) f.SetValue(o, line.Substring(i + 1).Trim() == "1");
                }
            }
            catch { }
            return o;
        }

        public void Save()
        {
            try
            {
                var sb = new StringBuilder();
                foreach (var f in typeof(OverlayOptions).GetFields())
                    if (f.FieldType == typeof(bool)) sb.Append(f.Name).Append('=').Append((bool)f.GetValue(this) ? "1" : "0").AppendLine();
                File.WriteAllText(FilePath, sb.ToString());
            }
            catch { }
        }
    }

    /// <summary>Fabrique le texte de l'overlay avec les balises de RTSS, aux couleurs Rsolve.</summary>
    public static class OverlayText
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // Variables RTSS : C0 turquoise (libellés), C1 blanc (valeurs), C2 gris (unités), C3 corail (enregistrement)
        // S0 = petite taille pour les unités ; A0/A1 = valeurs alignées à droite sur 4 et 5 caractères ; A2 = libellés alignés à gauche sur 4
        const string Header = "<C0=14B8A6><C1=FFFFFF><C2=9DB4C8><C3=EF6B6B><S0=60><A0=-4><A1=-5><A2=4>";

        public static string Build(KeyMetrics k, OverlayOptions o, bool tags, string recording = null)
        {
            var lines = new List<string>();
            if (!string.IsNullOrEmpty(recording))
                lines.Add(tags ? "<C3>REC<C> <C1>" + recording + "<C>" : "REC " + recording);

            if (k != null)
            {
                var gpu = new List<string>();
                if (o.GpuTemp) Add(gpu, k.GpuTemp, "°C", 0, tags);
                if (o.GpuHotSpot) Add(gpu, k.GpuHotSpot, "°C", 0, tags);
                if (o.GpuLoad) Add(gpu, k.GpuLoad, "%", 0, tags);
                if (o.GpuClock) Add(gpu, k.GpuClock, "MHz", 1, tags);
                if (o.GpuPower) Add(gpu, k.GpuPower, "W", 0, tags);
                if (o.GpuFan) Add(gpu, k.GpuFanRpm, "RPM", 1, tags);
                if (gpu.Count > 0) lines.Add(Line("GPU", gpu, tags));

                if (o.Vram && k.VramUsedMb.HasValue)
                    lines.Add(Line("VRAM", new List<string> { Value((k.VramUsedMb.Value / 1024f).ToString("0.0", Inv), "Go", 0, tags) }, tags));

                var cpu = new List<string>();
                if (o.CpuTemp) Add(cpu, k.CpuTemp, "°C", 0, tags);
                if (o.CpuLoad) Add(cpu, k.CpuLoad, "%", 0, tags);
                if (o.CpuClock) Add(cpu, k.CpuClock, "MHz", 1, tags);
                if (o.CpuPower) Add(cpu, k.CpuPower, "W", 0, tags);
                if (cpu.Count > 0) lines.Add(Line("CPU", cpu, tags));

                if (o.Ram && k.RamUsedGb.HasValue)
                    lines.Add(Line("RAM", new List<string> { Value(k.RamUsedGb.Value.ToString("0.0", Inv), "Go", 0, tags) }, tags));
            }

            var fps = new List<string>();
            if (o.Fps) fps.Add(Value("<FR>", "FPS", 0, tags));
            if (o.FrameTime) fps.Add(Value("<FT>", "ms", 1, tags));
            // Sans balises (très vieux RTSS), les macros ne sont pas comprises : on n'affiche pas la ligne
            if (fps.Count > 0 && tags) lines.Add(Line("FPS", fps, tags));

            if (o.Time) lines.Add(tags ? "<C2>" + DateTime.Now.ToString("HH:mm") + "<C>" : DateTime.Now.ToString("HH:mm"));

            var text = string.Join("\n", lines);
            return tags ? Header + text : text;
        }

        static void Add(List<string> parts, float? v, string unit, int align, bool tags)
        {
            if (!v.HasValue) return;
            parts.Add(Value(Math.Round(v.Value).ToString("0", Inv), unit, align, tags));
        }

        static string Value(string v, string unit, int align, bool tags)
        {
            if (!tags) return v + unit;
            return "<C1><A" + align + ">" + v + "<A><C><S0><C2>" + unit + "<C><S>";
        }

        static string Line(string label, List<string> parts, bool tags)
        {
            var head = tags ? "<C0><A2>" + label + "<A><C>" : label;
            return head + "  " + string.Join("  ", parts);
        }
    }
}

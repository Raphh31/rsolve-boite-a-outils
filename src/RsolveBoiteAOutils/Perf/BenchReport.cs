using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using Rsolve.Core;

namespace Rsolve.Perf
{
    /// <summary>Un benchmark passé (pour comparer avant/après une mise à jour de pilote, un nettoyage…).</summary>
    public class BenchHistoryEntry
    {
        public DateTime Date;
        public string Game = "";
        public double Duration, AvgFps, Low1, Low01;
        public string Gpu = "";
        public string Report = "";
    }

    public static class BenchReport
    {
        static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static string E(string s) => WebUtility.HtmlEncode(s ?? "");
        static string N(double v, string f = "0") => double.IsNaN(v) || double.IsInfinity(v) ? "?" : v.ToString(f, Fr);

        public static string Dir => Env.DataDir(Path.Combine("Rapports", "Benchmarks"));
        static string HistoryFile => Path.Combine(Dir, "historique.csv");

        // ---------- Historique ----------

        public static void AddToHistory(BenchResult r, string reportPath)
        {
            try
            {
                var gpu = r.Sensors.Select(s => s.GpuName).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "";
                var line = string.Join(";", new[]
                {
                    r.Date.ToString("yyyy-MM-dd HH:mm", Inv), Clean(r.Game), r.DurationSec.ToString("0", Inv), r.AvgFps.ToString("0.0", Inv),
                    r.Low1.ToString("0.0", Inv), r.Low01.ToString("0.0", Inv), Clean(gpu), Clean(reportPath),
                });
                if (!File.Exists(HistoryFile)) File.WriteAllText(HistoryFile, "date;jeu;duree_s;fps_moyen;low_1;low_01;gpu;rapport" + Environment.NewLine, new UTF8Encoding(true));
                File.AppendAllText(HistoryFile, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { }
        }

        static string Clean(string s) => (s ?? "").Replace(";", ",").Replace("\r", " ").Replace("\n", " ");

        public static List<BenchHistoryEntry> History()
        {
            var list = new List<BenchHistoryEntry>();
            try
            {
                if (!File.Exists(HistoryFile)) return list;
                foreach (var line in File.ReadAllLines(HistoryFile).Skip(1))
                {
                    var c = line.Split(';');
                    if (c.Length < 8) continue;
                    DateTime.TryParseExact(c[0], "yyyy-MM-dd HH:mm", Inv, DateTimeStyles.None, out var d);
                    list.Add(new BenchHistoryEntry
                    {
                        Date = d,
                        Game = c[1],
                        Duration = P(c[2]),
                        AvgFps = P(c[3]),
                        Low1 = P(c[4]),
                        Low01 = P(c[5]),
                        Gpu = c[6],
                        Report = c[7],
                    });
                }
            }
            catch { }
            list.Reverse();
            return list;
        }

        static double P(string s) => double.TryParse(s, NumberStyles.Float, Inv, out var v) ? v : 0;

        // ---------- Analyse en clair ----------

        public static List<(string level, string text)> Verdicts(BenchResult r)
        {
            var v = new List<(string, string)>();
            var gpuLoads = r.Sensors.Where(s => s.GpuLoad.HasValue).Select(s => (double)s.GpuLoad.Value).ToList();
            double gpuLoad = gpuLoads.Count > 0 ? gpuLoads.Average() : double.NaN;

            // Plafond d'images (V-Sync, limiteur, FreeSync avec limite)
            int[] caps = { 30, 60, 75, 90, 100, 120, 144, 165, 170, 180, 240, 280, 360 };
            // Plafond = FPS moyen collé à une valeur typique ET très stable seconde après seconde
            double perSecMean = r.FpsPerSecond.Count > 0 ? r.FpsPerSecond.Average() : 0;
            double perSecDev = r.FpsPerSecond.Count > 1 ? Math.Sqrt(r.FpsPerSecond.Sum(f => (f - perSecMean) * (f - perSecMean)) / r.FpsPerSecond.Count) : double.MaxValue;
            var cap = caps.FirstOrDefault(c => Math.Abs(r.AvgFps - c) / c < 0.02 && r.FpsPerSecond.Count > 3
                                               && r.FpsPerSecond.Max() < c * 1.04 && perSecDev < perSecMean * 0.03
                                               && !(r.Sensors.Count > 0 && r.Sensors.Where(s => s.GpuLoad.HasValue).Select(s => (double)s.GpuLoad.Value).DefaultIfEmpty(0).Average() >= 97));

            if (cap > 0)
                v.Add(("info", "Les FPS sont plafonnés autour de " + cap + " (V-Sync, limiteur d'images ou réglage du jeu). Pour mesurer la vraie puissance, enlève la limite le temps du test."));
            else if (!double.IsNaN(gpuLoad) && gpuLoad >= 94)
                v.Add(("good", "La carte graphique travaille à fond (" + N(gpuLoad) + " % en moyenne) : c'est elle qui fixe les FPS, c'est le cas normal en jeu."));
            else if (!double.IsNaN(gpuLoad) && gpuLoad < 85)
                v.Add(("caution", "La carte graphique n'est utilisée qu'à " + N(gpuLoad) + " % en moyenne : le processeur, la mémoire ou le moteur du jeu limitent les FPS. Monter la définition ou les détails ne coûtera presque rien."));

            if (r.AvgFps > 0 && r.Low1 < r.AvgFps * 0.5)
                v.Add(("caution", "Le 1 % low (" + N(r.Low1) + " FPS) est très en dessous de la moyenne : il y a des chutes ponctuelles qui se ressentent (chargements, shaders, manque de mémoire…)."));
            if (r.StutterPercentTime > 2 || (r.DurationSec > 0 && r.Stutters / r.DurationSec > 0.2))
                v.Add(("caution", r.Stutters + " saccades détectées (" + N(r.StutterPercentTime, "0.0") + " % du temps). Pistes : compilation des shaders au premier lancement, mémoire vive pleine, disque lent, pilote graphique à jour ?"));
            else if (r.Frames > 0)
                v.Add(("good", "Images régulières : " + (r.Stutters == 0 ? "aucune saccade" : r.Stutters + " saccade(s) seulement") + " sur " + N(r.DurationSec) + " s."));

            var gpuTemp = r.Sensors.Where(s => s.GpuTemp.HasValue).Select(s => s.GpuTemp.Value).DefaultIfEmpty(float.NaN).Max();
            var hot = r.Sensors.Where(s => s.GpuHotSpot.HasValue).Select(s => s.GpuHotSpot.Value).DefaultIfEmpty(float.NaN).Max();
            var cpuTemp = r.Sensors.Where(s => s.CpuTemp.HasValue).Select(s => s.CpuTemp.Value).DefaultIfEmpty(float.NaN).Max();
            if (!float.IsNaN(hot) && hot >= 100)
                v.Add(("caution", "Point chaud de la carte graphique à " + N(hot) + " °C : c'est élevé. À surveiller (poussière, flux d'air du boîtier, pâte thermique)."));
            else if (!float.IsNaN(gpuTemp) && gpuTemp >= 85)
                v.Add(("caution", "Carte graphique à " + N(gpuTemp) + " °C : c'est chaud. Vérifie la ventilation du boîtier."));
            else if (!float.IsNaN(gpuTemp))
                v.Add(("good", "Températures de la carte graphique correctes (max " + N(gpuTemp) + " °C" + (float.IsNaN(hot) ? "" : ", point chaud " + N(hot) + " °C") + ")."));
            if (!float.IsNaN(cpuTemp) && cpuTemp >= 95)
                v.Add(("caution", "Processeur à " + N(cpuTemp) + " °C pendant le jeu : il est à sa limite. Normal pour certains Ryzen récents et portables, sinon refroidissement à revoir."));
            return v;
        }

        // ---------- Rapport HTML ----------

        public static string Write(BenchResult r, string pcLine)
        {
            string logo = "";
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Rsolve.logo-clair.png"))
                    if (s != null) { var ms = new MemoryStream(); s.CopyTo(ms); logo = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray()); }
            }
            catch { }

            var sb = new StringBuilder();
            sb.Append(@"<!DOCTYPE html><html lang=""fr""><head><meta charset=""utf-8""><title>Benchmark ").Append(E(r.Game)).Append(@"</title><style>
body{font-family:'Segoe UI',Inter,Arial,sans-serif;color:#0F2A44;background:#fff;margin:0;padding:36px}
.wrap{max-width:900px;margin:0 auto}header{display:flex;justify-content:space-between;align-items:flex-end;border-bottom:2px solid #14B8A6;padding-bottom:14px;margin-bottom:20px}
header img{height:42px}h1{font-size:22px;margin:0 0 4px}.sub{color:#5B7189;font-size:13px}h2{font-size:16px;margin:28px 0 10px}
.kpis{display:grid;grid-template-columns:repeat(4,1fr);gap:10px}.kpi{background:#F3F7FA;border-radius:10px;padding:12px 14px}
.kpi .v{font-size:26px;font-weight:600}.kpi .l{font-size:12px;color:#5B7189}
table{width:100%;border-collapse:collapse;font-size:13.5px}td,th{padding:7px 10px;border-bottom:1px solid #E8EEF3;text-align:left}th{color:#5B7189;font-weight:600;font-size:12px}
.b{display:inline-block;padding:2px 10px;border-radius:10px;font-size:12px;font-weight:600;margin-right:6px}
.good{background:#D5F5EF;color:#085041}.caution{background:#FFF3D6;color:#7A5200}.info{background:#E8EEF3;color:#0F2A44}
ul.v{list-style:none;padding:0;margin:0}ul.v li{padding:7px 0;border-bottom:1px solid #F0F4F7;font-size:14px}
svg{width:100%;height:auto;background:#FAFCFD;border-radius:10px}.note{font-size:12px;color:#8CA3BA;margin-top:6px}
footer{margin-top:36px;color:#8CA3BA;font-size:12px;text-align:center}@media print{body{padding:0}}
</style></head><body><div class=""wrap"">");

            sb.Append("<header><div><h1>Benchmark : ").Append(E(string.IsNullOrEmpty(r.Game) ? "jeu" : r.Game)).Append("</h1><div class=\"sub\">")
              .Append(r.Date.ToString("dd/MM/yyyy à HH:mm", Fr)).Append(" · ").Append(N(r.DurationSec)).Append(" s · ").Append(N(r.Frames)).Append(" images")
              .Append(string.IsNullOrEmpty(r.Api) ? "" : " · " + E(r.Api)).Append("</div></div>");
            if (logo.Length > 0) sb.Append("<img src=\"").Append(logo).Append("\" alt=\"Rsolve\">");
            sb.Append("</header><div class=\"sub\">").Append(E(pcLine)).Append("</div>");

            sb.Append("<h2>Résultats</h2><div class=\"kpis\">");
            Kpi(sb, N(r.AvgFps), "FPS moyen");
            Kpi(sb, N(r.Low1), "1 % low");
            Kpi(sb, N(r.Low01), "0,1 % low");
            Kpi(sb, N(1000 / Math.Max(0.001, r.MedianMs), "0") + " / " + N(r.MedianMs, "0.0") + " ms", "Image typique (médiane)");
            sb.Append("</div>");

            sb.Append("<h2>En clair</h2><ul class=\"v\">");
            foreach (var (level, text) in Verdicts(r))
            {
                var lbl = level == "good" ? "OK" : level == "caution" ? "À noter" : "Info";
                sb.Append("<li><span class=\"b ").Append(level).Append("\">").Append(lbl).Append("</span>").Append(E(text)).Append("</li>");
            }
            sb.Append("</ul>");

            sb.Append("<h2>FPS seconde par seconde</h2>");
            sb.Append(LineChart(r.FpsPerSecond.Select((f, i) => (x: (double)i + 1, y: f)).ToList(), "s", "FPS", "#14B8A6", r.AvgFps, "moyenne"));

            sb.Append("<h2>Temps de chaque image</h2>");
            sb.Append(FrameTimeChart(r));
            sb.Append("<div class=\"note\">Plus la courbe est plate et basse, plus le jeu est fluide. Chaque pic est une image qui a mis plus longtemps à arriver (ressentie comme une saccade s'il est haut).</div>");

            if (r.Sensors.Count > 1)
            {
                var t0 = r.Sensors[0].Time;
                var gpuT = r.Sensors.Where(s => s.GpuTemp.HasValue).Select(s => (x: (s.Time - t0).TotalSeconds, y: (double)s.GpuTemp.Value)).ToList();
                var cpuT = r.Sensors.Where(s => s.CpuTemp.HasValue).Select(s => (x: (s.Time - t0).TotalSeconds, y: (double)s.CpuTemp.Value)).ToList();
                if (gpuT.Count > 1 || cpuT.Count > 1)
                {
                    sb.Append("<h2>Températures pendant le test</h2>");
                    sb.Append(MultiChart(new[] { ("Carte graphique", "#14B8A6", gpuT), ("Processeur", "#F2B84B", cpuT) }, "°C"));
                }

                sb.Append("<h2>Matériel pendant le test</h2><table><tr><th></th><th>Moyenne</th><th>Maximum</th></tr>");
                Row(sb, "Charge carte graphique", r.Sensors.Select(s => s.GpuLoad), "%");
                Row(sb, "Fréquence carte graphique", r.Sensors.Select(s => s.GpuClock), "MHz");
                Row(sb, "Consommation carte graphique", r.Sensors.Select(s => s.GpuPower), "W");
                Row(sb, "Température carte graphique", r.Sensors.Select(s => s.GpuTemp), "°C");
                Row(sb, "Point chaud carte graphique", r.Sensors.Select(s => s.GpuHotSpot), "°C");
                Row(sb, "Mémoire vidéo utilisée", r.Sensors.Select(s => s.VramUsedMb.HasValue ? s.VramUsedMb / 1024f : null), "Go", "0.0");
                Row(sb, "Charge processeur", r.Sensors.Select(s => s.CpuLoad), "%");
                Row(sb, "Fréquence processeur", r.Sensors.Select(s => s.CpuClock), "MHz");
                Row(sb, "Température processeur", r.Sensors.Select(s => s.CpuTemp), "°C");
                Row(sb, "Mémoire vive utilisée", r.Sensors.Select(s => s.RamUsedGb), "Go", "0.0");
                sb.Append("</table>");
            }

            sb.Append("<h2>Détail</h2><table>");
            Pair(sb, "Image la plus lente", N(r.MaxFrameMs, "0.0") + " ms (" + N(r.MinFps) + " FPS)");
            Pair(sb, "Moyenne du pire 1 % des images", N(r.Low1Avg) + " FPS");
            Pair(sb, "Écart type des temps d'image", N(r.StdDevMs, "0.00") + " ms");
            Pair(sb, "Saccades", r.Stutters + " (" + N(r.StutterPercentTime, "0.0") + " % du temps)");
            if (!string.IsNullOrEmpty(r.PresentMode)) Pair(sb, "Mode d'affichage", r.PresentMode);
            Pair(sb, "Fichier de mesure brut", r.CsvPath);
            sb.Append("</table><div class=\"note\">1 % low : FPS au 99e centile des temps d'image (l'image la plus lente parmi les 99 % les plus rapides). Saccade : image plus de 2,5 fois plus longue que la médiane. Mesure par PresentMon (Intel), sans injection dans le jeu.</div>");
            sb.Append("<footer>Rsolve · Votre informatique, résolue</footer></div></body></html>");

            var file = Path.Combine(Dir, "Benchmark_" + Env.SafeFileName(string.IsNullOrEmpty(r.Game) ? "jeu" : Path.GetFileNameWithoutExtension(r.Game)) + "_" + r.Date.ToString("yyyy-MM-dd_HH-mm-ss") + ".html");
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
            return file;
        }

        static void Kpi(StringBuilder sb, string v, string l)
            => sb.Append("<div class=\"kpi\"><div class=\"v\">").Append(E(v)).Append("</div><div class=\"l\">").Append(E(l)).Append("</div></div>");

        static void Pair(StringBuilder sb, string k, string v)
            => sb.Append("<tr><td>").Append(E(k)).Append("</td><td>").Append(E(v)).Append("</td></tr>");

        static void Row(StringBuilder sb, string label, IEnumerable<float?> values, string unit, string fmt = "0")
        {
            var list = values.Where(x => x.HasValue && !float.IsNaN(x.Value)).Select(x => (double)x.Value).ToList();
            if (list.Count == 0) return;
            sb.Append("<tr><td>").Append(E(label)).Append("</td><td>").Append(N(list.Average(), fmt)).Append(' ').Append(unit)
              .Append("</td><td>").Append(N(list.Max(), fmt)).Append(' ').Append(unit).Append("</td></tr>");
        }

        // ---------- Graphiques SVG (dans le rapport, sans dépendance) ----------

        const int W = 900, H = 240, L = 46, R = 14, T = 14, B = 28;

        static string Svg(string body) => "<svg viewBox=\"0 0 " + W + " " + H + "\" xmlns=\"http://www.w3.org/2000/svg\" font-family=\"Segoe UI,Arial\" font-size=\"11\">" + body + "</svg>";

        static double Nice(double max)
        {
            if (max <= 0) return 1;
            var e = Math.Pow(10, Math.Floor(Math.Log10(max)));
            foreach (var m in new[] { 1, 2, 2.5, 5, 10 })
                if (m * e >= max) return m * e;
            return 10 * e;
        }

        static string Axes(double xMax, double yMax, string xUnit, string yUnit)
        {
            var sb = new StringBuilder();
            for (int i = 0; i <= 4; i++)
            {
                double yv = yMax * i / 4;
                double y = T + (H - T - B) * (1 - i / 4.0);
                sb.Append("<line x1=\"").Append(L).Append("\" x2=\"").Append(W - R).Append("\" y1=\"").Append(F(y)).Append("\" y2=\"").Append(F(y)).Append("\" stroke=\"#E3EAF0\"/>");
                sb.Append("<text x=\"").Append(L - 6).Append("\" y=\"").Append(F(y + 4)).Append("\" text-anchor=\"end\" fill=\"#5B7189\">").Append(N(yv, yMax < 10 ? "0.#" : "0")).Append("</text>");
            }
            for (int i = 0; i <= 6; i++)
            {
                double xv = xMax * i / 6;
                double x = L + (W - L - R) * i / 6.0;
                sb.Append("<text x=\"").Append(F(x)).Append("\" y=\"").Append(H - 8).Append("\" text-anchor=\"middle\" fill=\"#5B7189\">").Append(N(xv)).Append(' ').Append(xUnit).Append("</text>");
            }
            sb.Append("<text x=\"").Append(L).Append("\" y=\"").Append(T - 3).Append("\" fill=\"#5B7189\">").Append(E(yUnit)).Append("</text>");
            return sb.ToString();
        }

        static string F(double v) => v.ToString("0.#", Inv);

        static string PathData(List<(double x, double y)> pts, double xMax, double yMax)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < pts.Count; i++)
            {
                double x = L + (W - L - R) * (xMax <= 0 ? 0 : pts[i].x / xMax);
                double y = T + (H - T - B) * (1 - Math.Min(1, pts[i].y / yMax));
                sb.Append(i == 0 ? "M" : "L").Append(F(x)).Append(',').Append(F(y));
            }
            return sb.ToString();
        }

        static string LineChart(List<(double x, double y)> pts, string xUnit, string yUnit, string color, double refLine, string refLabel)
        {
            if (pts.Count < 2) return "<div class=\"note\">Pas assez de données.</div>";
            double xMax = pts.Max(p => p.x), yMax = Nice(pts.Max(p => p.y) * 1.08);
            var sb = new StringBuilder(Axes(xMax, yMax, xUnit, yUnit));
            sb.Append("<path d=\"").Append(PathData(pts, xMax, yMax)).Append("\" fill=\"none\" stroke=\"").Append(color).Append("\" stroke-width=\"2\"/>");
            if (refLine > 0)
            {
                double y = T + (H - T - B) * (1 - Math.Min(1, refLine / yMax));
                sb.Append("<line x1=\"").Append(L).Append("\" x2=\"").Append(W - R).Append("\" y1=\"").Append(F(y)).Append("\" y2=\"").Append(F(y)).Append("\" stroke=\"#0F2A44\" stroke-dasharray=\"5 4\" stroke-width=\"1\"/>");
                sb.Append("<text x=\"").Append(W - R - 4).Append("\" y=\"").Append(F(y - 5)).Append("\" text-anchor=\"end\" fill=\"#0F2A44\">").Append(E(refLabel)).Append(' ').Append(N(refLine)).Append("</text>");
            }
            return Svg(sb.ToString());
        }

        static string FrameTimeChart(BenchResult r)
        {
            if (r.FrameMs.Count < 2) return "<div class=\"note\">Pas assez de données.</div>";
            // Au plus 900 points : on garde le maximum de chaque tranche pour ne perdre aucun pic
            int buckets = Math.Min(900, r.FrameMs.Count);
            var pts = new List<(double x, double y)>();
            for (int b = 0; b < buckets; b++)
            {
                int from = (int)((long)b * r.FrameMs.Count / buckets), to = (int)((long)(b + 1) * r.FrameMs.Count / buckets);
                double max = 0;
                for (int i = from; i < to; i++) max = Math.Max(max, r.FrameMs[i]);
                pts.Add((r.Times[Math.Max(from, Math.Min(to - 1, r.Times.Count - 1))], max));
            }
            double xMax = r.DurationSec;
            // Échelle : jusqu'à 4 fois la médiane (les très gros pics restent visibles, coupés en haut)
            double yMax = Nice(Math.Min(pts.Max(p => p.y), Math.Max(r.MedianMs * 4, 20)) * 1.05);
            var sb = new StringBuilder(Axes(xMax, yMax, "s", "ms"));
            sb.Append("<path d=\"").Append(PathData(pts, xMax, yMax)).Append("\" fill=\"none\" stroke=\"#0F2A44\" stroke-width=\"1.2\"/>");
            return Svg(sb.ToString());
        }

        static string MultiChart(IEnumerable<(string name, string color, List<(double x, double y)> pts)> series, string yUnit)
        {
            var list = series.Where(s => s.pts.Count > 1).ToList();
            if (list.Count == 0) return "";
            double xMax = list.Max(s => s.pts.Max(p => p.x)), yMax = Nice(list.Max(s => s.pts.Max(p => p.y)) * 1.1);
            var sb = new StringBuilder(Axes(xMax, yMax, "s", yUnit));
            int lx = L + 10;
            foreach (var s in list)
            {
                sb.Append("<path d=\"").Append(PathData(s.pts, xMax, yMax)).Append("\" fill=\"none\" stroke=\"").Append(s.color).Append("\" stroke-width=\"2\"/>");
                sb.Append("<rect x=\"").Append(lx).Append("\" y=\"").Append(T + 4).Append("\" width=\"10\" height=\"10\" rx=\"2\" fill=\"").Append(s.color).Append("\"/>");
                sb.Append("<text x=\"").Append(lx + 14).Append("\" y=\"").Append(T + 13).Append("\" fill=\"#0F2A44\">").Append(E(s.name)).Append("</text>");
                lx += 30 + s.name.Length * 7;
            }
            return Svg(sb.ToString());
        }
    }
}

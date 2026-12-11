using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Rsolve.Core;
using RsolvePilotes.Infra;

namespace Rsolve.Perf
{
    /// <summary>
    /// PresentMon (Intel, open source, licence MIT) : mesure chaque image affichée grâce aux événements
    /// de Windows (ETW). Rien n'est injecté dans le jeu, donc aucun souci avec les anti-triche.
    /// </summary>
    public static class PresentMonTool
    {
        const string LatestApi = "https://api.github.com/repos/GameTechDev/PresentMon/releases/latest";
        public const string SessionName = "RsolveBench";

        /// <summary>L'exe le plus récent déjà présent dans le dossier Outils, sinon null.</summary>
        public static string Find()
        {
            try
            {
                return Directory.GetFiles(ToolBox.Dir, "PresentMon*.exe")
                    .Where(f => !f.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => Versions.Parse(Path.GetFileName(f)) ?? new Version(0, 0))
                    .FirstOrDefault();
            }
            catch { return null; }
        }

        /// <summary>Télécharge la dernière version de la console PresentMon (environ 1 Mo).</summary>
        public static string Download(Action<string> log)
        {
            Http.Init();
            log?.Invoke("Recherche de la dernière version de PresentMon…");
            var rel = Http.GetJson(LatestApi);
            string url = null, name = null;
            foreach (var a in Json.Arr(rel, "assets"))
            {
                var n = Json.Str(a, "name");
                if (Regex.IsMatch(n, @"^PresentMon-[\d.]+-x64\.exe$", RegexOptions.IgnoreCase)) { name = n; url = Json.Str(a, "browser_download_url"); break; }
            }
            if (url == null)
                foreach (var a in Json.Arr(rel, "assets"))
                {
                    var n = Json.Str(a, "name");
                    if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && n.IndexOf("x64", StringComparison.OrdinalIgnoreCase) >= 0) { name = n; url = Json.Str(a, "browser_download_url"); break; }
                }
            if (url == null) throw new Exception("aucun exe PresentMon trouvé dans la dernière version publiée");

            if (!url.StartsWith("https://github.com/GameTechDev/PresentMon/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new Exception("adresse de téléchargement inattendue : " + url);
            var dest = Path.Combine(ToolBox.Dir, Path.GetFileName(name));
            log?.Invoke("Téléchargement de " + name + "…");
            ToolBox.Download(url, dest);
            // Empreinte gardée dans HKLM : l'exe ne sera relancé que s'il n'a pas été modifié depuis
            TrustStore.Remember(dest);
            var signer = Authenticode.IsValid(dest) ? Authenticode.Signer(dest) : "";
            log?.Invoke(signer.Length > 0 ? "PresentMon prêt (signé par " + signer + ")." : "PresentMon prêt.");
            return dest;
        }

        /// <summary>
        /// L'exe est rangé à côté de la boîte à outils et lancé en administrateur : on vérifie qu'il est
        /// signé par Intel, ou identique à celui qu'on a téléchargé nous-mêmes.
        /// </summary>
        public static bool IsTrusted(string exe)
        {
            try { return File.Exists(exe) && (Authenticode.IsSignedBy(exe, "Intel") || TrustStore.IsKnown(exe)); }
            catch { return false; }
        }

        /// <summary>Arrête proprement une capture en cours (PresentMon écrit alors la fin du fichier).</summary>
        public static void StopSession(string exe)
        {
            if (!IsTrusted(exe)) return;
            try
            {
                var p = Process.Start(new ProcessStartInfo(exe, "--terminate_existing_session --session_name " + SessionName)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                p?.WaitForExit(8000);
            }
            catch { }
        }
    }

    /// <summary>Une capture PresentMon en cours.</summary>
    public class BenchCapture
    {
        Process _process;
        readonly StringBuilder _output = new StringBuilder();
        public string Exe { get; private set; }
        public string CsvPath { get; private set; }
        public int ProcessId { get; private set; }
        public string ProcessName { get; private set; }
        public DateTime Started { get; private set; }
        public int Seconds { get; private set; }

        public bool HasExited
        {
            get { try { return _process == null || _process.HasExited; } catch { return true; } }
        }

        public string Output { get { lock (_output) return _output.ToString(); } }

        public static BenchCapture Start(string exe, int pid, string processName, int seconds, string csvPath)
        {
            if (!PresentMonTool.IsTrusted(exe))
                throw new InvalidOperationException("PresentMon a été modifié depuis son téléchargement : supprime-le du dossier Outils, il sera retéléchargé.");
            var c = new BenchCapture { Exe = exe, CsvPath = csvPath, ProcessId = pid, ProcessName = processName, Seconds = seconds, Started = DateTime.Now };
            var args = new StringBuilder();
            args.Append("--process_id ").Append(pid);
            args.Append(" --output_file \"").Append(csvPath).Append('"');
            args.Append(" --no_console_stats --session_name ").Append(PresentMonTool.SessionName).Append(" --stop_existing_session --terminate_on_proc_exit");
            if (seconds > 0) args.Append(" --timed ").Append(seconds).Append(" --terminate_after_timed");

            var psi = new ProcessStartInfo(exe, args.ToString())
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe),
            };
            c._process = new Process { StartInfo = psi };
            DataReceivedEventHandler h = (s, e) => { if (e.Data != null) lock (c._output) c._output.AppendLine(e.Data); };
            c._process.OutputDataReceived += h;
            c._process.ErrorDataReceived += h;
            c._process.Start();
            c._process.BeginOutputReadLine();
            c._process.BeginErrorReadLine();
            return c;
        }

        /// <summary>Arrête la capture et attend que le fichier soit complet.</summary>
        public void Stop()
        {
            if (HasExited) return;
            PresentMonTool.StopSession(Exe);
            try
            {
                if (!_process.WaitForExit(10000)) _process.Kill();
            }
            catch { }
        }

        public void WaitForExit(int ms)
        {
            try { _process?.WaitForExit(ms); } catch { }
        }
    }

    /// <summary>Résultat d'un benchmark.</summary>
    public class BenchResult
    {
        public string Game = "";
        public string Api = "";
        public string PresentMode = "";
        public DateTime Date = DateTime.Now;
        public double DurationSec;
        public int Frames;
        public double AvgFps, Low1, Low01, Low1Avg, MinFps, MaxFrameMs, MedianMs, StdDevMs;
        public int Stutters;
        public double StutterPercentTime;
        /// <summary>Temps (s) et durée de chaque image (ms), dans l'ordre.</summary>
        public List<double> Times = new List<double>();
        public List<double> FrameMs = new List<double>();
        /// <summary>FPS seconde par seconde.</summary>
        public List<double> FpsPerSecond = new List<double>();
        public List<KeyMetrics> Sensors = new List<KeyMetrics>();
        public string CsvPath = "";
        public string Error;
    }

    public static class BenchAnalyzer
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Lit le CSV de PresentMon et calcule les statistiques (gère les formats 1.x et 2.x).</summary>
        public static BenchResult Analyze(string csvPath)
        {
            var r = new BenchResult { CsvPath = csvPath };
            if (!File.Exists(csvPath)) { r.Error = "Aucune image enregistrée (le fichier de mesure n'existe pas)."; return r; }

            string[] header = null;
            int cApp = -1, cSwap = -1, cFrame = -1, cRuntime = -1, cMode = -1;
            var bySwap = new Dictionary<string, List<double>>();
            var meta = new Dictionary<string, (string app, string api, string mode)>();

            using (var reader = new StreamReader(new FileStream(csvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    var cells = line.Split(',');
                    if (header == null)
                    {
                        header = cells;
                        cApp = Index(header, "Application");
                        cSwap = Index(header, "SwapChainAddress");
                        cRuntime = Index(header, "PresentRuntime");
                        cMode = Index(header, "PresentMode");
                        // 1.x et 2.x par défaut : MsBetweenPresents ; métriques 2.x : FrameTime
                        cFrame = Index(header, "MsBetweenPresents");
                        if (cFrame < 0) cFrame = Index(header, "FrameTime");
                        if (cFrame < 0) cFrame = Index(header, "msBetweenPresents");
                        if (cFrame < 0) { r.Error = "Format de mesure inconnu (colonne de temps d'image introuvable)."; return r; }
                        continue;
                    }
                    if (cells.Length <= cFrame) continue;
                    if (!double.TryParse(cells[cFrame], NumberStyles.Float, Inv, out var ms) || ms <= 0 || ms > 5000) continue;
                    var key = cSwap >= 0 && cSwap < cells.Length ? cells[cSwap] : "0";
                    if (!bySwap.TryGetValue(key, out var list)) { list = new List<double>(); bySwap[key] = list; }
                    list.Add(ms);
                    if (!meta.ContainsKey(key))
                        meta[key] = (Cell(cells, cApp), Cell(cells, cRuntime), Cell(cells, cMode));
                }
            }

            if (bySwap.Count == 0) { r.Error = "Aucune image enregistrée. Le jeu était-il bien affiché pendant la mesure ?"; return r; }
            // La chaîne d'affichage principale du jeu = celle qui a le plus d'images
            var main = bySwap.OrderByDescending(kv => kv.Value.Count).First();
            var m = meta[main.Key];
            r.Game = m.app;
            r.Api = m.api;
            r.PresentMode = m.mode;
            Compute(r, main.Value);
            return r;
        }

        static string Cell(string[] cells, int i) => i >= 0 && i < cells.Length ? cells[i] : "";

        static int Index(string[] header, string name)
        {
            for (int i = 0; i < header.Length; i++)
                if (string.Equals(header[i].Trim(), name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        public static void Compute(BenchResult r, List<double> frames)
        {
            r.FrameMs = frames;
            r.Frames = frames.Count;
            if (frames.Count < 2) { r.Error = "Trop peu d'images enregistrées pour un résultat fiable."; return; }

            double total = 0;
            r.Times = new List<double>(frames.Count);
            foreach (var f in frames) { total += f; r.Times.Add(total / 1000.0); }
            r.DurationSec = total / 1000.0;
            // FPS moyen = images / temps (et non la moyenne des FPS, qui surestime)
            r.AvgFps = frames.Count * 1000.0 / total;

            var sorted = frames.OrderBy(x => x).ToList();
            r.MedianMs = Percentile(sorted, 50);
            // 1 % low = FPS correspondant au 99e centile des temps d'image (méthode la plus répandue)
            r.Low1 = 1000.0 / Percentile(sorted, 99);
            r.Low01 = 1000.0 / Percentile(sorted, 99.9);
            // Variante : moyenne du pire 1 % des images
            int worst = Math.Max(1, frames.Count / 100);
            r.Low1Avg = 1000.0 / sorted.Skip(sorted.Count - worst).Average();
            r.MaxFrameMs = sorted[sorted.Count - 1];
            r.MinFps = 1000.0 / r.MaxFrameMs;

            double mean = total / frames.Count, variance = 0;
            foreach (var f in frames) variance += (f - mean) * (f - mean);
            r.StdDevMs = Math.Sqrt(variance / frames.Count);

            // Saccade = image plus de 2,5 fois plus longue que la médiane (et au moins 10 ms au-dessus)
            double stutterTime = 0;
            foreach (var f in frames)
                if (f > r.MedianMs * 2.5 && f - r.MedianMs > 10) { r.Stutters++; stutterTime += f; }
            r.StutterPercentTime = stutterTime / total * 100;

            // FPS seconde par seconde
            r.FpsPerSecond = new List<double>();
            double acc = 0; int count = 0;
            foreach (var f in frames)
            {
                acc += f; count++;
                if (acc >= 1000) { r.FpsPerSecond.Add(count * 1000.0 / acc); acc = 0; count = 0; }
            }
            if (acc >= 300) r.FpsPerSecond.Add(count * 1000.0 / acc);
        }

        static double Percentile(List<double> sorted, double p)
        {
            if (sorted.Count == 0) return 0;
            var pos = (sorted.Count - 1) * p / 100.0;
            int lo = (int)Math.Floor(pos), hi = (int)Math.Ceiling(pos);
            return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
        }
    }
}

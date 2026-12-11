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
}

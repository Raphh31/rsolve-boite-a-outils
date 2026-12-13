using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Rsolve.Core
{
    /// <summary>Lance des outils Windows (sfc, dism, netsh…) et récupère leur sortie au fil de l'eau.</summary>
    public static class Runner
    {
        public static string Sys(string exe)
        {
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (string.IsNullOrEmpty(win)) win = Environment.GetEnvironmentVariable("SystemRoot") ?? @"X:\Windows";
            if (!Environment.Is64BitProcess && Environment.Is64BitOperatingSystem)
            {
                var native = Path.Combine(win, "Sysnative", exe);
                if (File.Exists(native)) return native;
            }
            return Path.Combine(win, "System32", exe);
        }

        /// <summary>Lance une commande ; onLine reçoit chaque ligne. Retourne le code de sortie.</summary>
        public static Task<int> RunAsync(string file, string args, Action<string> onLine, Encoding encoding = null)
        {
            return Task.Run(() =>
            {
                var enc = encoding ?? Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
                var psi = new ProcessStartInfo(file, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = enc,
                    StandardErrorEncoding = enc,
                };
                try
                {
                    using (var p = new Process { StartInfo = psi })
                    {
                        DataReceivedEventHandler h = (s, e) =>
                        {
                            if (e.Data == null) return;
                            var line = e.Data.Replace("\0", "").TrimEnd();
                            if (line.Length > 0) onLine?.Invoke(line);
                        };
                        p.OutputDataReceived += h;
                        p.ErrorDataReceived += h;
                        p.Start();
                        p.BeginOutputReadLine();
                        p.BeginErrorReadLine();
                        p.WaitForExit();
                        return p.ExitCode;
                    }
                }
                catch (Exception ex)
                {
                    onLine?.Invoke("Impossible de lancer " + Path.GetFileName(file) + " : " + ex.Message);
                    return -1;
                }
            });
        }

        /// <summary>Lance une commande et retourne toute sa sortie.</summary>
        public static string Capture(string file, string args, int timeoutMs = 60000)
        {
            var sb = new StringBuilder();
            var enc = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            var psi = new ProcessStartInfo(file, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = enc,
                StandardErrorEncoding = enc,
            };
            try
            {
                using (var p = new Process { StartInfo = psi })
                {
                    DataReceivedEventHandler h = (s, e) =>
                    {
                        if (e.Data == null) return;
                        var line = e.Data.Replace("\0", "").TrimEnd();
                        if (line.Length > 0) lock (sb) sb.AppendLine(line);
                    };
                    p.OutputDataReceived += h;
                    p.ErrorDataReceived += h;
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        // Délai dépassé : on arrête l'outil au lieu de le laisser tourner en arrière-plan
                        try { p.Kill(); } catch { }
                        lock (sb) sb.AppendLine(Path.GetFileName(file) + " ne répond plus : arrêté après " + (timeoutMs / 1000) + " s.");
                    }
                    else p.WaitForExit();
                }
            }
            catch (Exception ex)
            {
                lock (sb) sb.AppendLine("Impossible de lancer " + Path.GetFileName(file) + " : " + ex.Message);
            }
            lock (sb) return sb.ToString();
        }

        public static void Open(string target, string args = null)
        {
            try
            {
                var psi = new ProcessStartInfo(target) { UseShellExecute = true };
                if (!string.IsNullOrEmpty(args)) psi.Arguments = args;
                Process.Start(psi);
            }
            catch { }
        }
    }
}

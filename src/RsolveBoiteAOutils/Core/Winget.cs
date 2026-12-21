using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Rsolve.Core
{
    /// <summary>
    /// winget, le gestionnaire de logiciels officiel de Windows. On lance directement le programme de Microsoft, dans
    /// Program Files (protégé), et pas le raccourci « winget » du dossier de l'utilisateur : n'importe quel programme sans
    /// droits pourrait y poser le sien, et il serait alors lancé en administrateur.
    /// </summary>
    public static class Winget
    {
        public const int NotFound = 9009;
        static string _path;

        /// <summary>Chemin de winget.exe, null s'il n'est pas installé.</summary>
        public static string FindExe()
        {
            if (_path != null && File.Exists(_path)) return _path;
            try
            {
                var apps = Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
                _path = Directory.GetDirectories(apps, "Microsoft.DesktopAppInstaller_*__8wekyb3d8bbwe")
                    .Where(d => Path.GetFileName(d).Contains(Environment.Is64BitOperatingSystem ? "_x64_" : "_x86_") || Path.GetFileName(d).Contains("_arm64_"))
                    .Select(d => new { exe = Path.Combine(d, "winget.exe"), version = Version.TryParse(Path.GetFileName(d).Split('_')[1], out var v) ? v : new Version(0, 0) })
                    .Where(x => File.Exists(x.exe)).OrderByDescending(x => x.version).Select(x => x.exe).FirstOrDefault();
            }
            catch { _path = null; }
            return _path;
        }

        /// <summary>Lance winget et transmet sa sortie (sans les barres animées). Retourne NotFound s'il est absent.</summary>
        public static async Task<int> RunAsync(string args, Action<string> log)
        {
            var exe = FindExe();
            if (exe == null)
            {
                log?.Invoke("winget introuvable : installe « Programme d'installation d'application » depuis le Microsoft Store (Windows 10 1809 minimum).");
                return NotFound;
            }
            var code = await Runner.RunAsync(exe, args, l =>
            {
                var t = l.Trim();
                if (t.Length == 0 || t.All(ch => "-\\|/█▒░ ".IndexOf(ch) >= 0) || t.Contains("██")) return;
                log?.Invoke(t);
            }, Encoding.UTF8);
            if (code != 0) log?.Invoke("winget a terminé avec le code 0x" + code.ToString("X8") + ".");
            return code;
        }
    }
}

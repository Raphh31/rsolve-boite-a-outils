using System;
using System.IO;
using Microsoft.Win32;

namespace Rsolve.Core
{
    public static class Env
    {
        static readonly bool _isWinPE = DetectWinPE();

        /// <summary>Vrai quand l'appli tourne dans WinPE (lu une seule fois au lancement).</summary>
        public static bool IsWinPE => _isWinPE;

        static bool DetectWinPE()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\MiniNT"))
                    return k != null;
            }
            catch { return false; }
        }

        public static string AppDir => AppDomain.CurrentDomain.BaseDirectory;

        /// <summary>Dossier à côté de l'exe (clé USB) si possible, sinon dans le profil ou le dossier temporaire.</summary>
        public static string DataDir(string name)
        {
            foreach (var root in new[]
                     {
                         AppDir,
                         Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rsolve", "BoiteAOutils"),
                         Path.Combine(Path.GetTempPath(), "Rsolve"),
                     })
            {
                try
                {
                    if (string.IsNullOrEmpty(root)) continue;
                    var dir = Path.Combine(root, name);
                    Directory.CreateDirectory(dir);
                    var probe = Path.Combine(dir, ".test");
                    File.WriteAllText(probe, "ok");
                    File.Delete(probe);
                    return dir;
                }
                catch { }
            }
            return Path.GetTempPath();
        }

        public static string SafeFileName(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Replace(' ', '_');
        }
    }
}

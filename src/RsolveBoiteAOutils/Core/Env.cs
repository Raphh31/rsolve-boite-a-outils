using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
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

        // ---------- Où ranger les données ----------

        const string ExeName = "RsolveBoiteAOutils.exe";
        /// <summary>Fichier témoin posé sur la clé par Creer-cle-WinPE.ps1 : « c'est ici qu'on range tout ».</summary>
        public const string KeyMarker = "rsolve-cle.txt";

        static readonly object Lock = new object();
        static string _winpeRoot;
        static bool _winpeSearched;

        /// <summary>
        /// Dans WinPE, l'appli tourne depuis X:, un disque en mémoire vidé au redémarrage : rapports, fiches et réglages
        /// y seraient perdus. On range donc tout sur la clé, là où est l'exe (pour retrouver les mêmes fiches sous Windows).
        /// Null si aucune clé n'a été reconnue.
        /// </summary>
        static string WinpeRoot()
        {
            lock (Lock)
            {
                if (_winpeSearched && (_winpeRoot == null || Directory.Exists(Path.GetPathRoot(_winpeRoot)))) return _winpeRoot;
                _winpeSearched = true;
                _winpeRoot = null;
                try
                {
                    var best = Drives().Select(d => new { d, score = KeyScore(d) }).Where(x => x.score > 0).OrderByDescending(x => x.score).FirstOrDefault();
                    if (best != null) _winpeRoot = AppFolderOn(best.d.Name);
                }
                catch { }
                return _winpeRoot;
            }
        }

        static IEnumerable<DriveInfo> Drives()
            => DriveInfo.GetDrives().Where(d => !d.Name.StartsWith("X", StringComparison.OrdinalIgnoreCase)
                                                && (d.DriveType == DriveType.Removable || d.DriveType == DriveType.Fixed) && Ready(d));

        static bool Ready(DriveInfo d) { try { return d.IsReady; } catch { return false; } }

        /// <summary>Plus c'est grand, plus on est sûr que c'est la clé du technicien (et pas un disque du client).</summary>
        static int KeyScore(DriveInfo d)
        {
            var root = d.Name;
            if (File.Exists(Path.Combine(root, KeyMarker))) return 5;
            if (File.Exists(Path.Combine(root, ExeName)) || File.Exists(Path.Combine(root, "Rsolve", ExeName))) return 4;
            string label = "";
            try { label = d.VolumeLabel ?? ""; } catch { }
            if (label.Equals("Ventoy", StringComparison.OrdinalIgnoreCase)) return 3;
            if (d.DriveType == DriveType.Removable && File.Exists(Path.Combine(root, "sources", "boot.wim"))) return 2;
            return 0;
        }

        static string AppFolderOn(string root)
            => File.Exists(Path.Combine(root, ExeName)) ? root : Path.Combine(root, "Rsolve");

        /// <summary>WinPE sans clé reconnue : ce qui est enregistré disparaît au redémarrage (l'appli prévient et propose de choisir).</summary>
        public static bool DataIsVolatile => IsWinPE && WinpeRoot() == null;

        /// <summary>Lecteurs où ranger les données dans WinPE, proposés quand la clé n'a pas été reconnue.</summary>
        public static string[] WritableDrives() => Drives().Select(d => d.Name.Substring(0, 2)).ToArray();

        /// <summary>Choix du lecteur par l'utilisateur (« E: ») dans WinPE.</summary>
        public static void UseDrive(string letter)
        {
            lock (Lock)
            {
                _winpeSearched = true;
                _winpeRoot = AppFolderOn(letter.Substring(0, 1).ToUpperInvariant() + ":\\");
            }
        }

        /// <summary>Lecteurs qui portent l'appli ou ses données : jamais formatés, effacés ni écrasés.</summary>
        public static bool IsOwnDrive(char letter)
        {
            letter = char.ToUpperInvariant(letter);
            foreach (var dir in new[] { AppDir, IsWinPE ? WinpeRoot() : null })
                if (!string.IsNullOrEmpty(dir) && dir.Length > 1 && dir[1] == ':' && char.ToUpperInvariant(dir[0]) == letter) return true;
            return false;
        }

        /// <summary>Dossier à côté de l'exe (clé USB) si possible, sinon dans le profil ou le dossier temporaire.</summary>
        public static string DataDir(string name)
        {
            foreach (var root in new[]
                     {
                         IsWinPE ? WinpeRoot() : null,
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

        // ---------- Numéro de volume (une clé change de lettre d'un PC à l'autre) ----------

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetVolumeInformation(string root, StringBuilder name, int nameSize, out uint serial, out uint maxLen, out uint flags, StringBuilder fs, int fsSize);

        /// <summary>Numéro de série du volume (« 1A2B3C4D »), vide si illisible. Reste le même d'un PC à l'autre.</summary>
        public static string VolumeSerial(string path)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(path));
                return GetVolumeInformation(root, null, 0, out var serial, out _, out _, null, 0) ? serial.ToString("X8") : "";
            }
            catch { return ""; }
        }

        /// <summary>Retrouve un volume par son numéro de série (« F:\ »), ou null.</summary>
        public static string FindVolume(string serial)
        {
            if (string.IsNullOrEmpty(serial)) return null;
            try { return DriveInfo.GetDrives().Where(Ready).Select(d => d.Name).FirstOrDefault(r => VolumeSerial(r) == serial); }
            catch { return null; }
        }
    }
}

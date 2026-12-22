using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Rsolve.Core
{
    /// <summary>
    /// Vrais emplacements du Bureau, des Documents, des Images… d'un compte. Beaucoup de gens les ont déplacés sur un
    /// deuxième disque (D:\Documents) ou dans OneDrive : regarder seulement dans Users\nom\Documents, c'est revenir avec
    /// une sauvegarde vide. L'emplacement est lu dans le registre du compte, même depuis WinPE.
    /// </summary>
    public static class KnownFolders
    {
        /// <summary>Nom de la valeur du registre → dossier d'origine dans le profil.</summary>
        static readonly Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Desktop", "Desktop" }, { "Personal", "Documents" }, { "My Pictures", "Pictures" }, { "My Music", "Music" },
            { "My Video", "Videos" }, { "{374DE290-123F-4565-9164-39C4925E467B}", "Downloads" },
        };
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";

        /// <summary>« Documents » → « D:\Docs » pour un compte (root : lecteur de son Windows, « C:\ »). Seulement les dossiers trouvés dans le registre.</summary>
        public static Dictionary<string, string> Of(string root, string user)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var profile = Path.Combine(root, "Users", user);
            try
            {
                foreach (var kv in ReadHive(profile))
                    if (Values.TryGetValue(kv.Key, out var rel))
                    {
                        var path = Resolve(kv.Value, profile, root);
                        if (path != null) result[rel] = path;
                    }
            }
            catch { }
            return result;
        }

        /// <summary>
        /// « %USERPROFILE%\Documents » ou « D:\Docs » → chemin utilisable ici. Depuis WinPE les lettres ne sont pas les mêmes
        /// que sous Windows : on cherche alors le même dossier sur les autres disques. Null si introuvable.
        /// </summary>
        public static string Resolve(string value, string profile, string root)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var v = value.Trim();
            foreach (var name in new[] { "%USERPROFILE%", "%HOMEDRIVE%%HOMEPATH%" })
                if (v.StartsWith(name, StringComparison.OrdinalIgnoreCase)) return Path.Combine(profile, v.Substring(name.Length).TrimStart('\\'));
            if (v.IndexOf('%') >= 0 || v.Length < 3 || v[1] != ':') return null;   // réseau, variable inconnue
            // Chemin absolu vers le profil lui-même (« C:\Users\nom\Documents »)
            var tail = v.Substring(3);
            var usersTail = Path.Combine("Users", Path.GetFileName(profile.TrimEnd('\\', '/')));
            if (tail.StartsWith(usersTail + "\\", StringComparison.OrdinalIgnoreCase)) return Path.Combine(root, tail);
            if (!Env.IsWinPE) return Directory.Exists(v) ? v : null;
            foreach (var d in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed || x.DriveType == DriveType.Removable))
            {
                try { if (d.IsReady && !Env.IsOwnDrive(d.Name[0])) { var p = Path.Combine(d.Name, tail); if (Directory.Exists(p)) return p; } } catch { }
            }
            return null;
        }

        static Dictionary<string, string> ReadHive(string profile)
        {
            // Session ouverte : son registre est déjà chargé
            var sid = SidOf(profile);
            if (sid != null)
                using (var k = Registry.Users.OpenSubKey(sid + "\\" + Key))
                    if (k != null) return Read(k);

            // Sinon on lit une COPIE du fichier : ouvrir l'original le modifierait
            var hive = Path.Combine(profile, "NTUSER.DAT");
            if (!File.Exists(hive)) return new Dictionary<string, string>();
            var dir = RsolvePilotes.Infra.SecureTemp.NewDirectory("rsolve-hive");
            var name = "RSOLVE_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var reg = Runner.Sys("reg.exe");
            var loaded = false;
            try
            {
                var copy = Path.Combine(dir, "NTUSER.DAT");
                File.Copy(hive, copy);
                File.SetAttributes(copy, FileAttributes.Normal);
                Runner.Capture(reg, "load HKLM\\" + name + " \"" + copy + "\"", 30000);
                using (var k = Registry.LocalMachine.OpenSubKey(name + "\\" + Key))
                {
                    loaded = k != null;
                    return k != null ? Read(k) : new Dictionary<string, string>();
                }
            }
            finally
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Runner.Capture(reg, "unload HKLM\\" + name, 30000);
                _ = loaded;
                RsolvePilotes.Infra.SecureTemp.Delete(dir);
            }
        }

        static Dictionary<string, string> Read(RegistryKey k)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in k.GetValueNames())
                if (k.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string s) d[n] = s;
            return d;
        }

        static string SidOf(string profile)
        {
            if (Env.IsWinPE) return null;
            try
            {
                using (var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"))
                    foreach (var sid in list?.GetSubKeyNames() ?? new string[0])
                        using (var k = list.OpenSubKey(sid))
                        {
                            var dir = Environment.ExpandEnvironmentVariables(k?.GetValue("ProfileImagePath") as string ?? "");
                            if (string.Equals(dir.TrimEnd('\\'), profile.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return sid;
                        }
            }
            catch { }
            return null;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using Microsoft.Win32;

namespace Rsolve.Core
{
    /// <summary>Accès simple à WMI.</summary>
    public static class Wmi
    {
        public static List<ManagementBaseObject> Query(string query, string scope = @"root\cimv2")
        {
            using (var searcher = new ManagementObjectSearcher(scope, query))
                return searcher.Get().Cast<ManagementBaseObject>().ToList();
        }

        public static string Str(ManagementBaseObject o, string prop)
        {
            try { return o[prop]?.ToString()?.Trim() ?? ""; } catch { return ""; }
        }

        public static object Raw(ManagementBaseObject o, string prop)
        {
            try { return o[prop]; } catch { return null; }
        }

        public static long? Long(ManagementBaseObject o, string prop)
        {
            var v = Raw(o, prop);
            if (v == null) return null;
            try { return Convert.ToInt64(v); } catch { return null; }
        }
    }

    public static class Fmt
    {
        static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        /// <summary>Taille en unités décimales (comme les fabricants de disques : 1 To = 10^12 octets).</summary>
        public static string Size(long bytes, bool decimalUnits = true)
        {
            if (bytes <= 0) return "0";
            string[] u = { "o", "Ko", "Mo", "Go", "To", "Po" };
            double k = decimalUnits ? 1000 : 1024, v = bytes;
            int i = 0;
            while (v >= k && i < u.Length - 1) { v /= k; i++; }
            return v.ToString(v >= 100 || i == 0 ? "0" : "0.#", Fr) + " " + u[i];
        }

        public static string Num(long n) => n.ToString("#,0", Fr);

        public static string Hours(long hours)
        {
            if (hours < 48) return Num(hours) + " h";
            var days = hours / 24.0;
            if (days < 365) return Num(hours) + " h (" + ((int)days) + " jours)";
            return Num(hours) + " h (" + (days / 365).ToString("0.#", Fr) + " ans)";
        }
    }

    public static class Env
    {
        /// <summary>Vrai quand l'appli tourne dans WinPE.</summary>
        public static bool IsWinPE
        {
            get
            {
                try
                {
                    using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\MiniNT"))
                        return k != null;
                }
                catch { return false; }
            }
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

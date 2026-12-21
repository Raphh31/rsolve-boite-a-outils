using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.UI;
using RsolvePilotes.Infra;

namespace Rsolve.Modules
{
    /// <summary>Réglages du rapport : coordonnées du technicien (en bas du rapport) et version PDF.</summary>
    public static class ReportSettings
    {
        static string FilePath => Path.Combine(Env.DataDir("Config"), "rapport.txt");
        static Dictionary<string, string> _values;

        static Dictionary<string, string> Values
        {
            get
            {
                if (_values != null) return _values;
                try { _values = File.Exists(FilePath) ? ClientRules.ParseKeyValues(File.ReadAllLines(FilePath, Encoding.UTF8)) : null; } catch { }
                return _values ?? (_values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
            }
        }

        static string Get(string key) => Values.TryGetValue(key, out var v) ? v : "";

        static void Set(string key, string value)
        {
            Values[key] = value ?? "";
            try { File.WriteAllLines(FilePath, Values.Select(kv => ClientRules.KeyValue(kv.Key, kv.Value)), new UTF8Encoding(false)); } catch { }
        }

        public static bool Pdf { get => Get("PDF") == "oui"; set => Set("PDF", value ? "oui" : "non"); }

        /// <summary>« Raphaël · 06 12 34 56 78 · contact@… », vide si rien n'a été rempli.</summary>
        public static string ContactLine()
            => string.Join(" · ", new[] { Get("Nom"), Get("Telephone"), Get("Mail") }.Where(x => x.Trim().Length > 0));

        public static void Edit(IWin32Window owner)
        {
            var r = Dialogs.Fields(owner, "Tes coordonnées", "Ajoutées en bas de chaque rapport, pour que le client sache qui rappeler. Laisse vide ce que tu ne veux pas afficher.",
                ("Nom ou entreprise", Get("Nom")), ("Téléphone", Get("Telephone")), ("E-mail", Get("Mail")));
            if (r == null) return;
            Set("Nom", r[0]); Set("Telephone", r[1]); Set("Mail", r[2]);
        }

        /// <summary>
        /// Rapport en PDF avec Edge (ou Chrome) sans fenêtre : même mise en page que l'impression. Null si ça n'a pas marché.
        /// Le navigateur utilise un profil temporaire vide et n'ouvre que ce fichier local.
        /// </summary>
        public static string ToPdf(string html)
        {
            var browser = Browser();
            if (browser == null) return null;
            var pdf = Path.ChangeExtension(html, ".pdf");
            string profile = null;
            try
            {
                profile = SecureTemp.NewDirectory("pdf");
                try { File.Delete(pdf); } catch { }
                var args = "--headless --disable-gpu --no-first-run --disable-extensions --no-pdf-header-footer --user-data-dir=\"" + profile + "\" --print-to-pdf=\"" + pdf + "\" \"" + new Uri(html).AbsoluteUri + "\"";
                using (var p = Process.Start(new ProcessStartInfo(browser, args) { UseShellExecute = false, CreateNoWindow = true }))
                    if (!p.WaitForExit(40000)) { try { p.Kill(); } catch { } }
                // Edge peut rendre la main avant d'avoir fini d'écrire
                for (int i = 0; i < 20 && !(File.Exists(pdf) && new FileInfo(pdf).Length > 0); i++) System.Threading.Thread.Sleep(250);
                return File.Exists(pdf) && new FileInfo(pdf).Length > 0 ? pdf : null;
            }
            catch { return null; }
            finally { try { if (profile != null) Directory.Delete(profile, true); } catch { } }
        }

        static string Browser()
        {
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
                foreach (var exe in new[] { @"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe" })
                {
                    var f = string.IsNullOrEmpty(root) ? null : Path.Combine(root, exe);
                    if (f != null && File.Exists(f)) return f;
                }
            return null;
        }
    }
}

using System;
using Microsoft.Win32;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.Disks;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>Libère de la place : fichiers temporaires, caches, corbeille, ancienne version de Windows.</summary>
    public class CleanupModule : ModuleView
    {
        class Target
        {
            public string Name;
            public string Hint;
            public Func<long> Measure;
            public Func<long> Clean;
            public bool DefaultOn = true;
            public string Confirm;
            public CheckBox Box;
            public Label Size;
            public long Bytes;
        }

        readonly ScrollPage _page = new ScrollPage();
        readonly List<Target> _targets = new List<Target>();
        readonly Label _total = Ui.Label("Calcul en cours…", Theme.H2, Theme.Accent);
        readonly RButton _clean = new RButton("Nettoyer la sélection", true);
        readonly RButton _rescan = new RButton("Recalculer");
        readonly TextBox _console = Ui.Console();

        public override string Title => "Nettoyage";
        public override bool WorksInWinPE => false;

        static string Win => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static string ProgData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        static string SysDrive => Path.GetPathRoot(Win);

        public CleanupModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Nettoyage", Theme.H1));
            _page.Add(Ui.Muted("Supprime ce qui ne sert plus. Les fichiers en cours d'utilisation sont simplement ignorés."));

            _targets.AddRange(BuildTargets());

            foreach (var t in _targets)
            {
                var card = new Card { Padding = new Padding(14, 8, 14, 8) };
                t.Box = Ui.Check(t.Name, t.DefaultOn);
                t.Box.Font = Theme.Bold;
                t.Box.CheckedChanged += (s, e) => UpdateTotal();
                t.Size = Ui.Label("…", Theme.Body, Theme.Muted);
                card.Controls.Add(Ui.Row(t.Box, t.Size));
                card.Controls.Add(Ui.Muted(t.Hint));
                _page.Add(card);
            }

            var dism = new Card("Nettoyage des composants Windows",
                "Supprime les anciennes versions des composants remplacés par les mises à jour (DISM). Peut libérer plusieurs Go, prend quelques minutes.");
            var dismBtn = new RButton("Lancer le nettoyage des composants");
            dismBtn.Click += async (s, e) =>
            {
                dismBtn.Enabled = false;
                _console.Clear();
                int code;
                using (Operations.Begin("Nettoyage des composants Windows"))
                    code = await Runner.RunAsync(Runner.Sys("dism.exe"), "/Online /Cleanup-Image /StartComponentCleanup", l => Safe(() => _console.AppendText(l + Environment.NewLine)));
                Safe(() => { _console.AppendText(code == 0 ? "Terminé." : "Terminé (code " + code + ")."); dismBtn.Enabled = true; });
            };
            dism.Controls.Add(Ui.Row(dismBtn));
            _page.Add(dism);

            var bottom = new Card();
            bottom.Controls.Add(_total);
            bottom.Controls.Add(Ui.Row(_clean, _rescan));
            bottom.Controls.Add(_console);
            _page.Add(bottom);

            _clean.Click += async (s, e) => await CleanAsync();
            _rescan.Click += async (s, e) => await MeasureAsync();
        }

        /// <summary>Ce que le module sait nettoyer (les cases cochées par défaut sont sans risque).</summary>
        static List<Target> BuildTargets()
        {
            var list = new List<Target>();
            // Dossier temporaire : on garde les fichiers récents et les dossiers de travail de la boîte à outils
            void Add(string name, string hint, string dir, bool temp = false)
                => list.Add(new Target { Name = name, Hint = hint, Measure = () => DirSize(dir, temp), Clean = () => EmptyDir(dir, temp) });

            Add("Fichiers temporaires de l'utilisateur", "Dossier TEMP de ta session. Les fichiers de moins de 24 h sont gardés (installation en cours).", Path.GetTempPath(), true);
            Add("Fichiers temporaires de Windows", "Dossier Windows\\Temp. Les fichiers de moins de 24 h sont gardés (installation en cours).", Path.Combine(Win, "Temp"), true);
            Add("Cache de Windows Update", "Mises à jour déjà installées, téléchargées en double.", Path.Combine(Win, "SoftwareDistribution", "Download"));
            Add("Rapports d'erreurs Windows", "Rapports de plantage déjà envoyés ou inutiles.", Path.Combine(ProgData, "Microsoft", "Windows", "WER"));
            Add("Optimisation de la distribution", "Morceaux de mises à jour partagés avec d'autres PC.", Path.Combine(Win, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache"));
            list.Add(new Target
            {
                Name = "Miniatures des images",
                Hint = "Aperçus d'images de l'Explorateur, recréés automatiquement.",
                Measure = () => Files(Path.Combine(Local, "Microsoft", "Windows", "Explorer"), "thumbcache_*.db").Sum(f => SafeLen(f)),
                Clean = () => DeleteFiles(Files(Path.Combine(Local, "Microsoft", "Windows", "Explorer"), "thumbcache_*.db")),
            });
            list.Add(new Target
            {
                Name = "Corbeille",
                Hint = "Fichiers supprimés de tous les disques.",
                Measure = RecycleBinSize,
                Clean = EmptyRecycleBin,
                DefaultOn = false,
            });
            list.Add(new Target
            {
                Name = "Ancienne installation de Windows (Windows.old)",
                Hint = "Copie de l'ancien Windows après une mise à jour majeure. La supprimer empêche de revenir en arrière.",
                Measure = () => DirSize(Path.Combine(SysDrive, "Windows.old")),
                Clean = DeleteWindowsOld,
                DefaultOn = false,
                Confirm = "Supprimer Windows.old ? Tu ne pourras plus revenir à la version précédente de Windows.",
            });
            return list;
        }

        /// <summary>
        /// Nettoyage sans risque pour les scénarios : uniquement ce qui est coché par défaut et ne demande pas de
        /// confirmation (ni corbeille, ni Windows.old). Retourne la place libérée.
        /// </summary>
        public static long QuickClean(Action<string> log)
        {
            long freed = 0;
            var done = new List<string>();
            foreach (var t in BuildTargets().Where(x => x.DefaultOn && x.Confirm == null))
            {
                long f = 0;
                try { f = t.Clean(); } catch { }
                freed += f;
                done.Add(t.Name.ToLowerInvariant());
                log?.Invoke(t.Name + " : " + Fmt.Size(f, false) + " libérés");
            }
            if (freed > 0) InterventionLog.Add("Nettoyage", HealthLevel.Good, Fmt.Size(freed, false) + " libérés (" + string.Join(", ", done) + ").");
            return freed;
        }

        /// <summary>Faut-il garder ce fichier d'un dossier temporaire ? (moins de 24 h : peut servir à une installation en cours)</summary>
        static bool KeepTemp(string file)
        {
            try { return !SafetyRules.IsOldEnough(File.GetLastWriteTimeUtc(file), DateTime.UtcNow); }
            catch { return true; }
        }

        public override async void OnFirstShow() => await MeasureAsync();

        async Task MeasureAsync()
        {
            _clean.Enabled = false;
            _total.Text = "Calcul en cours…";
            foreach (var t in _targets)
            {
                var target = t;
                target.Bytes = await Task.Run(() => { try { return target.Measure(); } catch { return 0L; } });
                target.Size.Text = Fmt.Size(target.Bytes, false);
            }
            UpdateTotal();
            _clean.Enabled = true;
        }

        void UpdateTotal()
        {
            var sum = _targets.Where(t => t.Box.Checked).Sum(t => t.Bytes);
            _total.Text = Fmt.Size(sum, false) + " à libérer";
        }

        async Task CleanAsync()
        {
            var selected = _targets.Where(t => t.Box.Checked).ToList();
            if (selected.Count == 0) return;
            foreach (var t in selected.Where(x => x.Confirm != null))
                if (DarkMessageBox.Show(FindForm(), t.Confirm, "Rsolve", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) t.Box.Checked = false;
            selected = _targets.Where(t => t.Box.Checked).ToList();

            _clean.Enabled = false;
            _console.Clear();
            long freed = 0;
            using (Operations.Begin("Nettoyage"))
            {
                foreach (var t in selected)
                {
                    var target = t;
                    var f = await Task.Run(() => { try { return target.Clean(); } catch { return 0L; } });
                    freed += f;
                    _console.AppendText(target.Name + " : " + Fmt.Size(f, false) + " libérés" + Environment.NewLine);
                }
            }
            _console.AppendText("Total : " + Fmt.Size(freed, false) + " libérés." + Environment.NewLine);
            if (freed > 0) InterventionLog.Add("Nettoyage", HealthLevel.Good, Fmt.Size(freed, false) + " libérés (" + string.Join(", ", selected.Select(x => x.Name.ToLowerInvariant())) + ").");
            await MeasureAsync();
        }

        // ---------- Fichiers ----------

        static long SafeLen(string f) { try { return new FileInfo(f).Length; } catch { return 0; } }

        static IEnumerable<string> Files(string dir, string pattern = "*")
        {
            try { return Directory.Exists(dir) ? Directory.GetFiles(dir, pattern) : new string[0]; }
            catch { return new string[0]; }
        }

        static bool IsLink(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
            catch { return true; } // dans le doute, on ne descend pas dedans
        }

        static long DirSize(string dir, bool temp = false)
        {
            if (!Directory.Exists(dir)) return 0;
            long total = 0;
            var stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                try { foreach (var f in Directory.GetFiles(d)) if (!temp || !KeepTemp(f)) total += SafeLen(f); } catch { }
                // Les liens (jonctions, liens symboliques) ne sont pas suivis : ils peuvent pointer n'importe où
                try
                {
                    foreach (var s in Directory.GetDirectories(d))
                        if (!IsLink(s) && !(temp && SafetyRules.IsOwnWorkFolder(Path.GetFileName(s)))) stack.Push(s);
                }
                catch { }
            }
            return total;
        }

        static long DeleteFiles(IEnumerable<string> files)
        {
            long freed = 0;
            foreach (var f in files)
            {
                try
                {
                    var len = SafeLen(f);
                    File.SetAttributes(f, FileAttributes.Normal);
                    File.Delete(f);
                    freed += len;
                }
                catch { }
            }
            return freed;
        }

        /// <summary>
        /// Vide un dossier sans supprimer le dossier lui-même.
        /// Sécurité : un lien (jonction) posé dans un dossier temporaire par un programme sans droits pourrait
        /// pointer vers des documents ou vers Windows. On supprime le lien lui-même sans jamais entrer dedans.
        /// </summary>
        static long EmptyDir(string dir, bool temp = false)
        {
            if (!Directory.Exists(dir) || IsLink(dir)) return 0;
            // Jamais la racine d'un disque ni le dossier Windows lui-même
            var full = Path.GetFullPath(dir).TrimEnd('\\');
            if (full.Length <= 3 || string.Equals(full, Win.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return 0;
            long freed = DeleteFiles(Files(dir).Where(f => !temp || !KeepTemp(f)));
            string[] subs;
            try { subs = Directory.GetDirectories(dir); } catch { return freed; }
            foreach (var sub in subs)
            {
                if (IsLink(sub))
                {
                    try { Directory.Delete(sub, false); } catch { }   // retire le lien, pas sa cible
                    continue;
                }
                if (temp && SafetyRules.IsOwnWorkFolder(Path.GetFileName(sub))) continue;   // travail en cours de la boîte à outils
                freed += EmptyDir(sub, temp);
                try { Directory.Delete(sub, false); } catch { }
            }
            return freed;
        }

        /// <summary>
        /// Windows.old : on passe par le Nettoyage de disque de Windows (« Installations précédentes »),
        /// qui gère lui-même les droits et les liens. Bien plus sûr qu'une suppression forcée.
        /// </summary>
        static long DeleteWindowsOld()
        {
            var dir = Path.Combine(SysDrive, "Windows.old");
            if (!Directory.Exists(dir)) return 0;
            var before = DirSize(dir);
            const string Caches = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches";
            const string Flag = "StateFlags4242";
            var keys = new[] { "Previous Installations", "Temporary Setup Files" };
            try
            {
                foreach (var k in keys)
                    using (var key = Registry.LocalMachine.OpenSubKey(Caches + "\\" + k, true))
                        key?.SetValue(Flag, 2, RegistryValueKind.DWord);
                Runner.Capture(Runner.Sys("cleanmgr.exe"), "/sagerun:4242", 3600000);
            }
            finally
            {
                foreach (var k in keys)
                    try { using (var key = Registry.LocalMachine.OpenSubKey(Caches + "\\" + k, true)) key?.DeleteValue(Flag, false); } catch { }
            }
            return Math.Max(0, before - DirSize(dir));
        }

        // ---------- Corbeille ----------

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBin(string root, ref SHQUERYRBINFO info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);

        static long RecycleBinSize()
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO)) };
            return SHQueryRecycleBin(null, ref info) == 0 ? info.i64Size : 0;
        }

        static long EmptyRecycleBin()
        {
            var size = RecycleBinSize();
            // 1 = sans confirmation, 2 = sans barre de progression, 4 = sans son
            SHEmptyRecycleBin(IntPtr.Zero, null, 7);
            return size;
        }
    }
}

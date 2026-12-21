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
        readonly LogBox _console = Ui.Console();

        public override string Title => "Nettoyage";
        public override bool WorksInWinPE => false;

        static string Win => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        static string Local => DesktopUser.Local;
        static string ProgData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        static string SysDrive => Path.GetPathRoot(Win);

        public CleanupModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Nettoyage", Theme.H1));
            _page.Add(Ui.Muted("Supprime ce qui ne sert plus. Les fichiers en cours d'utilisation sont simplement ignorés."));

            _targets.AddRange(BuildTargets());

            // Tout dans une seule carte, une ligne par élément : on voit le total et le bouton sans faire défiler
            var list = new Card("À supprimer", DesktopUser.IsOther ? "Session de " + DesktopUser.Name + " (l'appli tourne avec un autre compte administrateur)." : null);
            foreach (var t in _targets)
            {
                t.Box = Ui.Check(t.Name, t.DefaultOn);
                t.Box.CheckedChanged += (s, e) => UpdateTotal();
                t.Size = Ui.Label("…", Theme.Bold, Theme.Accent);
                _tips.SetToolTip(t.Box, t.Hint);
                list.Controls.Add(Ui.Row(t.Box, t.Size));
                var hint = Ui.Muted(t.Hint);
                hint.Margin = new Padding(22, 0, 0, 4);
                list.Controls.Add(hint);
            }
            list.Controls.Add(_total);
            list.Controls.Add(Ui.Row(_clean, _rescan));
            list.Controls.Add(_console);
            _page.Add(list);

            var dism = new Card("Nettoyage des composants Windows",
                "Supprime les anciennes versions des composants remplacés par les mises à jour (DISM). Peut libérer plusieurs Go, prend quelques minutes.");
            var dismBtn = new RButton("Lancer le nettoyage des composants");
            var dismLog = Ui.Console();
            dismBtn.Click += async (s, e) =>
            {
                dismBtn.Enabled = false;
                dismLog.Clear();
                long before = FreeOnSystem();
                int code;
                using (Operations.Begin("Nettoyage des composants Windows"))
                    code = await Runner.RunAsync(Runner.Sys("dism.exe"), "/Online /Cleanup-Image /StartComponentCleanup", dismLog.Line);
                var gain = Math.Max(0, FreeOnSystem() - before);
                dismLog.Line(code == 0 || code == 3010 ? "Terminé : " + Fmt.Size(gain, false) + " libérés." : "Terminé avec une erreur (code " + code + ").");
                if (code == 0 || code == 3010) InterventionLog.Add("Nettoyage", HealthLevel.Good, "Anciens composants de Windows retirés (" + Fmt.Size(gain, false) + " libérés).");
                dismBtn.Enabled = true;
            };
            dism.Controls.Add(Ui.Row(dismBtn));
            dism.Controls.Add(dismLog);
            _page.Add(dism);

            _page.Add(SpaceCard());

            _clean.Click += async (s, e) => await CleanAsync();
            _rescan.Click += async (s, e) => await MeasureAsync();
        }

        readonly ToolTip _tips = Ui.Tips();

        static long FreeOnSystem() { try { return new DriveInfo(SysDrive).AvailableFreeSpace; } catch { return 0; } }

        // ---------- Ce qui prend de la place ----------

        readonly DarkGrid _space = (DarkGrid)Ui.Grid();
        readonly Label _spaceState = Ui.Muted("Montre les plus gros dossiers et fichiers d'un disque. Rien n'est supprimé d'ici : double-clic pour entrer dans un dossier, ou l'ouvrir dans l'Explorateur.");
        System.Threading.CancellationTokenSource _spaceCts;
        SpaceScanner.Node _spaceAt, _spaceRoot;

        Card SpaceCard()
        {
            var c = new Card("Ce qui prend de la place");
            c.Controls.Add(_spaceState);
            var drive = new DarkCombo { Width = 200 };
            var go = new RButton("Analyser", true);
            var up = new RButton("Remonter") { Enabled = false };
            var big = new RButton("Plus gros fichiers") { Enabled = false };
            var open = new RButton("Ouvrir dans l'Explorateur") { Enabled = false };
            foreach (var d in DriveInfo.GetDrives().Where(x => x.IsReady && (x.DriveType == DriveType.Fixed || x.DriveType == DriveType.Removable)))
                drive.Items.Add(d.Name.TrimEnd('\\') + "  (" + Fmt.Size(d.TotalSize - d.TotalFreeSpace) + " utilisés)");
            if (drive.Items.Count > 0) drive.SelectedIndex = 0;
            c.Controls.Add(Ui.Row(drive, go, up, big, open));
            _space.Columns.Add("name", "Nom");
            _space.Columns.Add("size", "Taille");
            _space.Columns.Add("part", "Part");
            _space.Columns.Add("info", "À savoir");
            _space.Columns[0].FillWeight = 190; _space.Columns[1].FillWeight = 60; _space.Columns[2].FillWeight = 45; _space.Columns[3].FillWeight = 200;
            _space.Height = 380;
            _space.Visible = false;
            c.Controls.Add(_space);

            void Fill(SpaceScanner.Node at)
            {
                _spaceAt = at;
                _space.Rows.Clear();
                foreach (var x in at.Folders.Select(f => (name: f.Name, size: f.Size, node: f, path: (string)null, denied: f.Denied))
                             .Concat(at.BigFiles.Select(f => (name: f.Key, size: f.Value, node: (SpaceScanner.Node)null, path: Path.Combine(at.FullPath, f.Key), denied: false)))
                             .OrderByDescending(x => x.size).Take(200))
                    AddRow(x.node != null ? "📁  " + x.name : x.name, x.size, at.Size, x.denied ? "Accès refusé : taille inconnue" : SpaceScanner.Explain(x.name), (object)x.node ?? x.path);
                if (at.SmallFiles > 0) AddRow("(petits fichiers)", at.SmallFiles, at.Size, "Moins de 20 Mo chacun", null);
                _spaceState.Text = at.FullPath + " : " + Fmt.Size(at.Size, false) + " dans " + Fmt.Num(at.Files) + " fichiers";
                up.Enabled = at.Parent != null;
                big.Enabled = open.Enabled = true;
            }
            void AddRow(string name, long size, long total, string info, object tag)
            {
                var i = _space.Rows.Add(name, Fmt.Size(size, false), total > 0 ? (100.0 * size / total).ToString("0") + " %" : "", info);
                _space.Rows[i].Tag = tag;
                _space.Rows[i].Cells[1].Tag = size;
                _space.Rows[i].Cells[2].Tag = size;
            }

            go.Click += async (s, e) =>
            {
                if (_spaceCts != null) { _spaceCts.Cancel(); return; }
                if (drive.SelectedItem == null) return;
                var root = ((string)drive.SelectedItem).Substring(0, 2) + "\\";
                _spaceCts = new System.Threading.CancellationTokenSource();
                go.Text = "Arrêter";
                try
                {
                    var ct = _spaceCts.Token;
                    _spaceRoot = await Task.Run(() => SpaceScanner.Scan(root, (n, bytes, dir) => Safe(() => _spaceState.Text = Fmt.Num(n) + " dossiers lus, " + Fmt.Size(bytes, false) + "…"), ct));
                    _space.Visible = true;
                    Fill(_spaceRoot);
                }
                catch (OperationCanceledException) { _spaceState.Text = "Analyse arrêtée."; }
                catch (Exception ex) { _spaceState.Text = "Analyse impossible : " + ex.Message; }
                finally { _spaceCts.Dispose(); _spaceCts = null; go.Text = "Analyser"; }
            };
            up.Click += (s, e) => { if (_spaceAt?.Parent != null) Fill(_spaceAt.Parent); };
            big.Click += (s, e) =>
            {
                if (_spaceRoot == null) return;
                _space.Rows.Clear();
                foreach (var f in SpaceScanner.Biggest(_spaceRoot, 60)) AddRow(f.Key, f.Value, _spaceRoot.Size, SpaceScanner.Explain(Path.GetFileName(f.Key)), f.Key);
                _spaceState.Text = "Les plus gros fichiers de " + _spaceRoot.Name;
                up.Enabled = false;
            };
            open.Click += (s, e) =>
            {
                var tag = _space.CurrentRow?.Tag;
                if (tag is SpaceScanner.Node n) Runner.Open("explorer.exe", "\"" + n.FullPath + "\"");
                else if (tag is string file) Runner.Open("explorer.exe", "/select,\"" + file + "\"");
                else if (_spaceAt != null) Runner.Open("explorer.exe", "\"" + _spaceAt.FullPath + "\"");
            };
            _space.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0 && _space.Rows[e.RowIndex].Tag is SpaceScanner.Node n) Fill(n); };
            Disposed += (s, e) => _spaceCts?.Cancel();
            return c;
        }

        /// <summary>Ce que le module sait nettoyer (les cases cochées par défaut sont sans risque).</summary>
        static List<Target> BuildTargets()
        {
            var list = new List<Target>();
            // Dossier temporaire : on garde les fichiers récents et les dossiers de travail de la boîte à outils
            void Add(string name, string hint, string dir, bool temp = false)
                => list.Add(new Target { Name = name, Hint = hint, Measure = () => DirSize(dir, temp), Clean = () => EmptyDir(dir, temp) });

            Add("Fichiers temporaires de l'utilisateur", "Dossier TEMP de la session. Les fichiers de moins de 24 h sont gardés (installation en cours).", DesktopUser.Temp, true);
            Add("Fichiers temporaires de Windows", "Dossier Windows\\Temp. Les fichiers de moins de 24 h sont gardés (installation en cours).", Path.Combine(Win, "Temp"), true);
            // Mise à jour en attente de redémarrage : son contenu sert encore, il ne faut pas y toucher
            var wuCache = Path.Combine(Win, "SoftwareDistribution", "Download");
            list.Add(new Target
            {
                Name = "Cache de Windows Update",
                Hint = "Mises à jour déjà installées, téléchargées en double. Gardé si une mise à jour attend un redémarrage.",
                Measure = () => PcChecks.IsRebootPending() ? 0 : DirSize(wuCache),
                Clean = () => PcChecks.IsRebootPending() ? 0 : EmptyDir(wuCache),
            });
            list.Add(new Target
            {
                Name = "Restes d'une réinitialisation de Windows Update",
                Hint = "Anciens dossiers mis de côté par « Réinitialiser Windows Update » (SoftwareDistribution.old, catroot2.old).",
                Measure = () => OldUpdateFolders().Sum(d => DirSize(d)),
                Clean = () => OldUpdateFolders().Sum(d => { var f = EmptyDir(d); try { Directory.Delete(d, false); } catch { } return f; }),
            });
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
                Name = "Cache des navigateurs",
                Hint = "Images et pages gardées par Chrome, Edge et Firefox. Mots de passe, historique et connexions ne sont pas touchés. Ferme les navigateurs avant.",
                Measure = () => BrowserCaches().Sum(d => DirSize(d)),
                Clean = () => BrowserCaches().Sum(d => EmptyDir(d)),
                DefaultOn = false,
            });
            list.Add(new Target
            {
                Name = "Restes d'installation de pilotes graphiques",
                Hint = "Dossiers C:\\NVIDIA et C:\\AMD laissés par les installateurs. Les pilotes installés ne sont pas touchés.",
                Measure = () => DriverLeftovers().Sum(d => DirSize(d)),
                Clean = () => DriverLeftovers().Sum(d => EmptyDir(d)),
                DefaultOn = false,
            });
            list.Add(new Target
            {
                Name = "Copie de la mémoire du dernier écran bleu",
                Hint = "MEMORY.DMP, souvent plusieurs Go. À garder tant que tu cherches la cause d'un plantage (module Plantages).",
                Measure = () => SafeLen(Path.Combine(Win, "MEMORY.DMP")),
                Clean = () => DeleteFiles(new[] { Path.Combine(Win, "MEMORY.DMP") }),
                DefaultOn = false,
            });
            list.Add(new Target
            {
                Name = "Corbeille",
                Hint = "Fichiers supprimés de tous les disques.",
                Measure = RecycleBinSize,
                Clean = EmptyRecycleBin,
                DefaultOn = false,
                Confirm = "Vider la corbeille ? Beaucoup de gens s'en servent de rangement : demande d'abord au client.",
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

        static IEnumerable<string> OldUpdateFolders()
        {
            foreach (var (parent, name) in new[] { (Win, "SoftwareDistribution.old-*"), (Path.Combine(Win, "System32"), "catroot2.old-*") })
            {
                string[] found;
                try { found = Directory.GetDirectories(parent, name); } catch { continue; }
                foreach (var d in found) yield return d;
            }
        }

        static IEnumerable<string> DriverLeftovers()
            => new[] { "NVIDIA", "AMD" }.Select(n => Path.Combine(SysDrive, n)).Where(d => Directory.Exists(d) && !IsLink(d));

        static IEnumerable<string> BrowserCaches()
        {
            var roots = new[] { Path.Combine(Local, "Google", "Chrome", "User Data"), Path.Combine(Local, "Microsoft", "Edge", "User Data"), Path.Combine(Local, "BraveSoftware", "Brave-Browser", "User Data") };
            foreach (var root in roots)
                foreach (var profile in Dirs(root))
                    foreach (var name in new[] { "Cache", "Code Cache", "GPUCache" })
                        if (Directory.Exists(Path.Combine(profile, name))) yield return Path.Combine(profile, name);
            foreach (var profile in Dirs(Path.Combine(Local, "Mozilla", "Firefox", "Profiles")))
                if (Directory.Exists(Path.Combine(profile, "cache2"))) yield return Path.Combine(profile, "cache2");
        }

        static string[] Dirs(string dir)
        {
            try { return Directory.Exists(dir) ? Directory.GetDirectories(dir).Where(d => !IsLink(d)).ToArray() : new string[0]; }
            catch { return new string[0]; }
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
            await Task.WhenAll(_targets.Select(async target =>
            {
                target.Bytes = await Task.Run(() => { try { return target.Measure(); } catch { return 0L; } });
                target.Size.Text = Fmt.Size(target.Bytes, false);
            }));
            UpdateTotal();
            _clean.Enabled = true;
        }

        void UpdateTotal()
        {
            foreach (var t in _targets) t.Size.ForeColor = t.Bytes == 0 ? Theme.Muted : Theme.Accent;
            var sum = _targets.Where(t => t.Box.Checked).Sum(t => t.Bytes);
            _total.Text = Fmt.Size(sum, false) + " à libérer";
        }

        async Task CleanAsync()
        {
            var selected = _targets.Where(t => t.Box.Checked).ToList();
            if (selected.Count == 0) return;
            foreach (var t in selected.Where(x => x.Confirm != null))
                if (!Dialogs.Confirm(FindForm(), t.Confirm, true)) t.Box.Checked = false;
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
                    _console.Line(target.Name + " : " + Fmt.Size(f, false) + " libérés");
                }
            }
            _console.Line("Total : " + Fmt.Size(freed, false) + " libérés.");
            if (freed > 0) InterventionLog.Add("Nettoyage", HealthLevel.Good, Fmt.Size(freed, false) + " libérés (" + string.Join(", ", selected.Where(x => x.Bytes > 0).Select(x => x.Name.ToLowerInvariant())) + ").");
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
            // Dossier tenu ouvert pendant qu'on le vide : un programme sans droits ne peut pas le remplacer par un lien entre
            // le contrôle et la suppression (on effacerait alors autre chose, avec les droits administrateur)
            using (var hold = Hold(full))
                return hold == null || hold.IsInvalid ? 0 : EmptyHeld(dir, temp);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle h, int infoClass, out AttributeTag info, int size);

        [StructLayout(LayoutKind.Sequential)]
        struct AttributeTag { public uint Attributes; public uint Tag; }

        /// <summary>Ouvre le dossier lui-même (pas la cible d'un lien) sans autoriser son renommage ni sa suppression. Null si c'est un lien.</summary>
        static Microsoft.Win32.SafeHandles.SafeFileHandle Hold(string dir)
        {
            // FILE_LIST_DIRECTORY ; partage lecture + écriture ; OPEN_EXISTING ; BACKUP_SEMANTICS | OPEN_REPARSE_POINT
            var h = CreateFile(@"\\?\" + dir, 0x1, 0x3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
            if (h.IsInvalid) return h;
            if (GetFileInformationByHandleEx(h, 9, out var tag, Marshal.SizeOf(typeof(AttributeTag))) && (tag.Attributes & 0x400) == 0) return h;
            h.Dispose();
            return null;
        }

        static long EmptyHeld(string dir, bool temp)
        {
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

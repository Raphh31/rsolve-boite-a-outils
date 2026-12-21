using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;
using Rsolve.Core;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>Logiciels installés, avec repérage des logiciels souvent inutiles (préinstallés, essais).</summary>
    public class SoftwareModule : ModuleView
    {
        class App
        {
            public string Name, Publisher, Version, Uninstall, QuietUninstall;
            public long SizeKb;
            public DateTime? Installed;
            public bool Junk;
            public bool User;            // installé pour l'utilisateur seulement (registre qu'un programme sans droits peut écrire)
            public string Key;           // sous-clé du registre : a-t-elle disparu après la désinstallation ?
            public RegistryView View;
        }

        // Logiciels souvent préinstallés ou ajoutés en douce, rarement utiles
        static readonly string[] JunkWords =
        {
            "mcafee", "norton", "avast", "avg", "wildtangent", "candy crush", "booking.com", "expressvpn", "dropbox promotion",
            "wps office", "bytefence", "segurazo", "driver booster", "driverpack", "pc accelerate", "advanced systemcare",
            "reimage", "restoro", "opera gx", "iobit", "ccleaner", "web companion", "shield antivirus", "hp jumpstart",
            "hp wolf", "lenovo vantage", "dell supportassist", "acer care center", "asus giftbox", "mysearch", "conduit",
            "ask toolbar", "yahoo toolbar", "pc app store", "cyberlink power2go", "trial", "spigot", "onelaunch", "wave browser",
        };

        readonly ScrollPage _page = new ScrollPage();
        readonly DataGridView _grid = Ui.Grid();
        readonly TextBox _search = Ui.Input();
        readonly CheckBox _junkOnly = Ui.Check("Seulement les logiciels souvent inutiles");
        readonly Label _count = Ui.Muted("");
        List<App> _apps = new List<App>();

        public override string Title => "Logiciels";
        public override bool WorksInWinPE => false;

        public SoftwareModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Logiciels", Theme.H1));
            _page.Add(Ui.Muted("Tout ce qui est installé. Les lignes orange sont des logiciels souvent préinstallés ou ajoutés sans le vouloir : à vérifier avec le propriétaire avant de désinstaller."));

            var card = new Card();
            var uninstall = new RButton("Désinstaller", true);
            var refresh = new RButton("Actualiser");
            uninstall.Click += (s, e) => Uninstall();
            refresh.Click += (s, e) => Reload();
            _search.TextChanged += (s, e) => Fill();
            _junkOnly.CheckedChanged += (s, e) => Fill();
            card.Controls.Add(Ui.Row(Ui.Label("Rechercher", Theme.Body, Theme.Muted), _search, _junkOnly));
            card.Controls.Add(Ui.Row(uninstall, refresh));
            card.Controls.Add(_count);

            _grid.Columns.Add("name", "Logiciel");
            _grid.Columns.Add("pub", "Éditeur");
            _grid.Columns.Add("ver", "Version");
            _grid.Columns.Add("size", "Taille");
            _grid.Columns.Add("date", "Installé le");
            _grid.Columns[0].FillWeight = 220;
            _grid.Columns[1].FillWeight = 140;
            _grid.Columns[2].FillWeight = 80;
            _grid.Columns[3].FillWeight = 60;
            _grid.Columns[4].FillWeight = 70;
            card.Controls.Add(_grid);
            _page.Add(card);

            _page.Add(WingetCard());
            _page.Add(AppxCard());
        }

        // ---------- Installation et mise à jour via winget ----------

        public static readonly (string id, string name, bool on)[] Pack =
        {
            ("Google.Chrome", "Google Chrome", true),
            ("Mozilla.Firefox", "Firefox", false),
            ("7zip.7zip", "7-Zip", true),
            ("VideoLAN.VLC", "VLC", true),
            ("Adobe.Acrobat.Reader.64-bit", "Adobe Acrobat Reader", true),
            ("TheDocumentFoundation.LibreOffice", "LibreOffice", false),
            ("Notepad++.Notepad++", "Notepad++", false),
            ("Microsoft.VCRedist.2015+.x64", "Visual C++ (jeux et logiciels)", true),
            ("Microsoft.DotNet.DesktopRuntime.10", ".NET Desktop 10", false),
            ("Microsoft.PowerToys", "PowerToys", false),
            ("Discord.Discord", "Discord", false),
            ("Valve.Steam", "Steam", false),
            ("Zoom.Zoom", "Zoom", false),
            ("AnyDesk.AnyDesk", "AnyDesk (assistance à distance)", false),
            ("TeamViewer.TeamViewer", "TeamViewer", false),
            ("Malwarebytes.Malwarebytes", "Malwarebytes", false),
        };

        readonly LogBox _wingetLog = Ui.Console();
        readonly List<(string id, CheckBox box)> _packBoxes = new List<(string, CheckBox)>();

        Card WingetCard()
        {
            var c = new Card("Installer et mettre à jour (winget)",
                "Installe en silence les logiciels cochés, directement depuis les sites des éditeurs via le gestionnaire officiel de Windows. Idéal juste après une réinstallation.");
            var row = new FlowLayoutPanel { AutoSize = true, BackColor = System.Drawing.Color.Transparent, WrapContents = true };
            foreach (var p in Pack)
            {
                var b = Ui.Check(p.name, p.on);
                _packBoxes.Add((p.id, b));
                row.Controls.Add(b);
            }
            c.Controls.Add(row);
            var install = new RButton("Installer la sélection", true);
            var upgrade = new RButton("Mettre à jour tous les logiciels");
            var list = new RButton("Voir les mises à jour disponibles");
            install.Click += async (s, e) =>
            {
                var ids = _packBoxes.Where(x => x.box.Checked).Select(x => x.id).ToList();
                if (ids.Count == 0) return;
                install.Enabled = false;
                using (Operations.Begin("Installation de logiciels"))
                {
                    foreach (var id in ids)
                    {
                        WLog("— Installation de " + id);
                        await WingetInstall(id, WLog);
                    }
                }
                WLog("Installation terminée.");
                install.Enabled = true;
                Reload();
            };
            upgrade.Click += async (s, e) =>
            {
                upgrade.Enabled = false;
                using (Operations.Begin("Mise à jour des logiciels"))
                    await WingetUpgradeAll(WLog);
                WLog("Mises à jour terminées.");
                upgrade.Enabled = true;
                Reload();
            };
            list.Click += async (s, e) => await Winget("upgrade --accept-source-agreements --disable-interactivity");
            c.Controls.Add(Ui.Row(install, upgrade, list));
            c.Controls.Add(_wingetLog);
            return c;
        }

        void WLog(string s) => _wingetLog.Line(s);

        System.Threading.Tasks.Task<int> Winget(string args) => WingetAsync(args, WLog);

        /// <summary>Lance winget (voir Core/Winget.cs). Retourne 9009 s'il est absent.</summary>
        public static System.Threading.Tasks.Task<int> WingetAsync(string args, Action<string> log) => Rsolve.Core.Winget.RunAsync(args, log);

        /// <summary>Installe un logiciel du dépôt officiel winget, en silence.</summary>
        public static System.Threading.Tasks.Task<int> WingetInstall(string id, Action<string> log)
            // --source winget : dépôt officiel uniquement (sans le Microsoft Store, qui demande parfois une connexion)
            => WingetAsync("install --id " + id + " -e --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity", log);

        public static System.Threading.Tasks.Task<int> WingetUpgradeAll(Action<string> log)
            => WingetAsync("upgrade --all --silent --accept-package-agreements --accept-source-agreements --disable-interactivity", log);

        // ---------- Applis préinstallées (Microsoft Store) ----------

        public static readonly (string pattern, string name)[] Bloat =
        {
            ("king.com.*", "Jeux King (Candy Crush…)"),
            ("*Disney*", "Disney+"),
            ("*TikTok*", "TikTok"),
            ("*Facebook*", "Facebook"),
            ("*Instagram*", "Instagram"),
            ("SpotifyAB.SpotifyMusic", "Spotify (préinstallé)"),
            ("AmazonVideo.PrimeVideo", "Prime Video"),
            ("Microsoft.MicrosoftSolitaireCollection", "Solitaire (avec pubs)"),
            ("Microsoft.BingNews", "Actualités"),
            ("Microsoft.GetHelp", "Obtenir de l'aide"),
            ("Microsoft.Getstarted", "Astuces"),
            ("Microsoft.WindowsFeedbackHub", "Hub de commentaires"),
            ("Clipchamp.Clipchamp", "Clipchamp"),
            ("Microsoft.549981C3F5F10", "Cortana"),
            ("*McAfee*", "McAfee (Store)"),
            ("*Booking*", "Booking.com"),
        };

        readonly LogBox _appxLog = Ui.Console();

        Card AppxCard()
        {
            var c = new Card("Applis préinstallées inutiles",
                "Applis du Microsoft Store ajoutées d'office (jeux, réseaux sociaux, pubs). Retirées pour tous les comptes du PC et pour les futurs comptes ; elles se réinstallent depuis le Store si besoin.");
            var row = new FlowLayoutPanel { AutoSize = true, BackColor = System.Drawing.Color.Transparent, WrapContents = true };
            var boxes = new List<(string pattern, CheckBox box)>();
            foreach (var b in Bloat)
            {
                var cb = Ui.Check(b.name, true);
                boxes.Add((b.pattern, cb));
                row.Controls.Add(cb);
            }
            c.Controls.Add(row);
            var remove = new RButton("Retirer celles qui sont présentes", true);
            remove.Click += async (s, e) =>
            {
                var patterns = boxes.Where(x => x.box.Checked).Select(x => x.pattern).ToList();
                if (patterns.Count == 0) return;
                if (!Dialogs.Confirm(FindForm(), "Retirer les applis cochées qui sont installées ?")) return;
                remove.Enabled = false;
                await RemoveAppxAsync(patterns, l => _appxLog.Line(l));
                remove.Enabled = true;
            };
            c.Controls.Add(Ui.Row(remove));
            c.Controls.Add(_appxLog);
            return c;
        }

        /// <summary>
        /// Retire des applis du Store pour tous les comptes, et leur « provisionnement » (sinon elles reviennent
        /// pour chaque nouveau compte). Les motifs viennent de la liste Bloat (jamais d'une saisie libre).
        /// </summary>
        public static System.Threading.Tasks.Task<int> RemoveAppxAsync(IEnumerable<string> patterns, Action<string> log)
        {
            // Motifs entre apostrophes PowerShell : une apostrophe dans un motif est doublée
            var list = patterns.Select(p => "'" + p.Replace("'", "''") + "'").ToList();
            // Script passé en Base64 (-EncodedCommand) : aucun souci de guillemets.
            var script = "$ErrorActionPreference='SilentlyContinue'; $p=@(" + string.Join(",", list) + "); " +
                         "foreach($x in $p){ " +
                         "Get-AppxPackage -AllUsers -Name $x | ForEach-Object { Write-Output ('Retrait : ' + $_.Name); " +
                         "try { Remove-AppxPackage -Package $_.PackageFullName -AllUsers -ErrorAction Stop } catch { Remove-AppxPackage -Package $_.PackageFullName } }; " +
                         "Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -like $x } | ForEach-Object { Write-Output ('Plus installée pour les nouveaux comptes : ' + $_.DisplayName); " +
                         "Remove-AppxProvisionedPackage -Online -PackageName $_.PackageName | Out-Null } }; Write-Output 'Terminé.'";
            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            return Runner.RunAsync(Runner.Sys(@"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded, log);
        }

        public override void OnFirstShow() => Reload();

        static RegistryKey OpenRoot(RegistryHive hive, RegistryView view)
            => hive == RegistryHive.CurrentUser && DesktopUser.IsOther ? Registry.Users.OpenSubKey(DesktopUser.Sid) : RegistryKey.OpenBaseKey(hive, view);

        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

        static bool StillThere(App a)
        {
            try
            {
                using (var root = OpenRoot(a.User ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, a.View))
                using (var k = root.OpenSubKey(UninstallKey + "\\" + a.Key))
                    return k?.GetValue("DisplayName") != null;
            }
            catch { return true; }
        }

        void Reload()
        {
            var list = new List<App>();
            Read(list, RegistryHive.LocalMachine, RegistryView.Registry64);
            if (Environment.Is64BitOperatingSystem) Read(list, RegistryHive.LocalMachine, RegistryView.Registry32);
            Read(list, RegistryHive.CurrentUser, RegistryView.Default);
            _apps = list.GroupBy(a => a.Name + "|" + a.Version).Select(g => g.First()).OrderBy(a => a.Name).ToList();
            Fill();
        }

        static void Read(List<App> list, RegistryHive hive, RegistryView view)
        {
            try
            {
                using (var root = OpenRoot(hive, view))
                using (var key = root.OpenSubKey(UninstallKey))
                {
                    if (key == null) return;
                    foreach (var sub in key.GetSubKeyNames())
                    {
                        using (var k = key.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            var name = k.GetValue("DisplayName") as string;
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                            if (k.GetValue("ParentKeyName") != null) continue;
                            if ((k.GetValue("ReleaseType") as string ?? "").IndexOf("Update", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                            var app = new App
                            {
                                Name = name.Trim(),
                                User = hive == RegistryHive.CurrentUser,
                                Key = sub,
                                View = view,
                                Publisher = k.GetValue("Publisher") as string ?? "",
                                Version = k.GetValue("DisplayVersion") as string ?? "",
                                Uninstall = k.GetValue("UninstallString") as string ?? "",
                                QuietUninstall = k.GetValue("QuietUninstallString") as string ?? "",
                            };
                            if (k.GetValue("EstimatedSize") is int kb) app.SizeKb = kb;
                            if (DateTime.TryParseExact(k.GetValue("InstallDate") as string ?? "", "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                                app.Installed = d;
                            // Mots entiers : « trial » ne doit pas signaler « Industrial »
                            app.Junk = SafetyRules.HasWord(app.Name + " " + app.Publisher, JunkWords);
                            list.Add(app);
                        }
                    }
                }
            }
            catch { }
        }

        void Fill()
        {
            var q = _search.Text.Trim();
            var shown = _apps.Where(a => (!_junkOnly.Checked || a.Junk)
                                         && (q.Length == 0 || a.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                                             || a.Publisher.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            _grid.Rows.Clear();
            foreach (var a in shown)
            {
                var i = _grid.Rows.Add(a.Name, a.Publisher, a.Version, a.SizeKb > 0 ? Fmt.Size(a.SizeKb * 1024, false) : "",
                    a.Installed.HasValue ? a.Installed.Value.ToString("dd/MM/yyyy") : "");
                _grid.Rows[i].Tag = a;
                _grid.Rows[i].Cells[3].Tag = a.SizeKb;
                _grid.Rows[i].Cells[4].Tag = a.Installed ?? DateTime.MinValue;
                if (a.Junk) _grid.Rows[i].DefaultCellStyle.ForeColor = Theme.Warning;
            }
            Ui.Fill(_grid, 25);
            _count.Text = _apps.Count + " logiciel(s) installé(s) · " + _apps.Count(a => a.Junk) + " souvent inutile(s)";
        }

        void Uninstall()
        {
            if (_grid.SelectedRows.Count == 0 || !(_grid.SelectedRows[0].Tag is App a)) return;
            var cmd = !string.IsNullOrEmpty(a.Uninstall) ? a.Uninstall : a.QuietUninstall;
            if (string.IsNullOrEmpty(cmd)) { DarkMessageBox.Show(FindForm(), "Ce logiciel ne fournit pas de désinstallateur.", "Rsolve"); return; }
            if (DarkMessageBox.Show(FindForm(), "Désinstaller « " + a.Name + " » ?\n\nLe désinstallateur du logiciel va s'ouvrir.", "Rsolve",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            // Les désinstallateurs MSI passent par msiexec /I : on force /X pour désinstaller
            if (cmd.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0)
                cmd = System.Text.RegularExpressions.Regex.Replace(cmd, @"/I\s*\{", "/X{", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            // Entrée du registre de l'utilisateur : n'importe quel programme sans droits a pu l'écrire. On la lance donc avec les
            // droits normaux de l'utilisateur, jamais en administrateur (le désinstallateur les demandera s'il en a besoin).
            if (a.User) Runner.Open(Runner.Sys("cmd.exe"), "/c \"" + cmd + "\"");
            else Runner.Tool(Runner.Sys("cmd.exe"), "/c \"" + cmd + "\"");
            Watch(a);
        }

        /// <summary>Attend que le logiciel disparaisse de la liste de Windows (20 minutes au plus), puis actualise et le note dans le rapport.</summary>
        void Watch(App a)
        {
            _count.Text = "Désinstallation de « " + a.Name + " » en cours : la liste se mettra à jour toute seule.";
            var until = DateTime.Now.AddMinutes(20);
            var t = new Timer { Interval = 2500 };
            t.Tick += (s, e) =>
            {
                if (IsDisposed || DateTime.Now > until) { t.Dispose(); return; }
                if (StillThere(a)) return;
                t.Dispose();
                InterventionLog.Add("Logiciels", Disks.HealthLevel.Good, "Désinstallé : " + a.Name + (a.Version.Length > 0 ? " " + a.Version : "") + ".");
                Reload();
            };
            t.Start();
        }
    }
}

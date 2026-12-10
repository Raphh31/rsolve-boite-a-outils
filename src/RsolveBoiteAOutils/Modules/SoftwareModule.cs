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
        }

        // Logiciels souvent préinstallés ou ajoutés en douce, rarement utiles
        static readonly string[] JunkWords =
        {
            "mcafee", "norton", "avast", "avg ", "wildtangent", "candy crush", "booking.com", "expressvpn", "dropbox promotion",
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
        }

        public override void OnFirstShow() => Reload();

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
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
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
                                Publisher = k.GetValue("Publisher") as string ?? "",
                                Version = k.GetValue("DisplayVersion") as string ?? "",
                                Uninstall = k.GetValue("UninstallString") as string ?? "",
                                QuietUninstall = k.GetValue("QuietUninstallString") as string ?? "",
                            };
                            if (k.GetValue("EstimatedSize") is int kb) app.SizeKb = kb;
                            if (DateTime.TryParseExact(k.GetValue("InstallDate") as string ?? "", "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                                app.Installed = d;
                            var low = (app.Name + " " + app.Publisher).ToLowerInvariant();
                            app.Junk = JunkWords.Any(w => low.Contains(w));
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
                if (a.Junk) _grid.Rows[i].DefaultCellStyle.ForeColor = Theme.Warning;
            }
            Ui.Fill(_grid, 25);
            _count.Text = _apps.Count + " logiciel(s) installé(s) · " + _apps.Count(a => a.Junk) + " souvent inutile(s)";
        }

        void Uninstall()
        {
            if (_grid.SelectedRows.Count == 0 || !(_grid.SelectedRows[0].Tag is App a)) return;
            var cmd = !string.IsNullOrEmpty(a.Uninstall) ? a.Uninstall : a.QuietUninstall;
            if (string.IsNullOrEmpty(cmd)) { MessageBox.Show("Ce logiciel ne fournit pas de désinstallateur.", "Rsolve"); return; }
            if (MessageBox.Show("Désinstaller « " + a.Name + " » ?\n\nLe désinstallateur du logiciel va s'ouvrir.", "Rsolve",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            // Les désinstallateurs MSI passent par msiexec /I : on force /X pour désinstaller
            if (cmd.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0)
                cmd = System.Text.RegularExpressions.Regex.Replace(cmd, @"/I\s*\{", "/X{", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            Runner.Open(Runner.Sys("cmd.exe"), "/c \"" + cmd + "\"");
        }
    }
}

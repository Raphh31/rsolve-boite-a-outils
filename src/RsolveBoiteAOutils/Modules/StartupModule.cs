using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;
using Rsolve.Core;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>Programmes lancés au démarrage, avec activation / désactivation comme le Gestionnaire des tâches.</summary>
    public class StartupModule : ModuleView
    {
        public class Entry
        {
            public string Name;
            public string Command;
            public string Where;
            public RegistryHive Hive;
            public RegistryView View;
            public string ApprovedKey;   // sous-clé StartupApproved (Run, Run32 ou StartupFolder)
            public string ApprovedName;  // nom de la valeur dans StartupApproved
            public bool Enabled = true;
            public string FilePath;
        }

        const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        readonly ScrollPage _page = new ScrollPage();
        readonly DataGridView _grid = Ui.Grid();
        readonly Label _count = Ui.Muted("");
        List<Entry> _entries = new List<Entry>();

        public override string Title => "Démarrage";
        public override bool WorksInWinPE => false;

        public StartupModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Démarrage", Theme.H1));
            _page.Add(Ui.Muted("Ce qui se lance tout seul à l'ouverture de session. Désactiver ne supprime rien : le programme ne se lance juste plus au démarrage."));

            var card = new Card();
            var enable = new RButton("Activer");
            var disable = new RButton("Désactiver", true);
            var open = new RButton("Ouvrir l'emplacement");
            var refresh = new RButton("Actualiser");
            enable.Click += (s, e) => Toggle(true);
            disable.Click += (s, e) => Toggle(false);
            open.Click += (s, e) => OpenLocation();
            refresh.Click += (s, e) => Reload();
            card.Controls.Add(Ui.Row(disable, enable, open, refresh));
            card.Controls.Add(_count);

            _grid.Columns.Add("name", "Programme");
            _grid.Columns.Add("state", "État");
            _grid.Columns.Add("where", "Emplacement");
            _grid.Columns.Add("cmd", "Commande");
            _grid.Columns[0].FillWeight = 120;
            _grid.Columns[1].FillWeight = 50;
            _grid.Columns[2].FillWeight = 110;
            _grid.Columns[3].FillWeight = 250;
            card.Controls.Add(_grid);
            _page.Add(card);
        }

        public override void OnFirstShow()
        {
            if (Env.IsWinPE) { _count.Text = "Non disponible dans WinPE."; return; }
            Reload();
        }

        /// <summary>Tout ce qui se lance à l'ouverture de session (registre et dossiers Démarrage), activé ou non.</summary>
        public static List<Entry> ReadAll()
        {
            var list = new List<Entry>();
            ReadRun(list, RegistryHive.CurrentUser, RegistryView.Default, "Run", "Utilisateur (registre)");
            ReadRun(list, RegistryHive.LocalMachine, RegistryView.Registry64, "Run", "Tous les utilisateurs (registre)");
            if (Environment.Is64BitOperatingSystem)
                ReadRun(list, RegistryHive.LocalMachine, RegistryView.Registry32, "Run32", "Tous les utilisateurs (32 bits)");
            ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), RegistryHive.CurrentUser, "Dossier Démarrage (utilisateur)");
            ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), RegistryHive.LocalMachine, "Dossier Démarrage (tous)");
            return list;
        }

        void Reload()
        {
            _entries = ReadAll();

            _grid.Rows.Clear();
            foreach (var e in _entries.OrderBy(x => x.Name))
            {
                var i = _grid.Rows.Add(e.Name, e.Enabled ? "Activé" : "Désactivé", e.Where, e.Command);
                _grid.Rows[i].Tag = e;
                _grid.Rows[i].Cells[1].Style.ForeColor = e.Enabled ? Theme.Success : Theme.Muted;
            }
            Ui.Fill(_grid, 30);
            _count.Text = _entries.Count + " programme(s) au démarrage, dont " + _entries.Count(x => x.Enabled) + " activé(s).";
        }

        static void ReadRun(List<Entry> list, RegistryHive hive, RegistryView view, string approvedKey, string where)
        {
            try
            {
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var run = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (run == null) return;
                    foreach (var name in run.GetValueNames())
                    {
                        if (string.IsNullOrEmpty(name)) continue;
                        var e = new Entry
                        {
                            Name = name,
                            Command = run.GetValue(name)?.ToString() ?? "",
                            Where = where,
                            Hive = hive,
                            View = view,
                            ApprovedKey = approvedKey,
                            ApprovedName = name,
                        };
                        e.Enabled = IsEnabled(e);
                        e.FilePath = ExtractPath(e.Command);
                        list.Add(e);
                    }
                }
            }
            catch { }
        }

        static void ReadFolder(List<Entry> list, string dir, RegistryHive hive, string where)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
                {
                    var e = new Entry
                    {
                        Name = Path.GetFileNameWithoutExtension(f),
                        Command = f,
                        Where = where,
                        Hive = hive,
                        View = RegistryView.Default,
                        ApprovedKey = "StartupFolder",
                        ApprovedName = Path.GetFileName(f),
                        FilePath = f,
                    };
                    e.Enabled = IsEnabled(e);
                    list.Add(e);
                }
            }
            catch { }
        }

        /// <summary>Windows note l'état dans StartupApproved : premier octet pair = activé, impair = désactivé.</summary>
        static bool IsEnabled(Entry e)
        {
            try
            {
                using (var root = RegistryKey.OpenBaseKey(e.Hive, RegistryView.Default))
                using (var k = root.OpenSubKey(Approved + e.ApprovedKey))
                {
                    if (k?.GetValue(e.ApprovedName) is byte[] b && b.Length > 0) return (b[0] & 1) == 0;
                }
            }
            catch { }
            return true;
        }

        void Toggle(bool enable)
        {
            if (_grid.SelectedRows.Count == 0 || !(_grid.SelectedRows[0].Tag is Entry e)) return;
            try
            {
                var data = new byte[12];
                data[0] = enable ? (byte)0x02 : (byte)0x03;
                if (!enable) BitConverter.GetBytes(DateTime.Now.ToFileTimeUtc()).CopyTo(data, 4);
                using (var root = RegistryKey.OpenBaseKey(e.Hive, RegistryView.Default))
                using (var k = root.CreateSubKey(Approved + e.ApprovedKey))
                    k.SetValue(e.ApprovedName, data, RegistryValueKind.Binary);
                Reload();
            }
            catch (Exception ex)
            {
                DarkMessageBox.Show(FindForm(), "Modification impossible : " + ex.Message, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void OpenLocation()
        {
            if (_grid.SelectedRows.Count == 0 || !(_grid.SelectedRows[0].Tag is Entry e)) return;
            if (!string.IsNullOrEmpty(e.FilePath) && File.Exists(e.FilePath))
                Runner.Open("explorer.exe", "/select,\"" + e.FilePath + "\"");
            else
                DarkMessageBox.Show(FindForm(), "Fichier introuvable : " + e.Command, "Rsolve");
        }

        static string ExtractPath(string cmd)
        {
            if (string.IsNullOrEmpty(cmd)) return null;
            cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
            if (cmd.StartsWith("\""))
            {
                var end = cmd.IndexOf('"', 1);
                return end > 1 ? cmd.Substring(1, end - 1) : null;
            }
            var exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe > 0 ? cmd.Substring(0, exe + 4) : cmd.Split(' ')[0];
        }
    }
}

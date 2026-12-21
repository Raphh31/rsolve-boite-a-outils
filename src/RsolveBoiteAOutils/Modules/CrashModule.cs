using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>
    /// Pourquoi le PC plante ? Écrans bleus, arrêts brutaux, erreurs disque, matériel et pilote graphique,
    /// lus dans les journaux de Windows (aussi ceux du Windows installé quand on est dans WinPE).
    /// </summary>
    public class CrashModule : ModuleView
    {
        enum Cat { BlueScreen, PowerLoss, Disk, Hardware, Gpu, AppCrash }

        class Ev
        {
            public DateTime When;
            public Cat Cat;
            public long Code;   // code de l'écran bleu, 0 si inconnu
            public string What = "";
            public string Detail = "";
        }

        readonly ScrollPage _page = new ScrollPage();
        readonly Card _summary = new Card("Résumé sur 90 jours");
        readonly Card _leads = new Card("Pistes");
        readonly Card _dumps = new Card("Fichiers de plantage (minidumps)");
        readonly DataGridView _grid = Ui.Grid();
        readonly Label _status = Ui.Muted("Lecture des journaux…");

        public override string Title => "Plantages";

        public CrashModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Plantages", Theme.H1));
            _page.Add(Ui.Muted("Écrans bleus, redémarrages brutaux, erreurs de disque, de matériel ou de carte graphique, lus dans les journaux de Windows. Pratique quand le client dit « il plante de temps en temps »."));
            var refresh = new RButton("Actualiser");
            refresh.Click += async (s, e) => { refresh.Enabled = false; await LoadAsync(); refresh.Enabled = true; };
            _page.Add(Ui.Row(refresh, _status));
            _page.Add(_summary);
            _page.Add(_leads);
            _page.Add(_dumps);
            var list = new Card("Détail des événements");
            _grid.Columns.Add("date", "Date");
            _grid.Columns.Add("type", "Type");
            _grid.Columns.Add("what", "Événement");
            _grid.Columns[0].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            _grid.Columns[0].Width = 130;
            _grid.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            _grid.Columns[1].Width = 100;
            list.Controls.Add(_grid);
            _page.Add(list);
        }

        public override async void OnFirstShow() => await LoadAsync();

        async Task LoadAsync()
        {
            _status.Text = "Lecture des journaux…";
            var logDir = LogDirectory();
            if (logDir == null && Env.IsWinPE) { _status.Text = "Aucun Windows trouvé sur les disques."; return; }
            var events = await Task.Run(() => Read(logDir));
            var dumps = await Task.Run(() => ReadDumps(logDir == null ? Environment.GetFolderPath(Environment.SpecialFolder.Windows) : Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(logDir)))));
            Fill(events, dumps);
        }

        /// <summary>Dans WinPE : dossier des journaux du Windows installé. Sous Windows : null (journaux en direct).</summary>
        static string LogDirectory()
        {
            if (!Env.IsWinPE) return null;
            foreach (var d in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady))
            {
                var dir = Path.Combine(d.RootDirectory.FullName, "Windows", "System32", "winevt", "Logs");
                if (!d.Name.StartsWith("X", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(dir, "System.evtx"))) return dir;
            }
            return null;
        }

        static List<Ev> Read(string logDir)
        {
            var list = new List<Ev>();
            const string since = "TimeCreated[timediff(@SystemTime) <= 7776000000]";
            var sysQuery = "*[System[(EventID=41 or EventID=6008 or EventID=1001 or EventID=7 or EventID=11 or EventID=51 or EventID=153 or EventID=129 " +
                           "or EventID=55 or EventID=98 or EventID=4101 or EventID=13 or EventID=14 or EventID=17 or EventID=18 or EventID=19 or EventID=1) and " + since + "]]";
            Query(list, "System", logDir, sysQuery);
            Query(list, "Application", logDir, "*[System[(EventID=1000 or EventID=1002) and " + since + "]]");
            // Un plantage = une ligne, même s'il a laissé trois traces dans le journal
            var crashes = list.Where(e => e.Cat == Cat.BlueScreen || e.Cat == Cat.PowerLoss).ToList();
            var keep = CrashRules.OnePerCrash(crashes.Select(e => (e.When, e.Cat == Cat.BlueScreen, e.Code)).ToList());
            var kept = new HashSet<Ev>(keep.Select(i => crashes[i]));
            return list.Where(e => !(e.Cat == Cat.BlueScreen || e.Cat == Cat.PowerLoss) || kept.Contains(e)).OrderByDescending(e => e.When).ToList();
        }

        static void Query(List<Ev> list, string log, string logDir, string xpath)
        {
            try
            {
                var q = logDir == null
                    ? new EventLogQuery(log, PathType.LogName, xpath)
                    : new EventLogQuery(Path.Combine(logDir, log + ".evtx"), PathType.FilePath, xpath);
                q.ReverseDirection = true;
                using (var reader = new EventLogReader(q))
                {
                    int n = 0;
                    for (var rec = reader.ReadEvent(); rec != null && n < 2000; rec = reader.ReadEvent(), n++)
                    {
                        using (rec)
                        {
                            var ev = Classify(rec);
                            if (ev != null) list.Add(ev);
                        }
                    }
                }
            }
            catch { }
        }

        static string Msg(EventRecord r)
        {
            try { return r.FormatDescription() ?? ""; } catch { return ""; }
        }

        static Ev Classify(EventRecord r)
        {
            var src = r.ProviderName ?? "";
            var id = r.Id;
            var when = r.TimeCreated ?? DateTime.MinValue;
            Ev E(Cat c, string what, string detail = "", long stop = 0) => new Ev { When = when, Cat = c, What = what, Detail = detail, Code = stop };

            if (src.Contains("Kernel-Power") && id == 41)
            {
                long code = 0;
                try { code = Convert.ToInt64(r.Properties[0].Value); } catch { }
                return code == 0
                    ? E(Cat.PowerLoss, "Arrêt brutal sans écran bleu (coupure de courant, bouton maintenu, alimentation ou surchauffe)")
                    : E(Cat.BlueScreen, "Écran bleu " + BugCheck.Describe(code), "", code);
            }
            if (src == "EventLog" && id == 6008) return E(Cat.PowerLoss, "L'arrêt précédent était inattendu");
            if ((src.Contains("WER-SystemErrorReporting") || src == "BugCheck") && id == 1001)
            {
                // Le premier paramètre contient le code ; le texte complet manque quand on lit le journal d'un autre Windows
                var text = "";
                try { text = r.Properties[0].Value as string ?? ""; } catch { }
                var m = Regex.Match(text, @"0x[0-9a-fA-F]{8}");
                if (!m.Success) m = Regex.Match(Msg(r), @"0x[0-9a-fA-F]{8}");
                long code = 0;
                if (m.Success) code = Convert.ToInt64(m.Value, 16);
                return E(Cat.BlueScreen, "Écran bleu " + (code != 0 ? BugCheck.Describe(code) : ""), "", code);
            }
            if (src == "disk" && (id == 7 || id == 11 || id == 51 || id == 153))
                return E(Cat.Disk, id == 7 ? "Bloc défectueux sur un disque" : id == 153 ? "Lecture disque réessayée" : id == 51 ? "Erreur lors d'un accès disque" : "Erreur du contrôleur disque", Short(Msg(r)));
            if ((src.Contains("storahci") || src.Contains("stornvme") || src.Contains("iaStor")) && id == 129)
                return E(Cat.Disk, "Le contrôleur de stockage a dû être réinitialisé (disque qui ne répond plus)", src);
            // 98 sert aussi à dire « le volume est sain » (niveau Information) : seul un avertissement ou une erreur compte
            if ((src == "Ntfs" || src.Contains("Ntfs")) && (id == 55 || (id == 98 && r.Level.HasValue && r.Level.Value >= 1 && r.Level.Value <= 3)))
                return E(Cat.Disk, "Système de fichiers endommagé (NTFS)", Short(Msg(r)));
            if (src.Contains("WHEA-Logger") && (id == 17 || id == 18 || id == 19 || id == 1))
                return E(Cat.Hardware, id == 18 ? "Erreur matérielle grave (processeur, mémoire ou carte mère)" : "Erreur matérielle corrigée (PCIe, processeur ou mémoire)", Short(Msg(r)));
            if ((src == "Display" && id == 4101) || ((src.Contains("nvlddmkm") || src.Contains("amdkmdag") || src.Contains("amdwddmg")) && (id == 13 || id == 14 || id == 153 || id == 4101)))
                return E(Cat.Gpu, "Le pilote graphique a cessé de répondre puis a redémarré", src);
            if ((src == "Application Error" && id == 1000) || (src == "Application Hang" && id == 1002))
            {
                string app = "";
                try { app = r.Properties[0].Value?.ToString() ?? ""; } catch { }
                if (string.IsNullOrEmpty(app)) return null;
                return E(Cat.AppCrash, (id == 1000 ? "Plantage : " : "Ne répond plus : ") + app);
            }
            return null;
        }

        static string Short(string s)
        {
            s = Regex.Replace(s ?? "", @"\s+", " ").Trim();
            return s.Length > 160 ? s.Substring(0, 160) + "…" : s;
        }

        class Dump { public DateTime When; public string Name; public long Code; }

        static List<Dump> ReadDumps(string winDir)
        {
            var list = new List<Dump>();
            try
            {
                var dir = Path.Combine(winDir ?? "", "Minidump");
                if (!Directory.Exists(dir)) return list;
                foreach (var f in Directory.GetFiles(dir, "*.dmp"))
                {
                    long code = 0;
                    try
                    {
                        using (var s = File.OpenRead(f))
                        {
                            var head = new byte[0x40];
                            if (s.Read(head, 0, head.Length) == head.Length) code = CrashRules.DumpCode(head);
                        }
                    }
                    catch { }
                    list.Add(new Dump { When = File.GetLastWriteTime(f), Name = Path.GetFileName(f), Code = code });
                }
            }
            catch { }
            return list.OrderByDescending(d => d.When).ToList();
        }

        void Fill(List<Ev> events, List<Dump> dumps)
        {
            // Deuxième lecture : on garde le titre des cartes et on refait le reste
            foreach (var c in new[] { _summary, _leads, _dumps })
                foreach (var old in c.Controls.Cast<Control>().Skip(1).ToList()) { c.Controls.Remove(old); old.Dispose(); }
            _grid.Rows.Clear();
            _status.Text = events.Count + " événement(s) relevé(s)" + (Env.IsWinPE ? " dans le Windows installé." : ".");
            int Count(Cat c) => events.Count(e => e.Cat == c);
            var rows = new[]
            {
                (Cat.BlueScreen, "Écrans bleus"), (Cat.PowerLoss, "Arrêts brutaux"), (Cat.Disk, "Erreurs disque"),
                (Cat.Hardware, "Erreurs matérielles"), (Cat.Gpu, "Plantages du pilote graphique"), (Cat.AppCrash, "Logiciels qui plantent"),
            };
            foreach (var (cat, label) in rows)
            {
                var n = Count(cat);
                var color = n == 0 ? Theme.Success : cat == Cat.AppCrash ? Theme.Muted : n > 3 ? Theme.Danger : Theme.Warning;
                _summary.Controls.Add(Ui.Label(label + " : " + n, Theme.Body, color));
            }

            var leads = new List<string>();
            leads.AddRange(CrashRules.Leads(events.Where(e => e.Cat == Cat.BlueScreen).Select(e => e.Code).Concat(dumps.Select(d => d.Code)), Count(Cat.Gpu)));
            if (Count(Cat.Disk) > 0) leads.Add("Erreurs disque : lance le module Disques et un test de surface, vérifie le câble SATA. Sauvegarde les données.");
            if (Count(Cat.Hardware) > 0) leads.Add("Erreurs matérielles (WHEA) : retire tout overclocking (profil XMP/EXPO compris pour tester), mets le BIOS à jour, vérifie les températures et l'alimentation.");
            if (Count(Cat.PowerLoss) > 2 && Count(Cat.BlueScreen) == 0)
                leads.Add("Arrêts brutaux sans écran bleu : souvent l'alimentation, une surchauffe ou une coupure. Vérifie les ventilateurs, la poussière et la prise.");
            var topApp = events.Where(e => e.Cat == Cat.AppCrash).GroupBy(e => e.What).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (topApp != null && topApp.Count() >= 3) leads.Add(topApp.Key + " (" + topApp.Count() + " fois) : réinstalle ou mets à jour ce logiciel.");
            if (leads.Count == 0) leads.Add("Rien d'inquiétant dans les journaux.");
            foreach (var l in leads) _leads.Controls.Add(Ui.Label("→  " + l, Theme.Body, Theme.Text, true));

            if (dumps.Count == 0) _dumps.Controls.Add(Ui.Muted("Aucun fichier de plantage."));
            foreach (var d in dumps.Take(15))
                _dumps.Controls.Add(Ui.Label(d.When.ToString("dd/MM/yyyy HH:mm") + "  ·  " + (d.Code != 0 ? BugCheck.Describe(d.Code) : d.Name), Theme.Body, Theme.Text, true));

            foreach (var e in events.Take(300))
            {
                var i = _grid.Rows.Add(e.When.ToString("dd/MM/yyyy HH:mm"), CatName(e.Cat), e.What + (string.IsNullOrEmpty(e.Detail) ? "" : "  ·  " + e.Detail));
                if (e.Cat == Cat.BlueScreen || e.Cat == Cat.Disk || e.Cat == Cat.Hardware) _grid.Rows[i].DefaultCellStyle.ForeColor = Theme.Warning;
            }
            Ui.Fill(_grid, 30);
        }

        static string CatName(Cat c)
        {
            switch (c)
            {
                case Cat.BlueScreen: return "Écran bleu";
                case Cat.PowerLoss: return "Arrêt brutal";
                case Cat.Disk: return "Disque";
                case Cat.Hardware: return "Matériel";
                case Cat.Gpu: return "Graphique";
                default: return "Logiciel";
            }
        }
    }

    /// <summary>Codes d'écran bleu les plus courants, avec leur cause habituelle.</summary>
    public static class BugCheck
    {
        static readonly Dictionary<long, string> Names = new Dictionary<long, string>
        {
            { 0x0A, "IRQL_NOT_LESS_OR_EQUAL (pilote)" },
            { 0x19, "BAD_POOL_HEADER (pilote ou mémoire)" },
            { 0x1A, "MEMORY_MANAGEMENT (mémoire RAM)" },
            { 0x1E, "KMODE_EXCEPTION_NOT_HANDLED (pilote)" },
            { 0x3B, "SYSTEM_SERVICE_EXCEPTION (pilote ou mémoire)" },
            { 0x50, "PAGE_FAULT_IN_NONPAGED_AREA (mémoire ou pilote)" },
            { 0x7A, "KERNEL_DATA_INPAGE_ERROR (disque)" },
            { 0x77, "KERNEL_STACK_INPAGE_ERROR (disque)" },
            { 0x7E, "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED (pilote)" },
            { 0x7F, "UNEXPECTED_KERNEL_MODE_TRAP (matériel)" },
            { 0x9F, "DRIVER_POWER_STATE_FAILURE (pilote, mise en veille)" },
            { 0xC2, "BAD_POOL_CALLER (pilote)" },
            { 0xD1, "DRIVER_IRQL_NOT_LESS_OR_EQUAL (pilote, souvent réseau)" },
            { 0xEA, "THREAD_STUCK_IN_DEVICE_DRIVER (carte graphique)" },
            { 0xEF, "CRITICAL_PROCESS_DIED (Windows endommagé ou disque)" },
            { 0x101, "CLOCK_WATCHDOG_TIMEOUT (processeur, overclocking)" },
            { 0x109, "CRITICAL_STRUCTURE_CORRUPTION (mémoire ou pilote)" },
            { 0x116, "VIDEO_TDR_FAILURE (carte graphique)" },
            { 0x117, "VIDEO_TDR_TIMEOUT_DETECTED (carte graphique)" },
            { 0x124, "WHEA_UNCORRECTABLE_ERROR (matériel : processeur, overclocking, alimentation)" },
            { 0x133, "DPC_WATCHDOG_VIOLATION (pilote ou firmware SSD)" },
            { 0x139, "KERNEL_SECURITY_CHECK_FAILURE (pilote ou mémoire)" },
            { 0x154, "UNEXPECTED_STORE_EXCEPTION (disque)" },
            { 0x1E0, "MEMORY_CORRUPTION (mémoire)" },
        };

        public static string Describe(long code)
        {
            var hex = "0x" + code.ToString("X");
            return Names.TryGetValue(code, out var n) ? hex + " " + n : hex;
        }
    }
}

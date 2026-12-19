using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>Réparations Windows en un clic, avec la sortie des outils en direct.</summary>
    public class RepairModule : ModuleView
    {
        readonly ScrollPage _page = new ScrollPage();
        readonly TextBox _console = Ui.Console();
        readonly Label _state = Ui.Label("Prêt", Theme.Bold, Theme.Muted);
        bool _busy;

        public override string Title => "Réparations";

        public RepairModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Réparations", Theme.H1));
            _page.Add(Ui.Muted("Les outils de réparation intégrés à Windows, lancés pour toi avec leur résultat en direct. Une seule réparation à la fois."));

            if (Env.IsWinPE)
            {
                _page.Add(Action("Réparer le démarrage de Windows",
                    "Recrée les fichiers de démarrage (bcdboot) pour le Windows trouvé sur le PC. À utiliser quand le PC affiche une erreur de démarrage.",
                    "Réparer le démarrage", RepairBootAsync));
                _page.Add(Action("Vérifier les fichiers système hors ligne",
                    "Contrôle les fichiers de Windows installé sur le disque depuis WinPE et remplace ceux qui sont abîmés.",
                    "Lancer la vérification", OfflineSfcAsync));
            }
            else
            {
                _page.Add(Action("Créer un point de restauration",
                    "À faire avant toute intervention (pilotes, nettoyage, désinstallations) : permet de revenir en arrière depuis « Restauration du système ». Active la protection du système si elle est coupée.",
                    "Créer le point", RestorePointAsync));
                _page.Add(Action("Vérifier les fichiers système (SFC)",
                    "Contrôle tous les fichiers de Windows et remplace ceux qui sont corrompus. 10 à 20 minutes.",
                    "Lancer SFC", () => Run(Runner.Sys("sfc.exe"), "/scannow", Encoding.Unicode)));
                _page.Add(Action("Réparer l'image Windows (DISM)",
                    "Répare la copie de référence de Windows à partir de Windows Update. À lancer avant SFC si SFC n'arrive pas à tout corriger. Demande internet.",
                    "Lancer DISM", () => Run(Runner.Sys("dism.exe"), "/Online /Cleanup-Image /RestoreHealth")));
                _page.Add(Action("Réinitialiser Windows Update",
                    "Arrête les services de mise à jour, vide leur cache et les relance. Utile quand les mises à jour restent bloquées ou échouent en boucle.",
                    "Réinitialiser", ResetWindowsUpdateAsync, confirm: "Réinitialiser Windows Update ? Les mises à jour en cours de téléchargement seront à recommencer."));
                _page.Add(Action("Réinitialiser le réseau",
                    "Remet à zéro la pile réseau (Winsock, TCP/IP) et vide le cache DNS. Utile quand internet ne marche plus sans raison. Redémarrage nécessaire.",
                    "Réinitialiser", ResetNetworkAsync, confirm: "Réinitialiser le réseau ? Un redémarrage sera nécessaire et les réglages réseau personnalisés (IP fixe, proxy) peuvent être perdus."));
                _page.Add(DriversModule.DeviceShortcuts());
                _page.Add(DefenderCard());
                _page.Add(Action("Débloquer l'impression",
                    "Vide la file d'attente et relance le service d'impression (spouleur). À essayer quand un document reste bloqué et que plus rien ne sort de l'imprimante.",
                    "Débloquer", ResetSpoolerAsync, confirm: "Débloquer l'impression ? Les documents en attente d'impression seront annulés."));
                _page.Add(Action("Vérifier le disque système",
                    "Analyse le système de fichiers du disque " + SysDrive + " en ligne, sans redémarrer. Les petites erreurs sont corrigées au passage ; s'il faut aller plus loin, chkdsk le signale.",
                    "Analyser " + SysDrive, () => Run(Runner.Sys("chkdsk.exe"), SysDrive + " /scan")));
            }

            var log = new Card("Journal");
            log.Controls.Add(_state);
            log.Controls.Add(_console);
            _page.Add(log);
        }

        Card Action(string title, string hint, string button, Func<Task> action, string confirm = null)
        {
            var c = new Card(title, hint);
            var b = new RButton(button, true);
            b.Click += async (s, e) => await Guarded(title, action, confirm);
            c.Controls.Add(Ui.Row(b));
            return c;
        }

        /// <summary>Une réparation à la fois, avec sa sortie dans le journal et une ligne dans le rapport de séance.</summary>
        async Task Guarded(string title, Func<Task> action, string confirm = null)
        {
            if (_busy) { DarkMessageBox.Show(FindForm(), "Une réparation est déjà en cours.", "Rsolve"); return; }
            if (confirm != null && DarkMessageBox.Show(FindForm(), confirm, "Rsolve", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _busy = true;
            _console.Clear();
            _state.Text = title + " en cours…";
            _state.ForeColor = Theme.Accent;
            try
            {
                using (Operations.Begin(title)) await action();
                if (!_state.Text.StartsWith("Annulé"))
                    InterventionLog.Add("Réparation", _lastOk ? Disks.HealthLevel.Good : Disks.HealthLevel.Caution, title + " : " + _state.Text);
            }
            catch (Exception ex)
            {
                Write("Erreur : " + ex.Message);
                Done(1, "", "Erreur");
            }
            finally
            {
                _busy = false;
            }
        }

        // ---------- Antivirus (Microsoft Defender) ----------

        Card DefenderCard()
        {
            var c = new Card("Analyse antivirus (Microsoft Defender)",
                "Met à jour les signatures puis analyse le PC avec l'antivirus de Windows. L'analyse rapide (5 à 10 min) suffit le plus souvent ; la complète prend plus d'une heure. "
                + "L'analyse hors ligne redémarre le PC et cherche avant Windows ce qui se cache pendant qu'il tourne. Si un autre antivirus est installé, Defender est en veille : utilise plutôt celui-là.");
            var quick = new RButton("Analyse rapide", true);
            var full = new RButton("Analyse complète");
            var offline = new RButton("Analyse hors ligne (redémarre)");
            quick.Click += async (s, e) => await Guarded("Analyse antivirus rapide", () => DefenderScanAsync(1));
            full.Click += async (s, e) => await Guarded("Analyse antivirus complète", () => DefenderScanAsync(2));
            offline.Click += async (s, e) =>
            {
                if (!Dialogs.Confirm(FindForm(), "Le PC va redémarrer TOUT DE SUITE et analyser pendant environ 15 minutes, avant Windows.\n\nEnregistre ce qui est ouvert (et ton rapport) avant. Lancer ?", true)) return;
                await Guarded("Analyse antivirus hors ligne", DefenderOfflineAsync);
            };
            c.Controls.Add(Ui.Row(quick, full, offline));
            return c;
        }

        /// <summary>MpCmdRun le plus récent (plateforme mise à jour de Defender), sinon celui de Windows.</summary>
        static string MpCmdRun()
        {
            try
            {
                var platform = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows Defender", "Platform");
                if (Directory.Exists(platform))
                {
                    var best = Directory.GetDirectories(platform)
                        .Select(d => (dir: d, v: Version.TryParse(Path.GetFileName(d).Split('-')[0], out var v) ? v : null))
                        .Where(x => x.v != null && File.Exists(Path.Combine(x.dir, "MpCmdRun.exe")))
                        .OrderByDescending(x => x.v).FirstOrDefault();
                    if (best.dir != null) return Path.Combine(best.dir, "MpCmdRun.exe");
                }
            }
            catch { }
            var pf = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var inbox = Path.Combine(pf, "Windows Defender", "MpCmdRun.exe");
            return File.Exists(inbox) ? inbox : null;
        }

        /// <summary>Faux si Defender est en veille (un autre antivirus a pris la main) ou coupé.</summary>
        static bool DefenderActive()
        {
            try
            {
                var st = Wmi.Query("SELECT AMRunningMode, AntivirusEnabled FROM MSFT_MpComputerStatus", @"root\Microsoft\Windows\Defender").FirstOrDefault();
                if (st == null) return false;
                var mode = Wmi.Str(st, "AMRunningMode");
                return Wmi.Str(st, "AntivirusEnabled") == "True" && mode.IndexOf("Passive", StringComparison.OrdinalIgnoreCase) < 0;
            }
            catch { return false; }
        }

        async Task DefenderScanAsync(int scanType)
        {
            var exe = MpCmdRun();
            if (exe == null) { Write("Microsoft Defender est introuvable sur ce PC."); Done(1, "", "Defender introuvable"); return; }
            if (!DefenderActive())
                Write("Attention : Defender semble en veille ou désactivé (un autre antivirus est peut-être actif). L'analyse risque d'être refusée.");
            Write("> Mise à jour des signatures");
            await Runner.RunAsync(exe, "-SignatureUpdate", Write);
            Write("> Analyse " + (scanType == 1 ? "rapide" : "complète") + " : le PC reste utilisable pendant ce temps.");
            var code = await Runner.RunAsync(exe, "-Scan -ScanType " + scanType, Write);
            // MpCmdRun : 0 = rien trouvé, 2 = menace(s) trouvée(s)
            if (code == 2)
            {
                Write("Menaces détectées :");
                await Ps("Get-MpThreatDetection | Sort-Object InitialDetectionTime -Descending | Select-Object -First 10 | ForEach-Object { $t = Get-MpThreat -ThreatID $_.ThreatID; '{0:dd/MM HH:mm}  {1}  {2}' -f $_.InitialDetectionTime, $t.ThreatName, ($_.Resources -join ', ') }");
                Done(1, "", "Menace(s) trouvée(s) : vérifier Sécurité Windows > Historique de protection");
            }
            else Done(code, "Aucune menace trouvée", "Analyse interrompue ou refusée");
        }

        async Task DefenderOfflineAsync()
        {
            if (!DefenderActive()) { Write("Defender est en veille ou désactivé : l'analyse hors ligne n'est pas possible. Utilise l'analyse de l'antivirus installé."); Done(1, "", "Defender en veille"); return; }
            InterventionLog.Add("Réparation", Disks.HealthLevel.Unknown, "Analyse antivirus hors ligne lancée (redémarrage du PC).");
            Write("Le PC va redémarrer pour l'analyse hors ligne…");
            var code = await Ps("Start-MpWDOScan");
            Done(code, "Redémarrage pour l'analyse hors ligne", "Analyse hors ligne impossible");
        }

        Task<int> Ps(string script)
        {
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference='Stop'; " + script));
            return Runner.RunAsync(Runner.Sys(@"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded, Write);
        }

        // ---------- Impression ----------

        async Task ResetSpoolerAsync()
        {
            Write("Arrêt du service d'impression");
            await Runner.RunAsync(Runner.Sys("net.exe"), "stop spooler /y", Write);
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "spool", "PRINTERS");
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Print\Printers"))
                    if (k?.GetValue("DefaultSpoolDirectory") is string custom && custom.Length > 3) dir = Environment.ExpandEnvironmentVariables(custom);
            }
            catch { }
            int n = 0;
            try
            {
                // Le dossier lui-même ne doit pas être un lien (jamais suivi) ; seuls ses fichiers sont supprimés
                if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0)
                    foreach (var f in Directory.GetFiles(dir))
                        try { File.Delete(f); n++; } catch { }
            }
            catch (Exception ex) { Write("Lecture de la file d'impression impossible : " + ex.Message); }
            Write(n == 0 ? "Aucun fichier d'impression en attente." : n + " fichier(s) d'impression en attente supprimé(s).");
            Write("Démarrage du service d'impression");
            var code = await Runner.RunAsync(Runner.Sys("net.exe"), "start spooler", Write);
            // 2 : déjà démarré
            Done(code == 0 || code == 2 ? 0 : code, "Impression débloquée : relance l'impression", "Le service d'impression ne redémarre pas");
        }

        /// <summary>Lecteur du Windows en cours (« C: » presque toujours).</summary>
        static string SysDrive
        {
            get
            {
                var root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "";
                return root.Length >= 2 && root[1] == ':' ? root.Substring(0, 2).ToUpperInvariant() : "C:";
            }
        }

        async Task RestorePointAsync()
        {
            var name = "Rsolve - avant intervention du " + DateTime.Now.ToString("dd/MM/yyyy HH:mm");
            Write("Création du point de restauration « " + name + " »…");
            // 12 = modification des réglages (point « manuel » générique)
            var r = await Task.Run(() => RsolvePilotes.Services.BackupService.CreateRestorePoint(name, 12));
            if (!r.Ok && r.Message.IndexOf("désactivée", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Write(r.Message + ".");
                if (DarkMessageBox.Show(FindForm(), "La protection du système (points de restauration) est désactivée sur " + SysDrive + ".\n\nL'activer maintenant ? Windows réserve alors un peu de place sur le disque pour les points de restauration.",
                        "Rsolve", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                { Done(1, "", "Annulé"); return; }
                var en = await Task.Run(() => RsolvePilotes.Services.BackupService.EnableSystemProtection());
                Write(en.Message + ".");
                if (!en.Ok) { Done(1, "", "Protection du système impossible à activer"); return; }
                r = await Task.Run(() => RsolvePilotes.Services.BackupService.CreateRestorePoint(name, 12));
            }
            Write(r.Message + ".");
            Done(r.Ok ? 0 : 1, "Point de restauration créé", r.Message);
        }

        void Write(string line)
        {
            Safe(() =>
            {
                _console.AppendText(line + Environment.NewLine);
            });
        }

        bool _lastOk;

        void Done(int code, string ok = "Terminé", string fail = "Terminé avec des erreurs")
        {
            _lastOk = code == 0;
            Safe(() =>
            {
                _state.Text = (code == 0 ? ok : fail + " (code " + code + ")");
                _state.ForeColor = code == 0 ? Theme.Success : Theme.Warning;
            });
        }

        async Task Run(string file, string args, Encoding enc = null)
        {
            Write("> " + Path.GetFileName(file) + " " + args);
            var code = await Runner.RunAsync(file, args, Write, enc);
            Done(code);
        }

        async Task ResetWindowsUpdateAsync()
        {
            var services = new[] { "wuauserv", "bits", "cryptsvc", "msiserver" };
            foreach (var s in services) { Write("Arrêt de " + s); await Runner.RunAsync(Runner.Sys("net.exe"), "stop " + s + " /y", Write); }
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (var dir in new[] { Path.Combine(win, "SoftwareDistribution"), Path.Combine(win, "System32", "catroot2") })
            {
                try
                {
                    if (Directory.Exists(dir)) { Directory.Move(dir, dir + ".old-" + stamp); Write("Renommé : " + dir); }
                }
                catch (Exception ex) { Write("Impossible de renommer " + dir + " : " + ex.Message); }
            }
            foreach (var s in Enumerable.Reverse(services)) { Write("Démarrage de " + s); await Runner.RunAsync(Runner.Sys("net.exe"), "start " + s, Write); }
            Done(0, "Windows Update réinitialisé. Relance une recherche de mises à jour.");
        }

        async Task ResetNetworkAsync()
        {
            var netsh = Runner.Sys("netsh.exe");
            await Runner.RunAsync(netsh, "winsock reset", Write);
            await Runner.RunAsync(netsh, "int ip reset", Write);
            await Runner.RunAsync(netsh, "int ipv6 reset", Write);
            await Runner.RunAsync(Runner.Sys("ipconfig.exe"), "/flushdns", Write);
            Done(0, "Réseau réinitialisé. Redémarre le PC pour finir.");
        }

        /// <summary>
        /// Trouve le Windows installé sur les disques (depuis WinPE). S'il y en a plusieurs (ancien disque branché,
        /// disque cloné, double démarrage), on demande lequel : réparer le mauvais ne servirait à rien.
        /// </summary>
        string FindOfflineWindows()
        {
            var found = new List<string>();
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                var root = drive.RootDirectory.FullName;
                if (root.StartsWith("X", StringComparison.OrdinalIgnoreCase)) continue;   // WinPE lui-même
                var win = Path.Combine(root, "Windows");
                if (File.Exists(Path.Combine(win, "System32", "config", "SYSTEM"))) found.Add(win);
            }
            if (found.Count <= 1) return found.FirstOrDefault();
            string Describe(string w)
            {
                try
                {
                    var d = new DriveInfo(Path.GetPathRoot(w));
                    var label = string.IsNullOrEmpty(d.VolumeLabel) ? "" : d.VolumeLabel + ", ";
                    var system = new FileInfo(Path.Combine(w, "System32", "config", "SYSTEM")).LastWriteTime;
                    return w + "  (" + label + Fmt.Size(d.TotalSize) + ", utilisé le " + system.ToString("dd/MM/yyyy") + ")";
                }
                catch { return w; }
            }
            var labels = found.Select(Describe).ToArray();
            string pick = null;
            pick = Dialogs.Choice(FindForm(), "Plusieurs Windows trouvés", "Plusieurs installations de Windows sont présentes. Laquelle réparer ?\n(La date indique la dernière utilisation.)", labels);
            return pick == null ? null : found[Array.IndexOf(labels, pick)];
        }

        async Task RepairBootAsync()
        {
            var win = FindOfflineWindows();
            if (win == null) { Write("Aucune installation de Windows trouvée (ou choix annulé)."); Done(1); return; }
            Write("Windows trouvé : " + win);
            if (DarkMessageBox.Show(FindForm(), "Recréer les fichiers de démarrage pour " + win + " ?", "Rsolve", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            { Done(1, "", "Annulé"); return; }
            var code = await Runner.RunAsync(Runner.Sys("bcdboot.exe"), "\"" + win + "\" /f ALL", Write);
            Done(code, "Démarrage réparé. Retire la clé et redémarre.");
        }

        async Task OfflineSfcAsync()
        {
            var win = FindOfflineWindows();
            if (win == null) { Write("Aucune installation de Windows trouvée (ou choix annulé)."); Done(1); return; }
            var root = Path.GetPathRoot(win);
            Write("Windows trouvé : " + win);
            var code = await Runner.RunAsync(Runner.Sys("sfc.exe"), "/scannow /offbootdir=" + root + " /offwindir=" + win, Write, Encoding.Unicode);
            Done(code);
        }
    }
}

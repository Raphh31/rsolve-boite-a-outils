using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.Disks;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>Réparations Windows en un clic, avec la sortie des outils en direct.</summary>
    public class RepairModule : ModuleView
    {
        readonly ScrollPage _page = new ScrollPage();
        readonly LogBox _console = Ui.Console();
        readonly Label _state = Ui.Label("Prêt", Theme.Bold, Theme.Muted);
        readonly RButton _stop = new RButton("Arrêter");
        System.Threading.CancellationTokenSource _cts;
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
                _page.Add(Action("Annuler une mise à jour qui bloque le démarrage",
                    "Le PC tourne en rond ou affiche une erreur juste après une mise à jour : annule ce que Windows était en train d'installer, puis réessaie de démarrer.",
                    "Annuler les mises à jour en attente", RevertPendingAsync));
                _page.Add(Action("Réparer le système de fichiers du disque",
                    "chkdsk sur la partition de Windows, hors ligne. À éviter si le disque est en train de mourir (module Disques) : sauvegarde d'abord.",
                    "Lancer chkdsk", OfflineChkdskAsync));
                _page.Add(Action("Vérifier les fichiers système hors ligne",
                    "Contrôle les fichiers de Windows installé sur le disque depuis WinPE et remplace ceux qui sont abîmés.",
                    "Lancer la vérification", OfflineSfcAsync));
            }
            else
            {
                _page.Add(Action("Créer un point de restauration",
                    "À faire avant toute intervention (pilotes, nettoyage, désinstallations) : permet de revenir en arrière depuis « Restauration du système ». Active la protection du système si elle est coupée.",
                    "Créer le point", RestorePointAsync));
                var files = new Card("Réparer les fichiers de Windows",
                    "Fichiers système abîmés (plantages, menus qui ne s'ouvrent plus, mises à jour qui échouent) : DISM répare d'abord la copie de référence de Windows avec Windows Update, "
                    + "puis SFC remplace les fichiers corrompus. C'est l'ordre conseillé par Microsoft. 15 à 30 minutes, internet nécessaire pour DISM.");
                var both = new RButton("DISM puis SFC", true);
                var sfc = new RButton("SFC seulement");
                var dism = new RButton("DISM seulement");
                both.Click += async (s, e) => await Guarded("Réparation des fichiers de Windows", async () => { await DismAsync(); if (!_cts.IsCancellationRequested) await SfcAsync(); });
                sfc.Click += async (s, e) => await Guarded("Vérification des fichiers système (SFC)", SfcAsync);
                dism.Click += async (s, e) => await Guarded("Réparation de l'image Windows (DISM)", DismAsync);
                files.Controls.Add(Ui.Row(both, sfc, dism));
                _page.Add(files);
                _page.Add(Action("Réinitialiser Windows Update",
                    "Arrête les services de mise à jour, vide leur cache et les relance. Utile quand les mises à jour restent bloquées ou échouent en boucle.",
                    "Réinitialiser", ResetWindowsUpdateAsync, confirm: "Réinitialiser Windows Update ? Les mises à jour en cours de téléchargement seront à recommencer."));
                _page.Add(Action("Réinitialiser le réseau",
                    "Remet à zéro la pile réseau (Winsock, TCP/IP) et vide le cache DNS. Utile quand internet ne marche plus sans raison. Redémarrage nécessaire.",
                    "Réinitialiser", ResetNetworkAsync, confirm: "Réinitialiser le réseau ? Un redémarrage sera nécessaire et les réglages réseau personnalisés (IP fixe, proxy) peuvent être perdus."));
                _page.Add(DriversModule.DeviceShortcuts());
                _page.Add(DefenderCard());
                _page.Add(Action("Imprimante bloquée",
                    "Vide la file d'attente et relance le service d'impression (spouleur). À essayer quand un document reste bloqué et que plus rien ne sort de l'imprimante.",
                    "Débloquer", ResetSpoolerAsync, confirm: "Débloquer l'impression ? Les documents en attente d'impression seront annulés."));
                _page.Add(SmallFixesCard());
                _page.Add(Action("Vérifier le disque système",
                    "Analyse le système de fichiers du disque " + SysDrive + " en ligne, sans redémarrer. Les petites erreurs sont corrigées au passage ; s'il faut aller plus loin, chkdsk le signale.",
                    "Analyser " + SysDrive, ChkdskScanAsync));
            }

            var log = new Card("Journal");
            _stop.Enabled = false;
            _stop.Click += (s, e) => { _stop.Enabled = false; Write("Arrêt demandé…"); _cts?.Cancel(); };
            log.Controls.Add(Ui.Row(_state, _stop));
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
            _cts = new System.Threading.CancellationTokenSource();
            _console.Clear();
            _console.Line(DateTime.Now.ToString("HH:mm") + "  " + title);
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
                _stop.Enabled = false;
            }
        }

        /// <summary>Lance un outil long qu'on peut arrêter sans danger (bouton « Arrêter »).</summary>
        async Task<int> Long(string file, string args, Action<string> onLine = null, Encoding enc = null)
        {
            Write("> " + Path.GetFileName(file) + " " + args);
            Safe(() => _stop.Enabled = true);
            var code = await Runner.RunAsync(file, args, l => { Write(l); onLine?.Invoke(l); }, enc, _cts.Token);
            Safe(() => _stop.Enabled = false);
            return code;
        }

        // ---------- Fichiers de Windows ----------

        async Task DismAsync()
        {
            var code = await Long(Runner.Sys("dism.exe"), "/Online /Cleanup-Image /RestoreHealth");
            if (code == Runner.Cancelled) Done(1, "", "Arrêté");
            else if (code == 0 || code == 3010) Done(0, code == 0 ? "Image de Windows en bon état" : "Image de Windows réparée, redémarrage nécessaire");
            else if (code == unchecked((int)0x800f081f) || code == unchecked((int)0x800f0906))
                Done(code, "", "DISM n'a pas pu télécharger les fichiers de remplacement : vérifie internet et Windows Update");
            else Done(code, "", "DISM n'a pas pu réparer l'image de Windows");
        }

        async Task SfcAsync()
        {
            var all = new StringBuilder();
            // sfc écrit en UTF-16 quand sa sortie est lue par un programme
            var code = await Long(Runner.Sys("sfc.exe"), "/scannow", l => { lock (all) all.AppendLine(l); }, Encoding.Unicode);
            if (code == Runner.Cancelled) { Done(1, "", "Arrêté"); return; }
            switch (LogRules.ReadSfc(all.ToString()))
            {
                case LogRules.SfcResult.Clean: Done(0, "Aucun fichier système abîmé"); break;
                case LogRules.SfcResult.Repaired: Done(0, "Fichiers système abîmés trouvés et réparés : redémarre le PC"); break;
                case LogRules.SfcResult.NotAllRepaired: Done(1, "", "Certains fichiers n'ont pas pu être réparés : lance « DISM puis SFC », redémarre et recommence"); break;
                case LogRules.SfcResult.CouldNotRun: Done(1, "", "SFC n'a pas pu travailler : redémarre le PC (mises à jour en attente) et recommence"); break;
                default: Done(code, "Vérification terminée", "Vérification terminée avec des erreurs"); break;
            }
        }

        async Task ChkdskScanAsync()
        {
            var code = await Long(Runner.Sys("chkdsk.exe"), SysDrive + " /scan");
            if (code == Runner.Cancelled) Done(1, "", "Arrêté");
            else if (code == 0) Done(0, "Aucune erreur sur le système de fichiers");
            else if (code == 1) Done(0, "Erreurs trouvées et corrigées");
            else if (code == 11 || code == 2) Done(0, "Analyse terminée");
            else Done(code, "", "Des erreurs demandent une réparation au démarrage : « chkdsk " + SysDrive + " /spotfix » puis redémarrer");
        }

        // ---------- Petits soucis de Windows ----------

        Card SmallFixesCard()
        {
            var c = new Card("Petits soucis de Windows", "Des classiques qui se règlent en quelques secondes, sans risque.");
            void Fix(FlowLayoutPanel row, string label, string tip, Func<Task> action)
            {
                var b = new RButton(label);
                _tips.SetToolTip(b, tip);
                b.Click += async (s, e) => await Guarded(label, action);
                row.Controls.Add(b);
            }
            var r = Ui.Row();
            Fix(r, "Remettre à l'heure", "Mauvaise heure ou date : sites web refusés, mails qui n'arrivent plus. Relance le service de temps et resynchronise.", FixTimeAsync);
            Fix(r, "Relancer l'Explorateur", "Barre des tâches, menu Démarrer ou bureau figés, icônes blanches. Les fenêtres de dossiers ouvertes se ferment.", FixExplorerAsync);
            Fix(r, "Recherche Windows muette", "La recherche ne trouve plus rien : relance le service et reconstruit l'index (se termine en arrière-plan).", FixSearchAsync);
            Fix(r, "Microsoft Store bloqué", "Le Store ne s'ouvre plus ou les téléchargements restent en attente : vide son cache.", FixStoreAsync);
            c.Controls.Add(r);
            return c;
        }

        readonly ToolTip _tips = Ui.Tips();

        async Task FixTimeAsync()
        {
            var sc = Runner.Sys("sc.exe"); var w32 = Runner.Sys("w32tm.exe");
            await Runner.RunAsync(sc, "config w32time start= demand", Write);
            await Runner.RunAsync(Runner.Sys("net.exe"), "start w32time", Write);
            var code = await Runner.RunAsync(w32, "/resync /force", Write);
            if (code != 0)
            {
                Write("Serveur de temps de Windows remis par défaut (time.windows.com).");
                await Runner.RunAsync(w32, "/config /manualpeerlist:time.windows.com,0x9 /syncfromflags:manual /update", Write);
                await Task.Delay(1500);
                code = await Runner.RunAsync(w32, "/resync /force", Write);
            }
            Done(code, "À l'heure : " + DateTime.Now.ToString("dddd d MMMM yyyy, HH:mm:ss"), "Synchronisation impossible : vérifie internet. Si l'heure se perd à chaque arrêt, la pile de la carte mère (CR2032) est à changer");
        }

        async Task FixExplorerAsync()
        {
            Write("Fermeture de l'Explorateur");
            // /F : code de sortie anormal, donc Windows relance tout seul le bureau dans la session de l'utilisateur
            await Runner.RunAsync(Runner.Sys("taskkill.exe"), "/F /IM explorer.exe", Write);
            try
            {
                var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Explorer");
                foreach (var f in Directory.GetFiles(cache, "iconcache*.db")) try { File.Delete(f); } catch { }
            }
            catch { }
            for (int i = 0; i < 12 && !ExplorerRunning(); i++) await Task.Delay(500);
            if (!ExplorerRunning()) Runner.Tool(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
            for (int i = 0; i < 10 && !ExplorerRunning(); i++) await Task.Delay(500);
            Done(ExplorerRunning() ? 0 : 1, "Explorateur relancé", "L'Explorateur ne redémarre pas : ferme et rouvre la session");
        }

        static bool ExplorerRunning()
        {
            var p = System.Diagnostics.Process.GetProcessesByName("explorer");
            foreach (var x in p) x.Dispose();
            return p.Length > 0;
        }

        async Task FixSearchAsync()
        {
            var net = Runner.Sys("net.exe");
            await Runner.RunAsync(net, "stop WSearch /y", Write);
            try
            {
                // Demande officielle de reconstruction de l'index au prochain démarrage du service
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Search", true))
                    k?.SetValue("SetupCompletedSuccessfully", 0, Microsoft.Win32.RegistryValueKind.DWord);
                Write("Reconstruction de l'index demandée.");
            }
            catch (Exception ex) { Write("Index non réinitialisé : " + ex.Message); }
            await Runner.RunAsync(Runner.Sys("sc.exe"), "config WSearch start= delayed-auto", Write);
            var code = await Runner.RunAsync(net, "start WSearch", Write);
            Done(code == 2 ? 0 : code, "Recherche relancée : l'index se refait en arrière-plan (une à deux heures)", "Le service de recherche ne démarre pas");
        }

        async Task FixStoreAsync()
        {
            var code = await Runner.RunAsync(Runner.Sys("wsreset.exe"), "", Write);
            Done(code, "Cache du Store vidé (le Store s'ouvre tout seul)", "Le cache du Store n'a pas pu être vidé");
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
            var code = await Long(exe, "-Scan -ScanType " + scanType);
            if (code == Runner.Cancelled) { await Runner.RunAsync(exe, "-Scan -Cancel", Write); Done(1, "", "Arrêtée avant la fin"); return; }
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

        void Write(string line) => _console.Line(line);

        bool _lastOk;

        void Done(int code, string ok = "Terminé", string fail = "Terminé avec des erreurs")
        {
            _lastOk = code == 0;
            Safe(() =>
            {
                _state.Text = code == 0 ? ok : fail + (code == 1 || code == -1 ? "" : " (code " + Code(code) + ")");
                _state.ForeColor = code == 0 ? Theme.Success : Theme.Warning;
            });
        }

        /// <summary>Les erreurs de Windows se cherchent en hexadécimal (0x800f081f), les petits codes en décimal.</summary>
        static string Code(int c) => c < 0 ? "0x" + c.ToString("X8") : c.ToString();

        async Task ResetWindowsUpdateAsync()
        {
            var services = new[] { "wuauserv", "bits", "cryptsvc", "msiserver" };
            var net = Runner.Sys("net.exe");
            foreach (var s in services) await Runner.RunAsync(net, "stop " + s + " /y", Write);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var problems = new List<string>();
            foreach (var dir in new[] { Path.Combine(win, "SoftwareDistribution"), Path.Combine(win, "System32", "catroot2") })
            {
                if (!Directory.Exists(dir)) continue;
                string error = null;
                // Un service met parfois quelques secondes à lâcher ses fichiers, ou se relance entre-temps
                for (int i = 0; i < 4; i++)
                {
                    try { Directory.Move(dir, dir + ".old-" + stamp); error = null; break; }
                    catch (Exception ex) { error = ex.Message; }
                    await Runner.RunAsync(net, "stop " + (dir.EndsWith("catroot2") ? "cryptsvc" : "wuauserv") + " /y", null);
                    await Task.Delay(2500);
                }
                if (error == null) Write("Vidé : " + dir + " (l'ancien est gardé à côté, le module Nettoyage le supprime)");
                else { Write("Impossible de vider " + dir + " : " + error); problems.Add(Path.GetFileName(dir)); }
            }
            foreach (var s in Enumerable.Reverse(services)) await Runner.RunAsync(net, "start " + s, Write);
            var wu = await Runner.RunAsync(Runner.Sys("sc.exe"), "query wuauserv", null);
            if (wu != 0) problems.Add("service Windows Update absent");
            Done(problems.Count == 0 ? 0 : 1, "Windows Update réinitialisé : relance une recherche de mises à jour",
                "Réinitialisation incomplète (" + string.Join(", ", problems) + ") : redémarre le PC et recommence");
        }

        async Task ResetNetworkAsync()
        {
            // Une IP fixe ou un DNS d'entreprise doit pouvoir être remis : on garde une trace avant d'effacer
            try
            {
                var file = Path.Combine(Env.DataDir("Rapports"), "Reseau_avant_" + Env.SafeFileName(Environment.MachineName) + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + ".txt");
                var text = await Task.Run(() => Runner.Capture(Runner.Sys("ipconfig.exe"), "/all") + "\r\n" + Runner.Capture(Runner.Sys("netsh.exe"), "interface dump"));
                File.WriteAllText(file, text, new UTF8Encoding(true));
                Write("Réglages actuels gardés dans " + file);
            }
            catch (Exception ex) { Write("Réglages actuels non enregistrés : " + ex.Message); }
            var netsh = Runner.Sys("netsh.exe");
            var winsock = await Runner.RunAsync(netsh, "winsock reset", Write);
            // « int ip reset » renvoie souvent 1 à cause d'une clé protégée par Windows : sans gravité
            await Runner.RunAsync(netsh, "int ip reset", Write);
            await Runner.RunAsync(netsh, "int ipv6 reset", Write);
            await Runner.RunAsync(Runner.Sys("ipconfig.exe"), "/flushdns", Write);
            Done(winsock, "Réseau réinitialisé : redémarre le PC pour finir", "Winsock n'a pas pu être réinitialisé");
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
            if (found.Count == 0) Write("Astuce : si le disque est chiffré par BitLocker, déverrouille-le d'abord (Outils WinPE > BitLocker).");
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
            var (ok, message) = await BootRepair.RepairAsync(win, Write);
            Done(ok ? 0 : 1, message + " : retire la clé et redémarre", message);
        }

        async Task RevertPendingAsync()
        {
            var win = FindOfflineWindows();
            if (win == null) { Write("Aucune installation de Windows trouvée (ou choix annulé)."); Done(1); return; }
            if (!Dialogs.Confirm(FindForm(), "Annuler les mises à jour en attente de " + win + " ?\n\nÀ faire seulement si le PC ne démarre plus depuis une mise à jour. Windows les reproposera plus tard.", true)) { Done(1, "", "Annulé"); return; }
            var code = await Runner.RunAsync(Runner.Sys("dism.exe"), "/Image:" + Path.GetPathRoot(win) + " /Cleanup-Image /RevertPendingActions", Write);
            Done(code, "Mises à jour en attente annulées : retire la clé et redémarre (le premier démarrage est long)", "DISM n'a pas pu annuler les mises à jour");
        }

        async Task OfflineChkdskAsync()
        {
            var win = FindOfflineWindows();
            if (win == null) { Write("Aucune installation de Windows trouvée (ou choix annulé)."); Done(1); return; }
            var drive = win.Substring(0, 2);
            if (!Dialogs.Confirm(FindForm(), "Réparer le système de fichiers de " + drive + " ?\n\nSi le disque fait du bruit ou est noté « Mauvais » dans le module Disques, sauvegarde les données AVANT : chkdsk le fait beaucoup travailler.", true)) { Done(1, "", "Annulé"); return; }
            var code = await Runner.RunAsync(Runner.Sys("chkdsk.exe"), drive + " /f /x", Write);
            Done(code <= 2 ? 0 : code, code == 0 ? "Aucune erreur sur " + drive : "Erreurs corrigées sur " + drive, "chkdsk n'a pas pu tout corriger");
        }

        async Task OfflineSfcAsync()
        {
            var win = FindOfflineWindows();
            if (win == null) { Write("Aucune installation de Windows trouvée (ou choix annulé)."); Done(1); return; }
            var root = Path.GetPathRoot(win);
            Write("Windows trouvé : " + win);
            var all = new StringBuilder();
            var code = await Long(Runner.Sys("sfc.exe"), "/scannow /offbootdir=" + root + " /offwindir=" + win, l => { lock (all) all.AppendLine(l); }, Encoding.Unicode);
            var r = LogRules.ReadSfc(all.ToString());
            Done(r == LogRules.SfcResult.Clean || r == LogRules.SfcResult.Repaired ? 0 : r == LogRules.SfcResult.Unknown ? code : 1,
                r == LogRules.SfcResult.Repaired ? "Fichiers abîmés trouvés et réparés" : "Vérification terminée, rien d'abîmé", "Vérification incomplète ou fichiers non réparés");
        }
    }
}

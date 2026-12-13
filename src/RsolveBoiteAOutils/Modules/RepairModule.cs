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
            b.Click += async (s, e) =>
            {
                if (_busy) { MessageBox.Show(FindForm(), "Une réparation est déjà en cours.", "Rsolve"); return; }
                if (confirm != null && MessageBox.Show(FindForm(), confirm, "Rsolve", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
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
                finally
                {
                    _busy = false;
                }
            };
            c.Controls.Add(Ui.Row(b));
            return c;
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
                if (MessageBox.Show(FindForm(), "La protection du système (points de restauration) est désactivée sur " + SysDrive + ".\n\nL'activer maintenant ? Windows réserve alors un peu de place sur le disque pour les points de restauration.",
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
            if (MessageBox.Show(FindForm(), "Recréer les fichiers de démarrage pour " + win + " ?", "Rsolve", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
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

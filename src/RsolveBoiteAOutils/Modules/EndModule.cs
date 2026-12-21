using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.Disks;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>
    /// Fin d'intervention : retire ce que la boîte à outils a installé ou laissé sur le PC (PawnIO, RTSS,
    /// outils téléchargés, dossiers de travail, clé Rsolve du registre), refait un bilan pour l'état au départ
    /// et range le rapport final dans la fiche du client. On rend un PC propre, sans trace de l'outil.
    /// </summary>
    public class EndModule : ModuleView
    {
        class Item
        {
            public string Name;
            public string Detail;
            public bool On;
            public bool Last;                       // à faire en dernier (le registre garde le suivi des installations)
            public Func<Action<string>, string> Remove;   // null si c'est fait, sinon le message
            public CheckBox Box;
        }

        readonly ScrollPage _page = new ScrollPage();
        readonly VStack _items = new VStack { BackColor = Theme.Surface };
        readonly Label _pcLabel = Ui.Label("", Theme.Bold);
        readonly TextBox _client = Ui.Input();
        readonly TextBox _notes = Ui.Notes();
        readonly CheckBox _finalCheck = Ui.Check("Refaire un bilan pour l'état du PC au départ (le rapport montre ce qui s'est amélioré)", true);
        readonly RButton _finish = new RButton("Terminer l'intervention", true);
        readonly RButton _refresh = new RButton("Actualiser");
        readonly LogBox _console = Ui.Console();
        readonly Label _protection = Ui.Label("", Theme.Body, Theme.Muted, true);
        readonly RButton _encrypt = new RButton("Chiffrer la clé (BitLocker)");
        readonly RButton _moveFolder = new RButton("Changer de dossier");
        readonly RButton _openFolder = new RButton("Ouvrir les fiches");
        List<Item> _list = new List<Item>();
        ClientFiles.Protection _prot;
        bool _busy;

        public override string Title => "Fin d'intervention";

        public EndModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Fin d'intervention", Theme.H1));
            _page.Add(Ui.Muted("Avant de rendre le PC : on retire ce que la boîte à outils a installé ou laissé, puis on range le rapport final dans la fiche du client. Rien d'autre n'est touché."));

            var left = new Card("Ce que la boîte à outils a laissé sur ce PC",
                "Coché : installé ou créé pendant ton passage, retiré par défaut. Décoché : déjà là avant toi (laissé tel quel, sauf si tu le coches).");
            left.Controls.Add(_items);
            left.Controls.Add(Ui.Row(_refresh));
            _page.Add(left);

            var report = new Card("Rapport final", "Repris du Bilan : le nom du client et tes notes se remplissent des deux côtés.");
            report.Controls.Add(_pcLabel);
            _client.Width = 320;
            report.Controls.Add(Ui.Row(Ui.Label("Client :", Theme.Body, Theme.Muted), _client));
            report.Controls.Add(Ui.Label("Ce qui a été fait et conseils (une ligne par point) :", Theme.Body, Theme.Muted));
            report.Controls.Add(_notes);
            report.Controls.Add(_finalCheck);
            report.Controls.Add(Ui.Row(_finish));
            report.Controls.Add(_console);
            _page.Add(report);

            var keyCard = new Card("Tes fiches clients", "Rapports, numéros de série et noms des clients : à protéger comme des données personnelles.");
            keyCard.Controls.Add(_protection);
            keyCard.Controls.Add(Ui.Row(_encrypt, _moveFolder, _openFolder));
            _page.Add(keyCard);

            _client.TextChanged += (s, e) => Session.Client = _client.Text;
            _notes.TextChanged += (s, e) => Session.Notes = _notes.Text;
            Session.Changed += () => Safe(SyncFromSession);

            _refresh.Click += async (s, e) => await RefreshAsync();
            _finish.Click += async (s, e) => await FinishAsync();
            _encrypt.Click += (s, e) => Encrypt();
            _moveFolder.Click += async (s, e) => await MoveFolderAsync();
            _openFolder.Click += (s, e) => Runner.Open(ClientFiles.BaseDir);
        }

        /// <summary>Relu à chaque passage : RTSS ou PawnIO ont pu être installés depuis la dernière fois.</summary>
        public override async void OnShow()
        {
            if (_busy) return;
            SyncFromSession();
            await RefreshAsync();
        }

        void SyncFromSession()
        {
            if (_client.Text != Session.Client) _client.Text = Session.Client;
            if (_notes.Text.Replace("\r", "") != Session.Notes.Replace("\r", "")) _notes.Text = Session.Notes.Replace("\r", "").Replace("\n", Environment.NewLine);
        }

        readonly Dictionary<string, CheckBox> _boxes = new Dictionary<string, CheckBox>();

        void Log(string s) => _console.Line(s);

        // ---------- Inventaire ----------

        async Task RefreshAsync()
        {
            _refresh.Enabled = false;
            var (list, pc, prot) = await Task.Run(() => (Detect(), ClientFiles.Current, ClientFiles.CheckProtection()));
            _list = list;
            _pcLabel.Text = pc.Label;
            _prot = prot;
            _protection.Text = ClientFiles.Advice(prot);
            _protection.ForeColor = prot.Encrypted == true || !prot.Removable ? Theme.Muted : Theme.Warning;
            _encrypt.Visible = prot.Encrypted != true && prot.Removable;

            // Une case déjà décochée le reste
            var off = new HashSet<string>(_boxes.Where(b => !b.Value.Checked).Select(b => b.Key));
            _boxes.Clear();
            _items.SuspendLayout();
            Ui.Empty(_items);
            if (_list.Count == 0) _items.Controls.Add(Ui.Muted("Rien à retirer : la boîte à outils n'a rien laissé sur ce PC."));
            foreach (var it in _list)
            {
                it.Box = Ui.Check(it.Name, it.On && !off.Contains(it.Name));
                _boxes[it.Name] = it.Box;
                it.Box.Font = Theme.Bold;
                _items.Controls.Add(it.Box);
                var d = Ui.Muted(it.Detail);
                d.Margin = new Padding(22, 0, 0, 6);
                _items.Controls.Add(d);
            }
            _items.ResumeLayout();
            _refresh.Enabled = true;
        }

        static string ToolsDir => Perf.ToolBox.Dir;

        /// <summary>Vrai si le dossier est à côté de l'exe (sur la clé) : il y reste pour les PC suivants.</summary>
        static bool NextToApp(string dir)
        {
            try { return BackupJob.IsInside(dir, Env.AppDir); } catch { return true; }
        }

        static List<Item> Detect()
        {
            var list = new List<Item>();

            if (Perf.RtssApp.FindExe() != null)
            {
                var ours = Footprint.InstalledByUs(Footprint.Rtss);
                list.Add(new Item
                {
                    Name = "RivaTuner Statistics Server (overlay en jeu)",
                    Detail = ours ? "Installé pendant ton intervention (module Performances)." : "Était déjà installé (souvent avec MSI Afterburner) : laissé si tu ne le coches pas.",
                    On = ours,
                    Remove = Perf.RtssApp.Uninstall,
                });
            }

            if (Perf.PawnIO.InstalledVersion() != null)
            {
                var ours = Footprint.InstalledByUs(Footprint.PawnIO);
                list.Add(new Item
                {
                    Name = "PawnIO (pilote des capteurs de température)",
                    Detail = ours ? "Installé pendant ton intervention (module Performances)." : "Était déjà installé (utilisé par FanControl, LibreHardwareMonitor…) : laissé si tu ne le coches pas.",
                    On = ours,
                    Remove = log =>
                    {
                        // Le pilote est ouvert tant que les capteurs tournent
                        Perf.HardwareMonitor.Shutdown();
                        log("Désinstallation de PawnIO…");
                        var err = Perf.PawnIO.Uninstall(out var reboot);
                        if (err == null && reboot) log("PawnIO sera complètement retiré au prochain redémarrage.");
                        return err;
                    },
                });
            }

            // Outils téléchargés : sur la clé, ils servent au PC suivant ; ailleurs, ils restent sur le PC du client
            // (seulement un vrai dossier « Rsolve\…\Outils » : jamais le dossier temporaire entier, dernier repli de Env.DataDir)
            var tools = ToolsDir.TrimEnd('\\');
            var isOurs = string.Equals(Path.GetFileName(tools), "Outils", StringComparison.OrdinalIgnoreCase)
                         && tools.IndexOf("\\Rsolve\\", StringComparison.OrdinalIgnoreCase) >= 0;
            if (isOurs && !NextToApp(tools) && Directory.Exists(tools) && Directory.EnumerateFileSystemEntries(tools).Any())
                list.Add(new Item
                {
                    Name = "Outils téléchargés (PresentMon…)",
                    Detail = "Rangés sur ce PC (" + tools + ") parce que la clé n'était pas inscriptible.",
                    On = true,
                    Remove = log => DeleteFolder(tools, log),
                });

            // Dossiers de travail protégés (diskpart, pilotes, PawnIO…) restés après une coupure
            var temp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
            var work = SafeDirs(temp, "rsolve-*");
            if (work.Count > 0)
                list.Add(new Item
                {
                    Name = "Dossiers de travail temporaires (" + work.Count + ")",
                    Detail = "Restés dans " + temp + " après une opération interrompue.",
                    On = true,
                    Remove = log =>
                    {
                        foreach (var d in work) RsolvePilotes.Infra.SecureTemp.Delete(d);
                        var left = SafeDirs(temp, "rsolve-*").Count;
                        return left == 0 ? null : left + " dossier(s) encore utilisé(s), à supprimer après un redémarrage.";
                    },
                });

            // Données de repli dans le profil (clé protégée en écriture) : rapports possibles, donc décoché
            foreach (var dir in new[]
                     {
                         Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rsolve"),
                         Path.Combine(Path.GetTempPath(), "Rsolve"),
                     }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(dir) || BackupJob.IsInside(Env.AppDir, dir)) continue;
                var target = dir;
                list.Add(new Item
                {
                    Name = "Données Rsolve sur ce PC (" + target + ")",
                    Detail = "Créées quand la clé n'était pas inscriptible : elles peuvent contenir des rapports ou des sauvegardes de pilotes. Copie ce qui t'intéresse avant de cocher.",
                    On = false,
                    Remove = log => DeleteFolder(target, log),
                });
            }

            if (Footprint.RegistryPresent())
                list.Add(new Item
                {
                    Name = "Clé Rsolve du registre",
                    Detail = "Empreintes des outils vérifiés et suivi des installations (HKLM\\SOFTWARE\\Rsolve). Retirée en dernier ; ce qu'une autre appli Rsolve y aurait rangé reste en place.",
                    On = true,
                    Last = true,
                    Remove = log => Footprint.RemoveRegistry(),
                });
            return list;
        }

        static List<string> SafeDirs(string parent, string pattern)
        {
            try { return Directory.GetDirectories(parent, pattern).ToList(); }
            catch { return new List<string>(); }
        }

        /// <summary>Supprime un dossier de la boîte à outils sans jamais suivre un lien (jonction) posé dedans.</summary>
        static string DeleteFolder(string dir, Action<string> log)
        {
            try
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) { Directory.Delete(dir, false); return null; }
                foreach (var sub in Directory.GetDirectories(dir))
                {
                    if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) Directory.Delete(sub, false);
                    else DeleteFolder(sub, log);
                }
                foreach (var f in Directory.GetFiles(dir))
                {
                    File.SetAttributes(f, FileAttributes.Normal);
                    File.Delete(f);
                }
                Directory.Delete(dir, false);
                return null;
            }
            catch (Exception ex) { return "suppression incomplète de " + dir + " : " + ex.Message; }
        }

        // ---------- Terminer ----------

        async Task FinishAsync()
        {
            if (_busy) return;
            var running = Operations.Current();
            if (running.Length > 0)
            {
                DarkMessageBox.Show(FindForm(), "Opération en cours : " + string.Join(", ", running) + ".\n\nAttends qu'elle se termine avant de finir l'intervention.", "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            await RefreshAsync();
            var chosen = _list.Where(i => i.Box != null && i.Box.Checked).OrderBy(i => i.Last).ToList();
            var question = chosen.Count == 0
                ? "Terminer l'intervention et créer le rapport final ?"
                : "Terminer l'intervention ?\n\nÀ retirer :\n• " + string.Join("\n• ", chosen.Select(i => i.Name)) + "\n\nPuis création du rapport final dans la fiche du client.";
            if (!Dialogs.Confirm(FindForm(), question)) return;

            _busy = true;
            _finish.Enabled = false;
            _console.Clear();
            try
            {
                // 1. État au départ (avant de couper les capteurs)
                if (_finalCheck.Checked)
                {
                    Log("Bilan de fin d'intervention…");
                    string pcLine = "";
                    var checks = await Task.Run(() => PcChecks.All(out pcLine));
                    Session.SetChecks(checks, pcLine);
                    Log(Check.Headline(checks) + ".");
                }

                // 2. Retrait de ce que la boîte à outils a laissé
                var done = new List<string>();
                var problems = new List<string>();
                foreach (var it in chosen)
                {
                    // Le registre garde le suivi des installations : s'il reste quelque chose à retirer, on le garde pour plus tard
                    if (it.Last && problems.Count > 0) { Log("— " + it.Name + " : gardée tant que tout n'est pas retiré (pour réessayer plus tard)."); continue; }
                    Log("— " + it.Name);
                    var item = it;
                    string err;
                    try { err = await Task.Run(() => item.Remove(Log)); }
                    catch (Exception ex) { err = ex.Message; }
                    if (err == null) { done.Add(it.Name); Log("  Retiré."); }
                    else { problems.Add(it.Name + " : " + err); Log("  " + err); }
                }
                if (chosen.Count > 0)
                    InterventionLog.Add("Fin d'intervention", problems.Count == 0 ? HealthLevel.Good : HealthLevel.Caution,
                        (done.Count > 0 ? "Retiré du PC : " + string.Join(", ", done) + "." : "")
                        + (problems.Count > 0 ? " À finir à la main : " + string.Join(" ; ", problems) + "." : ""));

                // 3. Rapport final dans la fiche du client
                Log("Création du rapport…");
                var file = await Task.Run(() => InterventionReport.Save());
                Log("Rapport rangé dans la fiche du PC : " + file);
                // La séance est finie : la prochaine ouverture sur ce PC en commencera une nouvelle
                if (problems.Count == 0) Session.Close();
                if (ReportSettings.Pdf && !Env.IsWinPE)
                {
                    Log("Création du PDF…");
                    var pdf = await Task.Run(() => ReportSettings.ToPdf(file));
                    if (pdf != null) { Log("PDF : " + pdf); file = pdf; }
                }
                Runner.Open(file);
                if (_prot != null && _prot.Removable && _prot.Encrypted != true)
                    Log("Rappel : " + ClientFiles.Advice(_prot));
            }
            catch (Exception ex)
            {
                Log("Erreur : " + ex.Message);
            }
            finally
            {
                _busy = false;
                _finish.Enabled = true;
                await RefreshAsync();
            }
        }

        // ---------- Protection des fiches ----------

        void Encrypt()
        {
            var p = _prot ?? ClientFiles.CheckProtection();
            if (p.BootKey)
            {
                DarkMessageBox.Show(FindForm(), "Cette clé démarre WinPE : chiffrée, elle ne démarrerait plus.\n\nRange plutôt les fiches clients sur une deuxième clé (ou une partition) chiffrée avec BitLocker, avec « Changer de dossier ».",
                    "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!p.CanEncryptHere)
            {
                DarkMessageBox.Show(FindForm(), "Windows Famille ne sait pas chiffrer une clé (il sait seulement l'ouvrir).\n\nFais-le depuis un PC sous Windows Pro : clic droit sur la clé > Activer BitLocker.",
                    "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!Dialogs.Confirm(FindForm(), "Ouvrir le chiffrement BitLocker pour " + p.Drive + " ?\n\nChoisis un mot de passe solide et garde la clé de récupération ailleurs que sur la clé elle-même (ton compte Microsoft ou un papier rangé)."))
                return;
            Runner.Tool(Runner.Sys("control.exe"), "/name Microsoft.BitLockerDriveEncryption");
        }

        async Task MoveFolderAsync()
        {
            string dir = null;
            try
            {
                using (var dlg = new FolderBrowserDialog { ShowNewFolderButton = true, Description = "Dossier des fiches clients (idéalement sur une clé chiffrée avec BitLocker)" })
                    if (dlg.ShowDialog(FindForm()) == DialogResult.OK) dir = dlg.SelectedPath;
            }
            catch { dir = Dialogs.Text(FindForm(), "Fiches clients", "Dossier des fiches clients :"); }
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            // Racine d'une clé (« F:\ ») : un dossier à soi, pour ne pas mélanger les fiches avec le reste
            if (Path.GetFullPath(dir).TrimEnd('\\').Length <= 2) dir = Path.Combine(dir, "Fiches clients Rsolve");

            var old = ClientFiles.BaseDir;
            if (string.Equals(Path.GetFullPath(old).TrimEnd('\\'), Path.GetFullPath(dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
            if (BackupJob.IsInside(dir, old)) { DarkMessageBox.Show(FindForm(), "Choisis un dossier en dehors du dossier actuel des fiches.", "Rsolve"); return; }
            ClientFiles.SetBaseDir(dir);
            var hasOld = Directory.Exists(old) && Directory.EnumerateDirectories(old).Any();
            if (hasOld && Dialogs.Confirm(FindForm(), "Déplacer les fiches existantes (" + old + ") vers " + dir + " ?\n\nElles ne resteront pas en double sur l'ancien emplacement."))
            {
                _console.Clear();
                Log("Déplacement des fiches…");
                int code;
                using (Operations.Begin("Déplacement des fiches clients"))
                    code = await Runner.RunAsync(Runner.Sys("robocopy.exe"), SafetyRules.QuoteFolder(old) + " " + SafetyRules.QuoteFolder(dir) + " /E /MOVE /XJ /R:1 /W:1 /NP /NFL /NDL", Log);
                Log(code < 8 ? "Fiches déplacées." : "Déplacement incomplet (code " + code + ") : vérifie les deux dossiers.");
            }
            await RefreshAsync();
        }
    }
}

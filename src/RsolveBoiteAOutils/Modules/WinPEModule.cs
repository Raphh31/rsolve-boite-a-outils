using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>
    /// Outils de dépannage : pilotes à chaud, injection de pilotes dans un Windows, BitLocker,
    /// et sous Windows, création de la clé WinPE Rsolve.
    /// </summary>
    public class WinPEModule : ModuleView
    {
        readonly ScrollPage _page = new ScrollPage();
        readonly TextBox _console = Ui.Console();

        public override string Title => Env.IsWinPE ? "Outils WinPE" : "Clé WinPE";

        public WinPEModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label(Title, Theme.H1));

            if (!Env.IsWinPE)
            {
                _page.Add(Ui.Muted("La clé WinPE Rsolve démarre le PC sur un petit Windows de secours qui lance directement la Boîte à outils. "
                                   + "Elle sert quand Windows ne démarre plus, pour sauvegarder les données, cloner un disque ou réparer le démarrage."));
                var make = new Card("Créer la clé WinPE",
                    "1. Installe Windows ADK et son module « Windows PE add-on » (une seule fois).\n"
                    + "2. Clique sur « Préparer le script » : il est enregistré avec cet exe dans un dossier.\n"
                    + "3. Lance-le en administrateur : il fabrique une ISO (pour Ventoy) ou écrit directement sur une clé.");
                var adk = new RButton("Télécharger l'ADK");
                adk.Click += (s, e) => Runner.Open("https://learn.microsoft.com/windows-hardware/get-started/adk-install");
                var prep = new RButton("Préparer le script", true);
                prep.Click += (s, e) => PrepareScript();
                make.Controls.Add(Ui.Row(prep, adk));
                _page.Add(make);
            }
            else
            {
                _page.Add(Ui.Muted("Outils pratiques dans WinPE, où il n'y a ni bureau ni explorateur."));
                var basics = new Card("Outils de base");
                basics.Controls.Add(Ui.Row(
                    Tool("Invite de commandes", () => Runner.Open(Runner.Sys("cmd.exe"))),
                    Tool("Bloc-notes (sert aussi d'explorateur : Fichier > Ouvrir)", () => Runner.Open(Runner.Sys("notepad.exe"))),
                    Tool("Éditeur du registre", () => Runner.Open(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe"))),
                    Tool("Clavier AZERTY", () => Run(Runner.Sys("wpeutil.exe"), "SetKeyboardLayout 040c:0000040c")),
                    Tool("Démarrer le réseau", () => Run(Runner.Sys("wpeutil.exe"), "InitializeNetwork"))));
                basics.Controls.Add(Ui.Row(
                    Tool("Redémarrer", () => { if (Dialogs.Confirm(FindForm(), "Redémarrer le PC ?")) Runner.Open(Runner.Sys("wpeutil.exe"), "reboot"); }),
                    Tool("Éteindre", () => { if (Dialogs.Confirm(FindForm(), "Éteindre le PC ?")) Runner.Open(Runner.Sys("wpeutil.exe"), "shutdown"); })));
                _page.Add(basics);
            }

            var drivers = new Card("Pilotes",
                Env.IsWinPE
                    ? "Disque introuvable (NVMe, RAID, Intel VMD) ou réseau absent ? Charge le pilote (.inf) à chaud. Tu peux aussi injecter un dossier de pilotes dans le Windows installé, pour qu'il redémarre après un changement de carte mère ou de contrôleur."
                    : "Installe d'un coup tous les pilotes d'un dossier (pilotes extraits du site du fabricant, sauvegarde de pilotes…).");
            if (Env.IsWinPE)
            {
                drivers.Controls.Add(Ui.Row(
                    Tool("Charger un pilote (.inf)", LoadDriver),
                    Tool("Injecter un dossier de pilotes dans Windows", () => { var _ = InjectAsync(); })));
            }
            else
            {
                drivers.Controls.Add(Ui.Row(Tool("Installer tous les pilotes d'un dossier", () => { var _ = InstallFolderAsync(); })));
            }
            _page.Add(drivers);

            var bl = new Card("BitLocker",
                "Un disque chiffré par BitLocker est illisible sans sa clé de récupération (48 chiffres, à retrouver sur account.microsoft.com/devices/recoverykey avec le compte du client).");
            bl.Controls.Add(Ui.Row(
                Tool("État du chiffrement", () => Run(Runner.Sys("manage-bde.exe"), "-status")),
                Tool("Déverrouiller un lecteur", () => { var _ = UnlockAsync(); })));
            _page.Add(bl);

            var log = new Card("Journal");
            log.Controls.Add(_console);
            _page.Add(log);
        }

        RButton Tool(string text, Action a)
        {
            var b = new RButton(text);
            b.Click += (s, e) => a();
            return b;
        }

        void Log(string s) => Safe(() => _console.AppendText(s + Environment.NewLine));

        void Run(string exe, string args)
        {
            Log("> " + Path.GetFileName(exe) + " " + args);
            var _ = Runner.RunAsync(exe, args, Log);
        }

        void PrepareScript()
        {
            string folder = null;
            try
            {
                using (var dlg = new FolderBrowserDialog { Description = "Dossier où préparer la clé WinPE (le script et l'exe y seront copiés)" })
                    if (dlg.ShowDialog(FindForm()) == DialogResult.OK) folder = dlg.SelectedPath;
            }
            catch { folder = Dialogs.Text(FindForm(), "Dossier", "Dossier de destination :", @"C:\RsolveWinPE-script"); }
            if (string.IsNullOrEmpty(folder)) return;
            try
            {
                Directory.CreateDirectory(folder);
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Rsolve.Creer-cle-WinPE.ps1"))
                using (var f = File.Create(Path.Combine(folder, "Creer-cle-WinPE.ps1")))
                    s.CopyTo(f);
                File.Copy(Assembly.GetExecutingAssembly().Location, Path.Combine(folder, "RsolveBoiteAOutils.exe"), true);
                File.WriteAllText(Path.Combine(folder, "LANCER.cmd"),
                    "@echo off\r\ncd /d \"%~dp0\"\r\npowershell -NoProfile -ExecutionPolicy Bypass -File \"%~dp0Creer-cle-WinPE.ps1\"\r\npause\r\n");
                Log("Script prêt dans " + folder + " : fais un clic droit sur LANCER.cmd > Exécuter en tant qu'administrateur (crée une ISO). "
                    + "Pour écrire directement sur une clé : ouvre PowerShell en admin et tape .\\Creer-cle-WinPE.ps1 -Cle E");
                Runner.Open(folder);
            }
            catch (Exception ex) { Log("Préparation impossible : " + ex.Message); }
        }

        void LoadDriver()
        {
            try
            {
                using (var dlg = new OpenFileDialog { Filter = "Pilote (*.inf)|*.inf", Title = "Pilote à charger" })
                    if (dlg.ShowDialog(FindForm()) == DialogResult.OK) Run(Runner.Sys("drvload.exe"), "\"" + dlg.FileName + "\"");
            }
            catch
            {
                var p = Dialogs.Text(FindForm(), "Charger un pilote", "Chemin du fichier .inf :", "");
                if (!string.IsNullOrEmpty(p)) Run(Runner.Sys("drvload.exe"), "\"" + p + "\"");
            }
        }

        string PickFolder(string title)
        {
            try
            {
                using (var dlg = new FolderBrowserDialog { Description = title })
                    return dlg.ShowDialog(FindForm()) == DialogResult.OK ? dlg.SelectedPath : null;
            }
            catch { return Dialogs.Text(FindForm(), "Dossier", title, ""); }
        }

        async Task InjectAsync()
        {
            var wins = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed && !d.Name.StartsWith("X", StringComparison.OrdinalIgnoreCase)
                                                        && File.Exists(Path.Combine(d.Name, "Windows", "System32", "config", "SYSTEM")))
                .Select(d => d.Name).ToArray();
            if (wins.Length == 0) { Log("Aucun Windows trouvé sur les disques."); return; }
            var target = Dialogs.Choice(FindForm(), "Injecter des pilotes", "Windows cible :", wins);
            if (target == null) return;
            var folder = PickFolder("Dossier contenant les pilotes (.inf, sous-dossiers compris)");
            if (string.IsNullOrEmpty(folder)) return;
            Log("> Injection des pilotes de " + folder + " dans " + target);
            var code = await Runner.RunAsync(Runner.Sys("dism.exe"), "/Image:" + target + " /Add-Driver /Driver:\"" + folder + "\" /Recurse", Log);
            Log(code == 0 ? "Pilotes injectés : ils seront utilisés au prochain démarrage de Windows." : "Injection terminée avec des erreurs (code " + code + ").");
        }

        async Task InstallFolderAsync()
        {
            var folder = PickFolder("Dossier contenant les pilotes (.inf, sous-dossiers compris)");
            if (string.IsNullOrEmpty(folder)) return;
            Log("> Installation des pilotes de " + folder);
            var code = await Runner.RunAsync(Runner.Sys("pnputil.exe"), "/add-driver \"" + Path.Combine(folder, "*.inf") + "\" /subdirs /install", Log);
            Log(code == 0 || code == 3010 ? "Pilotes installés" + (code == 3010 ? " (redémarrage requis)." : ".") : "Terminé (code " + code + ").");
        }

        async Task UnlockAsync()
        {
            var letter = (Dialogs.Text(FindForm(), "BitLocker", "Lettre du lecteur chiffré :", "C") ?? "").Trim().TrimEnd(':', '\\');
            if (letter.Length == 0) return;
            if (letter.Length != 1 || !char.IsLetter(letter[0])) { Log("Lettre de lecteur invalide."); return; }
            var key = Dialogs.Text(FindForm(), "BitLocker", "Clé de récupération (48 chiffres, avec ou sans tirets) :", "");
            if (string.IsNullOrEmpty(key)) return;
            // On ne garde que les chiffres et on remet le format attendu par manage-bde (8 groupes de 6)
            var digits = new string(key.Where(char.IsDigit).ToArray());
            if (digits.Length != 48) { Log("La clé doit contenir 48 chiffres (" + digits.Length + " saisis)."); return; }
            var formatted = string.Join("-", Enumerable.Range(0, 8).Select(i => digits.Substring(i * 6, 6)));
            var l = letter.ToUpperInvariant();
            Log("> Déverrouillage de " + l + ":");
            var code = await Runner.RunAsync(Runner.Sys("manage-bde.exe"), "-unlock " + l + ": -RecoveryPassword " + formatted, Log);
            Log(code == 0 ? "Lecteur déverrouillé." : "Échec du déverrouillage (clé incorrecte ?).");
        }
    }
}

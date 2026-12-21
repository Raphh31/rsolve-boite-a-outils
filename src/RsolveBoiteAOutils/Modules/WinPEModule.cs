using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.Disks;
using Rsolve.UI;
using SecureTemp = RsolvePilotes.Infra.SecureTemp;

namespace Rsolve.Modules
{
    /// <summary>
    /// Outils de dépannage : pilotes à chaud, injection de pilotes dans un Windows, BitLocker,
    /// et sous Windows, création de la clé WinPE Rsolve.
    /// </summary>
    public class WinPEModule : ModuleView
    {
        readonly ScrollPage _page = new ScrollPage();
        readonly LogBox _console = Ui.Console();

        public override string Title => Env.IsWinPE ? "Outils WinPE" : "Clé WinPE";

        public WinPEModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label(Title, Theme.H1));

            if (!Env.IsWinPE)
            {
                _page.Add(Ui.Muted("La clé WinPE Rsolve démarre le PC sur un petit Windows de secours qui lance directement la Boîte à outils. "
                                   + "Elle sert quand Windows ne démarre plus, pour sauvegarder les données, cloner un disque ou réparer le démarrage."));
                _page.Add(MakeCard());
            }
            else
            {
                _page.Add(Ui.Muted("Outils pratiques dans WinPE, où il n'y a ni bureau ni explorateur."));
                var basics = new Card("Outils de base");
                basics.Controls.Add(Ui.Row(
                    Tool("Invite de commandes", () => Runner.Tool(Runner.Sys("cmd.exe"))),
                    Tool("Bloc-notes (sert aussi d'explorateur : Fichier > Ouvrir)", () => Runner.Tool(Runner.Sys("notepad.exe"))),
                    Tool("Éditeur du registre", () => Runner.Tool(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe"))),
                    Tool("Clavier AZERTY", () => Run(Runner.Sys("wpeutil.exe"), "SetKeyboardLayout 040c:0000040c")),
                    Tool("Démarrer le réseau", () => Run(Runner.Sys("wpeutil.exe"), "InitializeNetwork"))));
                basics.Controls.Add(Ui.Row(
                    Tool("Redémarrer", () => { if (Dialogs.Confirm(FindForm(), "Redémarrer le PC ?")) Runner.Tool(Runner.Sys("wpeutil.exe"), "reboot"); }),
                    Tool("Éteindre", () => { if (Dialogs.Confirm(FindForm(), "Éteindre le PC ?")) Runner.Tool(Runner.Sys("wpeutil.exe"), "shutdown"); })));
                _page.Add(basics);
                _page.Add(DataCard());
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

        void Log(string s) => _console.Line(s);

        void Run(string exe, string args)
        {
            Log("> " + Path.GetFileName(exe) + " " + args);
            var _ = Runner.RunAsync(exe, args, Log);
        }

        // ---------- Clé USB (sous Windows) ----------

        readonly Pill _adkState = new Pill("ADK", Theme.Muted, Theme.Surface2);
        readonly Pill _peState = new Pill("Module WinPE", Theme.Muted, Theme.Surface2);
        readonly RButton _install = new RButton("1. Installer les outils Microsoft", true);
        readonly RButton _toKey = new RButton("2. Écrire sur une clé USB…");
        readonly RButton _toIso = new RButton("2. Créer une ISO (Ventoy)…");
        readonly CheckBox _withDrivers = Ui.Check("Ajouter les pilotes de stockage et de réseau de ce PC");
        bool _busy;

        static string Adk => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Windows Kits\10\Assessment and Deployment Kit");
        static bool HasAdk => File.Exists(Path.Combine(Adk, @"Deployment Tools\DandISetEnv.bat"));
        static bool HasPe => Directory.Exists(Path.Combine(Adk, @"Windows Preinstallation Environment\amd64\WinPE_OCs"));

        Card MakeCard()
        {
            var c = new Card("Créer la clé WinPE",
                "Tout se fait d'ici : la boîte à outils installe les outils de Microsoft (une seule fois, environ 2 Go), prépare un petit Windows de secours en français avec tout dedans, puis l'écrit sur une clé. "
                + "Sur une clé de 8 Go ou plus, une deuxième partition garde tes fiches clients, rapports et sauvegardes. Compte 10 à 15 minutes.");
            c.Controls.Add(Ui.Row(_adkState, _peState));
            c.Controls.Add(Ui.Row(_install, _toKey, _toIso));
            _tips.SetToolTip(_withDrivers, "Utile si tu dépannes surtout des PC du même modèle, ou si un disque NVMe / RAID n'apparaît pas dans WinPE.");
            c.Controls.Add(_withDrivers);
            var script = new RButton("Garder le script dans un dossier");
            _tips.SetToolTip(script, "Pour créer la clé depuis un autre PC, sans la boîte à outils.");
            script.Click += (s, e) => PrepareScript();
            c.Controls.Add(Ui.Row(script));
            _install.Click += async (s, e) => await Guard("Installation des outils WinPE", InstallAdkAsync);
            _toKey.Click += async (s, e) => await Guard("Création de la clé WinPE", ToKeyAsync);
            _toIso.Click += async (s, e) => await Guard("Création de l'ISO WinPE", ToIsoAsync);
            return c;
        }

        readonly ToolTip _tips = Ui.Tips();

        public override void OnShow()
        {
            if (Env.IsWinPE || _busy) return;
            bool adk = HasAdk, pe = HasPe;
            _adkState.Set(adk ? "ADK installé" : "ADK absent", adk ? Theme.Success : Theme.Warning, Pill.SoftOf(adk ? Theme.Success : Theme.Warning));
            _peState.Set(pe ? "Module WinPE installé" : "Module WinPE absent", pe ? Theme.Success : Theme.Warning, Pill.SoftOf(pe ? Theme.Success : Theme.Warning));
            _install.Enabled = !(adk && pe);
            _install.Primary = _install.Enabled;
            _toKey.Enabled = _toIso.Enabled = adk && pe;
            _toKey.Primary = _toKey.Enabled;
        }

        async Task Guard(string name, Func<Task<string>> action)
        {
            if (_busy) return;
            _busy = true;
            _install.Enabled = _toKey.Enabled = _toIso.Enabled = false;
            try
            {
                var done = await action();
                if (done != null) Log(done);
            }
            catch (Exception ex) { Log("Erreur : " + ex.Message); DarkMessageBox.Show(FindForm(), name + " : " + ex.Message, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            finally { _busy = false; OnShow(); }
        }

        /// <summary>
        /// ADK et module WinPE dans la même version (des versions différentes ne s'entendent pas), avec les installateurs de Microsoft
        /// (signature vérifiée), sinon la page de Microsoft. Pas par winget : sa fiche ne correspond plus aux fichiers de Microsoft,
        /// l'installation s'arrête sur une erreur d'empreinte.
        /// </summary>
        async Task<string> InstallAdkAsync()
        {
            if (!Dialogs.Confirm(FindForm(), "Installer Windows ADK et son module WinPE (Microsoft, environ 2 Go) sur ce PC ?\n\nÀ faire sur TON PC, pas chez un client.")) return null;
            using (Operations.Begin("Installation des outils WinPE"))
                foreach (var (name, url, option, ok) in new (string, string, string, Func<bool>)[]
                         {
                             ("Windows ADK", "https://go.microsoft.com/fwlink/?linkid=2289980", "OptionId.DeploymentTools", () => HasAdk),
                             ("Module WinPE", "https://go.microsoft.com/fwlink/?linkid=2289981", "OptionId.WindowsPreinstallationEnvironment", () => HasPe),
                         })
                {
                    if (ok()) continue;
                    string problem;
                    var dir = SecureTemp.NewDirectory("rsolve-adk");
                    try
                    {
                        var exe = Path.Combine(dir, "installer.exe");
                        Log("> " + name + " : téléchargement chez Microsoft");
                        await Task.Run(() => Rsolve.Perf.ToolBox.Download(url, exe));
                        if (!RsolvePilotes.Infra.Authenticode.IsSignedBy(exe, "Microsoft Corporation")) problem = "le fichier téléchargé n'est pas signé par Microsoft, il n'a pas été lancé";
                        else
                        {
                            Log("> " + name + " : installation (quelques minutes, sans fenêtre)");
                            var code = await Runner.RunAsync(exe, "/quiet /norestart /ceip off /features " + option, Log);
                            problem = "l'installateur s'est arrêté (code " + code + ")";
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { problem = ex.Message; }
                    finally { SecureTemp.Delete(dir); }
                    if (ok()) { Log(name + " installé."); continue; }
                    Runner.Open("https://learn.microsoft.com/windows-hardware/get-started/adk-install");
                    throw new Exception(name + " : " + problem + ".\n\nLa page de Microsoft s'ouvre : installe l'ADK (cocher « Deployment Tools ») puis « Windows PE add-on », de la même version.");
                }
            return "Outils installés. Tu peux créer la clé.";
        }

        async Task<string> ToKeyAsync()
        {
            var disks = (await Task.Run(() => PartitionService.Read()))
                .Where(d => d.Bus == "USB" && !d.HoldsWindows && d.Size < 600L * 1000 * 1000 * 1000 && d.Parts.Any(p => p.Letter != '\0') && !d.Parts.Any(p => p.Letter != '\0' && Env.IsOwnDrive(p.Letter))).ToList();
            if (disks.Count == 0)
            {
                DarkMessageBox.Show(FindForm(), "Aucune clé USB utilisable.\n\nBranche une clé (8 Go ou plus, c'est mieux). La clé d'où tourne la boîte à outils n'est jamais proposée : lance l'appli depuis ton PC pour l'utiliser. "
                    + "Une clé neuve sans partition doit d'abord être formatée.", "Rsolve");
                return null;
            }
            string Desc(DiskLayout d) => d.Name + " · " + Fmt.Size(d.Size) + " · " + string.Join(" ", d.Parts.Where(p => p.Letter != '\0').Select(p => p.Letter + ": " + p.Label));
            var pick = Dialogs.Choice(FindForm(), "Clé WinPE", "Clé à utiliser (elle sera entièrement effacée) :", disks.Select(Desc).ToArray());
            if (pick == null) return null;
            var disk = disks.First(d => Desc(d) == pick);
            var letter = disk.Parts.First(p => p.Letter != '\0').Letter;
            if (!Dialogs.ConfirmTyped(FindForm(), "TOUT ce qui est sur « " + disk.Name + " » (" + Fmt.Size(disk.Size) + ", " + string.Join(" ", disk.Parts.Where(p => p.Letter != '\0').Select(p => p.Letter + ":")) + ") va être effacé."
                    + PartitionService.ContentWarning(letter), "EFFACER " + letter)) return null;
            await RunScriptAsync("Création de la clé WinPE", "-Cle " + letter + " -Oui");
            DarkMessageBox.Show(FindForm(), "Clé prête.\n\nPour démarrer dessus : allume le PC en appuyant plusieurs fois sur F12, F11, F8, F9 ou Échap selon la marque, et choisis la clé. "
                + "Teste-la une fois chez toi avant d'en avoir besoin chez un client.", "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return "Clé WinPE créée.";
        }

        async Task<string> ToIsoAsync()
        {
            var folder = PathPicker.Folder(FindForm(), "Où enregistrer l'ISO (par exemple ta clé Ventoy)");
            if (folder == null) return null;
            var iso = Path.Combine(folder, "Rsolve-WinPE.iso");
            if (File.Exists(iso) && !Dialogs.Confirm(FindForm(), "Rsolve-WinPE.iso existe déjà ici. La remplacer ?")) return null;
            await RunScriptAsync("Création de l'ISO WinPE", "-Iso \"" + iso + "\"");
            Runner.Open("explorer.exe", "/select,\"" + iso + "\"");
            return "ISO créée : " + iso;
        }

        /// <summary>Lance Creer-cle-WinPE.ps1 (intégré à l'exe) depuis un dossier protégé, avec sa sortie dans le journal.</summary>
        async Task RunScriptAsync(string name, string args)
        {
            var dir = SecureTemp.NewDirectory("rsolve-winpe");
            try
            {
                var script = Path.Combine(dir, "Creer-cle-WinPE.ps1");
                WriteScript(script);
                string drivers = "";
                using (Operations.Begin(name))
                {
                    if (_withDrivers.Checked)
                    {
                        Log("> Copie des pilotes de stockage et de réseau de ce PC");
                        var into = Path.Combine(dir, "pilotes");
                        var n = await Task.Run(() => ExportDrivers(into));
                        Log(n + " pilote(s) ajouté(s).");
                        if (n > 0) drivers = " -Pilotes \"" + into + "\"";
                    }
                    string last = "";
                    var code = await Runner.RunAsync(Runner.Sys(@"WindowsPowerShell\v1.0\powershell.exe"),
                        "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; & '" + script + "' -Exe '" + Assembly.GetExecutingAssembly().Location.Replace("'", "''") + "' "
                        + args.Replace("\"", "'") + drivers.Replace("\"", "'") + "; exit $LASTEXITCODE\"",
                        l => { Log(l); if (l.StartsWith("ERREUR")) last = l; }, System.Text.Encoding.UTF8);
                    if (code != 0) throw new Exception(last.Length > 0 ? last.Substring(last.IndexOf(':') + 1).Trim() : "échec (code " + code + "), voir le journal.");
                }
            }
            finally { SecureTemp.Delete(dir); }
        }

        /// <summary>Pilotes ajoutés (non Microsoft) des contrôleurs de disque et des cartes réseau de ce PC.</summary>
        static int ExportDrivers(string into)
        {
            Directory.CreateDirectory(into);
            var infs = Wmi.Query("SELECT InfName, DeviceClass FROM Win32_PnPSignedDriver WHERE DeviceClass='SCSIADAPTER' OR DeviceClass='HDC' OR DeviceClass='NET'")
                .Where(d => Wmi.Str(d, "InfName").StartsWith("oem", StringComparison.OrdinalIgnoreCase))
                .Select(d => Wmi.Str(d, "InfName")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            int n = 0;
            foreach (var inf in infs)
            {
                var dir = Path.Combine(into, Path.GetFileNameWithoutExtension(inf));
                Directory.CreateDirectory(dir);
                Runner.Capture(Runner.Sys("pnputil.exe"), "/export-driver " + inf + " \"" + dir + "\"");
                if (Directory.GetFiles(dir, "*.inf", SearchOption.AllDirectories).Length > 0) n++;
            }
            return n;
        }

        static void WriteScript(string file)
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Rsolve.Creer-cle-WinPE.ps1"))
            using (var f = File.Create(file))
                s.CopyTo(f);
        }

        void PrepareScript()
        {
            var folder = PathPicker.Folder(FindForm(), "Dossier où copier le script et la boîte à outils");
            if (string.IsNullOrEmpty(folder)) return;
            try
            {
                Directory.CreateDirectory(folder);
                WriteScript(Path.Combine(folder, "Creer-cle-WinPE.ps1"));
                File.Copy(Assembly.GetExecutingAssembly().Location, Path.Combine(folder, "RsolveBoiteAOutils.exe"), true);
                File.WriteAllText(Path.Combine(folder, "LANCER.cmd"),
                    "@echo off\r\ncd /d \"%~dp0\"\r\npowershell -NoProfile -ExecutionPolicy Bypass -File \"%~dp0Creer-cle-WinPE.ps1\"\r\npause\r\n");
                Log("Script prêt dans " + folder + " : clic droit sur LANCER.cmd > Exécuter en tant qu'administrateur (crée une ISO).");
                Runner.Open(folder);
            }
            catch (Exception ex) { Log("Préparation impossible : " + ex.Message); }
        }

        // ---------- Où ranger les fiches et rapports (dans WinPE) ----------

        Card DataCard()
        {
            var c = new Card("Où sont rangés les fiches et les rapports");
            var where = Ui.Label("", Theme.Body, Theme.Text, true);
            void Refresh()
            {
                where.Text = Env.DataIsVolatile
                    ? "Aucune clé reconnue : ce que tu enregistres est dans la mémoire du PC et sera PERDU au redémarrage. Choisis le lecteur de ta clé."
                    : "Tout est rangé dans " + Env.DataDir("Clients") + ".";
                where.ForeColor = Env.DataIsVolatile ? Theme.Danger : Theme.Text;
            }
            var pick = new RButton("Choisir un lecteur…");
            pick.Click += (s, e) =>
            {
                var drives = Env.WritableDrives();
                if (drives.Length == 0) { DarkMessageBox.Show(FindForm(), "Aucun lecteur trouvé. Branche ta clé.", "Rsolve"); return; }
                string Desc(string l) { try { var d = new DriveInfo(l); return l + "  " + d.VolumeLabel + " (" + Fmt.Size(d.TotalSize) + ")"; } catch { return l; } }
                var choice = Dialogs.Choice(FindForm(), "Lecteur", "Lecteur où ranger les fiches, rapports et réglages (ta clé, pas un disque du client) :", drives.Select(Desc).ToArray());
                if (choice == null) return;
                Env.UseDrive(choice);
                Refresh();
            };
            c.Controls.Add(where);
            c.Controls.Add(Ui.Row(pick));
            Refresh();
            return c;
        }

        // ---------- Pilotes ----------

        void LoadDriver()
        {
            var p = PathPicker.File(FindForm(), "Pilote à charger", ".inf");
            if (p != null) Run(Runner.Sys("drvload.exe"), "\"" + p + "\"");
        }

        string PickFolder(string title) => PathPicker.Folder(FindForm(), title);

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
            InterventionLog.Add("Pilotes", code == 0 ? HealthLevel.Good : HealthLevel.Caution, "Pilotes de " + folder + " ajoutés au Windows de " + target + (code == 0 ? "." : " : terminé avec des erreurs."));
            Log(code == 0 ? "Pilotes injectés : ils seront utilisés au prochain démarrage de Windows." : "Injection terminée avec des erreurs (code " + code + ").");
        }

        async Task InstallFolderAsync()
        {
            var folder = PickFolder("Dossier contenant les pilotes (.inf, sous-dossiers compris)");
            if (string.IsNullOrEmpty(folder)) return;
            Log("> Installation des pilotes de " + folder);
            var code = await Runner.RunAsync(Runner.Sys("pnputil.exe"), "/add-driver \"" + Path.Combine(folder, "*.inf") + "\" /subdirs /install", Log);
            InterventionLog.Add("Pilotes", code == 0 || code == 3010 ? HealthLevel.Good : HealthLevel.Caution, "Installation des pilotes du dossier " + folder + (code == 0 || code == 3010 ? "." : " : code " + code + "."));
            Log(code == 0 || code == 3010 ? "Pilotes installés" + (code == 3010 ? " (redémarrage requis)." : ".") : "Terminé (code " + code + ").");
        }

        /// <summary>« C:  verrouillé · identifiant de clé 1A2B3C4D »</summary>
        static string[] EncryptedDrives()
        {
            var list = new List<string>();
            try
            {
                foreach (System.Management.ManagementObject v in Wmi.Query("SELECT * FROM Win32_EncryptableVolume", @"root\CIMV2\Security\MicrosoftVolumeEncryption"))
                {
                    var letter = Wmi.Str(v, "DriveLetter");
                    if (letter.Length == 0) continue;
                    var state = "";
                    try { state = Convert.ToInt64(v.InvokeMethod("GetLockStatus", null, null)?["LockStatus"] ?? 0) == 1 ? "verrouillé" : "déverrouillé"; } catch { }
                    if (state != "verrouillé" && (Wmi.Long(v, "ConversionStatus") ?? 0) == 0) continue;
                    var id = "";
                    try
                    {
                        using (var p = v.GetMethodParameters("GetKeyProtectors"))
                        {
                            p["KeyProtectorType"] = 3;   // mot de passe numérique (48 chiffres)
                            if (v.InvokeMethod("GetKeyProtectors", p, null)?["VolumeKeyProtectorID"] is string[] ids && ids.Length > 0) id = ids[0].Trim('{', '}').Split('-')[0];
                        }
                    }
                    catch { }
                    list.Add(letter + "  " + state + (id.Length > 0 ? " · identifiant de clé " + id : ""));
                }
            }
            catch { }
            return list.OrderByDescending(x => x.Contains(" verrouillé")).ToArray();
        }

        async Task UnlockAsync()
        {
            // Seulement les lecteurs chiffrés, avec leur identifiant de clé : c'est lui qu'on cherche dans le compte Microsoft
            var locked = await Task.Run(() => EncryptedDrives());
            if (locked.Length == 0) { DarkMessageBox.Show(FindForm(), "Aucun lecteur chiffré par BitLocker trouvé.", "Rsolve"); return; }
            var choice = locked.Length == 1 ? locked[0] : Dialogs.Choice(FindForm(), "BitLocker", "Lecteur à déverrouiller :", locked);
            if (choice == null) return;
            var letter = choice.Substring(0, 1);
            var key = Dialogs.Text(FindForm(), "BitLocker", choice + "\n\nClé de récupération (48 chiffres, avec ou sans tirets). Le client la trouve sur aka.ms/myrecoverykey, en face de cet identifiant :", "");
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

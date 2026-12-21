using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.Disks;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>
    /// Image de partition (capture / restauration via DISM) et clonage d'un disque entier secteur par secteur.
    /// Pensé pour WinPE : Windows ne tourne pas sur les disques qu'on copie.
    /// </summary>
    public class ImageModule : ModuleView
    {
        readonly ScrollPage _page = new ScrollPage();
        readonly LogBox _console = Ui.Console();
        readonly ProgressBar _progress = new ProgressBar { Height = 10, Style = ProgressBarStyle.Continuous };
        readonly Label _progressText = Ui.Muted("");
        CancellationTokenSource _cts;
        bool _busy;

        public override string Title => "Image et clonage";

        public ImageModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Image et clonage", Theme.H1));
            _page.Add(Ui.Muted(Env.IsWinPE
                ? "Tu es dans WinPE : Windows ne tourne pas, tu peux capturer, restaurer et cloner son disque sans risque de fichiers verrouillés."
                : "Depuis Windows, seules les partitions de données peuvent être capturées ou clonées. Pour le disque de Windows, démarre sur la clé WinPE Rsolve."));

            var capture = new Card("Capturer une partition dans un fichier image",
                "Crée un fichier .wim (compressé) avec tout le contenu d'une partition, par exemple C: avant une grosse intervention. Le fichier va sur un autre disque.");
            var capBtn = new RButton("Capturer…", true);
            capBtn.Click += async (s, e) => await Guard("Capture d'image", CaptureAsync);
            capture.Controls.Add(Ui.Row(capBtn));
            _page.Add(capture);

            var apply = new RButton("Restaurer…", true);
            apply.Click += async (s, e) => await Guard("Restauration d'image", ApplyAsync);
            var restore = new Card("Restaurer une image sur une partition",
                "Remet le contenu d'un fichier .wim sur une partition (formatée avant). Pour une partition Windows, les fichiers de démarrage sont recréés.");
            restore.Controls.Add(Ui.Row(apply));
            _page.Add(restore);

            var cloneBtn = new RButton("Cloner…", true);
            cloneBtn.Click += async (s, e) => await Guard("Clonage de disque", CloneAsync);
            var clone = new Card("Cloner un disque entier",
                "Copie Windows, les logiciels et les données sur un autre disque, plus grand ou plus petit : idéal pour passer d'un disque dur à un SSD. Seules les zones utilisées sont copiées, "
                + "et la partition principale s'agrandit pour remplir le nouveau disque. L'ancien disque n'est pas modifié ; le nouveau est entièrement effacé.");
            clone.Controls.Add(Ui.Row(cloneBtn));
            _page.Add(clone);

            _run = new Card("Progression") { Visible = false };
            _stop.Click += (s, e) => { _stop.Enabled = false; _progressText.Text = "Arrêt en cours…"; _cts?.Cancel(); };
            _run.Controls.Add(_progress);
            _run.Controls.Add(_progressText);
            _run.Controls.Add(Ui.Row(_stop));
            _run.Controls.Add(_console);
            _page.Add(_run);
        }

        Card _run;
        readonly RButton _stop = new RButton("Arrêter");

        async Task Guard(string name, Func<Task> action)
        {
            if (_busy) { DarkMessageBox.Show(FindForm(), "Une opération est déjà en cours.", "Rsolve"); return; }
            _busy = true;
            _cts = new CancellationTokenSource();
            _title = name;
            try { await action(); }
            catch (Exception ex)
            {
                Log("Erreur : " + ex.Message);
                _progressText.Text = "Arrêté sur une erreur : " + ex.Message;
                if (_op != null) InterventionLog.Add(name, HealthLevel.Bad, "Échec : " + ex.Message);
            }
            finally
            {
                _busy = false;
                _op?.Dispose();
                _op = null;
                _stop.Enabled = false;
            }
        }

        string _title;
        IDisposable _op;

        /// <summary>À partir d'ici, on travaille vraiment (après les questions) : carte de progression, veille bloquée, bouton Arrêter.</summary>
        void Working()
        {
            if (_op == null) _op = Operations.Begin(_title);
            _run.Visible = true;
            _stop.Enabled = true;
            _progress.Value = 0;
            _progressText.Text = "";
            _console.Clear();
            BeginInvoke((Action)(() => _page.ScrollTo(_run)));
        }

        void Log(string s) => _console.Line(s);

        void Progress(double pct, string text) => Safe(() =>
        {
            _progress.Value = Math.Max(0, Math.Min(100, (int)pct));
            _progressText.Text = text;
        });

        static string SysLetter => Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows) ?? "C:\\")?.Substring(0, 1) ?? "C";

        static string[] Volumes()
            => DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed || d.IsReady && d.DriveType == DriveType.Removable)
                .Where(d => !(Env.IsWinPE && d.Name.StartsWith("X", StringComparison.OrdinalIgnoreCase)))
                .Select(d => d.Name.Substring(0, 2) + "  " + SafeLabel(d) + "  (" + Fmt.Size(d.TotalSize) + ", " + Fmt.Size(d.TotalSize - d.TotalFreeSpace) + " utilisés)")
                .ToArray();

        static string SafeLabel(DriveInfo d) { try { return d.VolumeLabel; } catch { return ""; } }

        static long UsedBytes(string letter)
        {
            try { var d = new DriveInfo(letter); return d.TotalSize - d.TotalFreeSpace; } catch { return 0; }
        }

        static long FreeBytes(string letter)
        {
            try { return new DriveInfo(letter).AvailableFreeSpace; } catch { return 0; }
        }

        // ---------- Capture ----------

        async Task CaptureAsync()
        {
            var vols = Volumes();
            var src = Dialogs.Choice(FindForm(), "Capturer", "Partition à capturer :", vols);
            if (src == null) return;
            var letter = src.Substring(0, 1);
            if (!Env.IsWinPE && letter.Equals(SysLetter, StringComparison.OrdinalIgnoreCase))
            {
                DarkMessageBox.Show(FindForm(), "C'est la partition de Windows en cours : sa capture doit se faire depuis la clé WinPE Rsolve.", "Rsolve");
                return;
            }
            var dstVol = Dialogs.Choice(FindForm(), "Capturer", "Disque où enregistrer l'image (pas le même) :", vols.Where(v => !v.StartsWith(letter)).ToArray());
            if (dstVol == null) return;
            var name = Dialogs.Text(FindForm(), "Capturer", "Nom de l'image :", "Image_" + letter + "_" + DateTime.Now.ToString("yyyy-MM-dd"));
            if (string.IsNullOrEmpty(name)) return;
            // Une image .wim « fast » fait en général 50 à 70 % des données : on prévient si la place risque de manquer
            var need = (long)(UsedBytes(letter) * 0.7);
            if (FreeBytes(dstVol.Substring(0, 1)) < need &&
                !Dialogs.Confirm(FindForm(), "Il risque de manquer de place sur " + dstVol.Substring(0, 2) + " (environ " + Fmt.Size(need) + " nécessaires, "
                                            + Fmt.Size(FreeBytes(dstVol.Substring(0, 1))) + " libres). Continuer quand même ?")) return;
            if (IsFat(dstVol.Substring(0, 1)) && need > 4L * 1000 * 1000 * 1000)
            {
                DarkMessageBox.Show(FindForm(), dstVol.Substring(0, 2) + " est en FAT32 : un fichier ne peut pas y dépasser 4 Go, et l'image fera environ " + Fmt.Size(need) + ".\n\nChoisis un disque en NTFS ou exFAT.", "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var folder = Path.Combine(dstVol.Substring(0, 2) + "\\", "Images Rsolve");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, Env.SafeFileName(name) + ".wim");
            if (File.Exists(file) && !Dialogs.Confirm(FindForm(), Path.GetFileName(file) + " existe déjà. La remplacer ?", true)) return;
            if (File.Exists(file)) File.Delete(file);
            Working();
            Log("> Capture de " + letter + ": vers " + file);
            var code = await Dism("/Capture-Image /ImageFile:\"" + file + "\" /CaptureDir:" + letter + ":\\ /Name:\"" + name.Replace("\"", "") + "\" /Compress:fast /CheckIntegrity");
            if (code != 0)
            {
                // Une image coupée au milieu ne sert à rien et prendrait de la place en ayant l'air bonne
                try { File.Delete(file); } catch { }
                Finish(false, code == Runner.Cancelled ? "Capture arrêtée, fichier incomplet supprimé." : "Échec de la capture (code " + code + ").");
                return;
            }
            Finish(true, "Image de " + letter + ": créée : " + file + " (" + Fmt.Size(new FileInfo(file).Length) + ").");
        }

        static bool IsFat(string letter)
        {
            try { return new DriveInfo(letter).DriveFormat.StartsWith("FAT", StringComparison.OrdinalIgnoreCase); } catch { return false; }
        }

        /// <summary>Fin d'une opération : journal, texte sous la barre et ligne dans le rapport d'intervention.</summary>
        void Finish(bool ok, string text)
        {
            Log(text);
            _progress.Value = ok ? 100 : _progress.Value;
            _progressText.Text = text;
            InterventionLog.Add(_title, ok ? HealthLevel.Good : HealthLevel.Caution, text);
        }

        // ---------- Restauration ----------

        async Task ApplyAsync()
        {
            string wim = null;
            try
            {
                using (var dlg = new OpenFileDialog { Filter = "Image Windows (*.wim;*.esd)|*.wim;*.esd", Title = "Image à restaurer" })
                    if (dlg.ShowDialog(FindForm()) == DialogResult.OK) wim = dlg.FileName;
            }
            catch
            {
                wim = Dialogs.Text(FindForm(), "Restaurer", "Chemin du fichier .wim :", "");
            }
            if (string.IsNullOrEmpty(wim) || !File.Exists(wim)) return;

            // Une image peut contenir plusieurs éditions (install.wim d'un ISO Windows) : on laisse choisir
            var index = await PickIndexAsync(wim);
            if (index == null) return;

            var target = Dialogs.Choice(FindForm(), "Restaurer", "Partition de destination (son contenu sera effacé) :",
                Volumes().Where(v => !v.StartsWith(wim.Substring(0, 1), StringComparison.OrdinalIgnoreCase) && !Env.IsOwnDrive(v[0])).ToArray());
            if (target == null) return;
            var letter = target.Substring(0, 1);
            if (!Env.IsWinPE && letter.Equals(SysLetter, StringComparison.OrdinalIgnoreCase))
            {
                DarkMessageBox.Show(FindForm(), "Impossible de restaurer sur la partition de Windows en cours. Passe par la clé WinPE.", "Rsolve");
                return;
            }
            var (size, isWindows) = await ImageInfoAsync(wim, index.Value);
            long room = 0;
            try { room = new DriveInfo(letter).TotalSize; } catch { }
            if (size > 0 && room > 0 && room < size + 500L * 1000 * 1000)
            {
                DarkMessageBox.Show(FindForm(), "La partition " + letter + ": fait " + Fmt.Size(room) + " et l'image dépliée " + Fmt.Size(size) + " : elle ne tiendra pas.", "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!Dialogs.ConfirmTyped(FindForm(), "La partition " + letter + ": va être formatée puis remplie avec l'image " + Path.GetFileName(wim) + "." + PartitionService.ContentWarning(letter[0]), "RESTAURER " + letter.ToUpperInvariant())) return;

            Working();
            Log("> Formatage de " + letter + ":");
            var fmt = await PartitionService.Diskpart("select volume " + letter, "format fs=ntfs quick label=\"" + (isWindows ? "Windows" : "Données") + "\"");
            if (fmt.code != 0)
            {
                // Surtout ne pas déplier l'image par-dessus l'ancien contenu : on obtiendrait un mélange des deux
                Log(fmt.output.Trim());
                Finish(false, "Formatage de " + letter + ": impossible (partition utilisée ou protégée) : rien n'a été restauré.");
                return;
            }
            Log("Formatée.");
            _stop.Enabled = true;
            Log("> Restauration de l'image");
            var code = await Dism("/Apply-Image /ImageFile:\"" + wim + "\" /Index:" + index.Value + " /ApplyDir:" + letter + ":\\ /CheckIntegrity");
            if (code != 0) { Finish(false, code == Runner.Cancelled ? "Restauration arrêtée : la partition " + letter + ": est incomplète." : "Échec de la restauration (code " + code + ")."); return; }

            var win = letter + ":\\Windows";
            if (Directory.Exists(Path.Combine(win, "System32", "config")) && Dialogs.Confirm(FindForm(), "C'est une image de Windows. Recréer les fichiers de démarrage pour qu'il démarre ?"))
            {
                var (ok, message) = await BootRepair.RepairAsync(win, Log);
                Finish(ok, "Image " + Path.GetFileName(wim) + " restaurée sur " + letter + ":. " + (ok ? "Démarrage configuré." : message + " : vois Réparations > Réparer le démarrage de Windows."));
                return;
            }
            Finish(true, "Image " + Path.GetFileName(wim) + " restaurée sur " + letter + ":.");
        }

        /// <summary>Taille dépliée de l'image et présence de Windows dedans (dism /Get-WimInfo /Index).</summary>
        static async Task<(long size, bool windows)> ImageInfoAsync(string wim, int index)
        {
            var text = new System.Text.StringBuilder();
            await Runner.RunAsync(Runner.Sys("dism.exe"), "/English /Get-WimInfo /WimFile:\"" + wim + "\" /Index:" + index, l => { lock (text) text.AppendLine(l); });
            var t = text.ToString();
            var m = System.Text.RegularExpressions.Regex.Match(t, @"^\s*Size\s*:\s*([\d.,\s\u00A0\u202F]+)\s*bytes", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            long.TryParse(System.Text.RegularExpressions.Regex.Replace(m.Groups[1].Value, @"\D", ""), out var size);
            var edition = System.Text.RegularExpressions.Regex.Match(t, @"^\s*Edition\s*:\s*(\S+)", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value;
            return (size, edition.Length > 0 && !edition.StartsWith("<"));
        }

        /// <summary>Liste les éditions contenues dans l'image (dism /Get-WimInfo) et fait choisir s'il y en a plusieurs.</summary>
        async Task<int?> PickIndexAsync(string wim)
        {
            var lines = new List<string>();
            await Runner.RunAsync(Runner.Sys("dism.exe"), "/English /Get-WimInfo /WimFile:\"" + wim + "\"", l => lines.Add(l));
            var items = new List<(int index, string name)>();
            for (int i = 0; i < lines.Count; i++)
            {
                var m = System.Text.RegularExpressions.Regex.Match(lines[i], @"^\s*Index\s*:\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                var name = "";
                if (i + 1 < lines.Count)
                {
                    var n = System.Text.RegularExpressions.Regex.Match(lines[i + 1], @"^\s*Name\s*:\s*(.+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (n.Success) name = n.Groups[1].Value.Trim();
                }
                items.Add((int.Parse(m.Groups[1].Value), name));
            }
            if (items.Count == 0) { Log("Image illisible : " + string.Join(" ", lines.Skip(Math.Max(0, lines.Count - 3)))); return null; }
            if (items.Count == 1) return items[0].index;
            var labels = items.Select(x => x.index + " · " + (x.name.Length > 0 ? x.name : "édition " + x.index)).ToArray();
            var pick = Dialogs.Choice(FindForm(), "Restaurer", "Cette image contient plusieurs éditions. Laquelle installer ?", labels);
            if (pick == null) return null;
            return items[Array.IndexOf(labels, pick)].index;
        }

        async Task<int> Dism(string args)
        {
            Progress(0, "");
            return await Runner.RunAsync(Runner.Sys("dism.exe"), args, l =>
            {
                // DISM affiche [====   45.0%  ] : on transforme ça en barre de progression
                var m = System.Text.RegularExpressions.Regex.Match(l, @"(\d+(?:[.,]\d+)?)\s*%");
                if (m.Success && l.Contains("["))
                {
                    double.TryParse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var p);
                    Progress(p, p.ToString("0.0") + " %");
                }
                else Log(l);
            }, null, _cts.Token);
        }

        // ---------- Clonage ----------

        async Task CloneAsync()
        {
            List<DiskLayout> disks;
            try { disks = await Task.Run(() => PartitionService.Read()); }
            catch (Exception ex) { Log("Lecture des disques impossible : " + ex.Message); return; }
            if (disks.Count < 2) { Log("Il faut au moins deux disques branchés."); return; }

            string Desc(DiskLayout d)
            {
                var letters = string.Join(" ", d.Parts.Where(p => p.Letter != '\0').Select(p => p.Letter + ":"));
                return "Disque " + d.Number + " · " + d.Name + " · " + Fmt.Size(d.Size) + (d.Bus.Length > 0 ? " · " + d.Bus : "") + (letters.Length > 0 ? " · " + letters : "")
                       + (d.HoldsWindows ? " · Windows en cours" : PartitionService.HasWindows(d) ? " · contient Windows" : "");
            }
            var srcPick = Dialogs.Choice(FindForm(), "Cloner (1/3)", "Disque SOURCE, celui qu'on copie (il ne sera pas modifié) :", disks.Select(Desc).ToArray());
            if (srcPick == null) return;
            var src = disks.First(d => Desc(d) == srcPick);
            if (src.HoldsWindows && !Env.IsWinPE)
            {
                DarkMessageBox.Show(FindForm(), "Ce disque contient le Windows en cours : le copier pendant qu'il tourne donnerait une copie incohérente.\n\nDémarre sur la clé WinPE Rsolve (module Clé WinPE), ou branche ce disque sur un autre PC.", "Rsolve");
                return;
            }
            var targets = disks.Where(d => d.Number != src.Number && !d.HoldsWindows && !d.Parts.Any(p => p.Letter != '\0' && Env.IsOwnDrive(p.Letter))).ToList();
            if (targets.Count == 0) { DarkMessageBox.Show(FindForm(), "Aucun disque de destination possible : branche le nouveau disque (le disque de Windows et ta clé ne sont jamais proposés).", "Rsolve"); return; }
            var dstPick = Dialogs.Choice(FindForm(), "Cloner (2/3)", "NOUVEAU disque, qui recevra la copie (il sera entièrement effacé) :", targets.Select(Desc).ToArray());
            if (dstPick == null) return;
            var dst = targets.First(d => Desc(d) == dstPick);

            var token = _cts.Token;
            var cloner = new DiskCloner(src.Number, dst.Number, Log, Progress, token);
            try { await Task.Run(() => cloner.Prepare(src)); }
            catch (Exception ex)
            {
                DarkMessageBox.Show(FindForm(), "Clonage impossible : " + ex.Message, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // Windows en veille prolongée (démarrage rapide) : il croit retrouver son disque comme il l'a laissé
            var asleep = await Task.Run(() => cloner.Parts.Where(p => p.VolumePath != null && PartitionService.IsHibernated(p.VolumePath)).Select(p => p.Label).ToList());
            if (asleep.Count > 0 && !Dialogs.Confirm(FindForm(), "Windows (" + string.Join(", ", asleep) + ") n'est pas vraiment éteint : il est en veille prolongée (« démarrage rapide »).\n\n"
                    + "Le mieux : redémarre dessus, puis éteins-le en gardant la touche Maj enfoncée, et reviens. Continuer quand même ?", true)) return;

            var fits = cloner.Plan(true);
            if (fits.Problem != null)
            {
                var name = cloner.Main?.Label ?? "la partition principale";
                DarkMessageBox.Show(FindForm(), fits.Problem + "\n\nIl manque " + Fmt.Size(fits.MissingBytes) + " : réduis d'abord « " + name + " » d'au moins cette taille sur l'ancien disque (module Partitions > Réduire), "
                    + "puis relance le clonage. " + (cloner.Table.IsGpt ? "Les partitions suivantes seront resserrées toutes seules." : ""), "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var options = Dialogs.Checklist(FindForm(), "Cloner (3/3)", "Options :", new[]
            {
                (fits.Grows ? "Utiliser toute la place" : "Utiliser toute la place (déjà le cas)", fits.Grows),
                ("Relire et comparer après", false),
            });
            if (options == null) return;
            var plan = options[0] ? fits : cloner.Plan(false);

            var lines = plan.Moves.Where(m => m.From.Type != DiskTable.MsrType).Select(m =>
                "• " + cloner.Parts.First(p => p.Entry.Slot == m.From.Slot).Label.Trim() + " : " + Fmt.Size(m.From.Sectors * cloner.Sector)
                + (m.Grows ? " → " + Fmt.Size(m.To.Sectors * cloner.Sector) : ""));
            var holds = string.Join("", dst.Parts.Where(p => p.Letter != '\0').Select(p => PartitionService.ContentWarning(p.Letter)).Distinct());
            if (!Dialogs.ConfirmTyped(FindForm(),
                    "Copie de « " + src.Name + " » (disque " + src.Number + ") vers « " + dst.Name + " » (disque " + dst.Number + ", " + Fmt.Size(dst.Size) + ") :\n" + string.Join("\n", lines)
                    + "\n\nTout ce qui est sur le disque " + dst.Number + " sera définitivement effacé." + holds, "CLONER " + dst.Number)) return;

            // Un disque a pu être débranché pendant les questions : les numéros auraient changé
            var now = await Task.Run(() => PartitionService.Read());
            bool Same(DiskLayout a) => now.Any(d => d.Number == a.Number && d.Name == a.Name && d.Size == a.Size && d.HoldsWindows == a.HoldsWindows);
            if (!Same(src) || !Same(dst)) { DarkMessageBox.Show(FindForm(), "Les disques ont changé entre-temps (branchement ?). Rien n'a été fait : recommence.", "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            Working();
            Log("> Préparation du disque " + dst.Number + " (effacement et mise hors ligne)");
            var prep = await PartitionService.Diskpart("select disk " + dst.Number, "online disk noerr", "attributes disk clear readonly noerr", "clean", "offline disk");
            if (prep.code != 0) { Log(prep.output.Trim()); Finish(false, "Le disque " + dst.Number + " n'a pas pu être préparé : rien n'a été copié."); return; }

            // Données seules : nouveaux identifiants, les deux disques peuvent rester branchés. Windows : les mêmes, il en a besoin pour démarrer.
            var newIds = !cloner.HasWindows;
            var ok = await Task.Run(() => cloner.Run(plan, newIds, options[1]));
            if (!ok) { Finish(false, "Clonage arrêté : le disque " + dst.Number + " est resté vide, l'ancien n'a pas bougé."); return; }
            _stop.Enabled = false;
            _progressText.Text = "Dernières étapes…";
            await cloner.FinishAsync(plan, newIds, keepSourceOnline: !Env.IsWinPE);

            Finish(cloner.BadBytes == 0, "« " + src.Name + " » cloné sur « " + dst.Name + " » (" + Fmt.Size(cloner.CopiedBytes) + " copiés" + (options[1] ? ", relus et comparés" : "") + ")"
                + (cloner.BadBytes > 0 ? ", avec " + Fmt.Num(cloner.BadBytes / cloner.Sector) + " secteur(s) illisible(s) sur l'ancien disque" : "") + ".");
            DarkMessageBox.Show(FindForm(), newIds
                    ? "Clonage terminé. Les deux disques peuvent rester branchés."
                    : "Clonage terminé.\n\n1. Éteins le PC.\n2. Débranche l'ANCIEN disque : les deux ont la même identité, ils ne doivent pas démarrer ensemble.\n3. Démarre sur le nouveau.\n\n"
                      + "Garde l'ancien disque quelques jours, le temps que le client vérifie ses fichiers." + (Env.IsWinPE ? "" : "\n\n(Le nouveau disque reste « hors ligne » sur ce PC : c'est voulu.)"),
                "Rsolve", MessageBoxButtons.OK, cloner.BadBytes > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }
    }
}

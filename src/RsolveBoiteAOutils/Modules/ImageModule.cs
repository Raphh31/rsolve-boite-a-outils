using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        readonly TextBox _console = Ui.Console();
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
                "Copie un disque secteur par secteur sur un autre (même taille ou plus grand) : partitions, Windows, données, tout. Idéal pour passer d'un disque dur à un SSD. Le disque de destination est entièrement écrasé.");
            clone.Controls.Add(Ui.Row(cloneBtn));
            _page.Add(clone);

            var log = new Card("Progression");
            var stop = new RButton("Arrêter");
            stop.Click += (s, e) => _cts?.Cancel();
            log.Controls.Add(_progress);
            log.Controls.Add(_progressText);
            log.Controls.Add(Ui.Row(stop));
            log.Controls.Add(_console);
            _page.Add(log);
        }

        async Task Guard(string name, Func<Task> action)
        {
            if (_busy) { DarkMessageBox.Show(FindForm(), "Une opération est déjà en cours.", "Rsolve"); return; }
            _busy = true;
            try { using (Operations.Begin(name)) await action(); }
            catch (Exception ex) { Log("Erreur : " + ex.Message); }
            finally { _busy = false; }
        }

        void Log(string s) => Safe(() => _console.AppendText(s + Environment.NewLine));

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

        /// <summary>Lettre du lecteur d'où tourne la boîte à outils (clé USB) : jamais une destination.</summary>
        static string AppLetter
        {
            get
            {
                var root = Path.GetPathRoot(AppDomain.CurrentDomain.BaseDirectory) ?? "";
                return root.Length >= 2 && root[1] == ':' ? root.Substring(0, 1).ToUpperInvariant() : "";
            }
        }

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
            var folder = Path.Combine(dstVol.Substring(0, 2) + "\\", "Images Rsolve");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, Env.SafeFileName(name) + ".wim");
            Log("> Capture de " + letter + ": vers " + file);
            var code = await Dism("/Capture-Image /ImageFile:\"" + file + "\" /CaptureDir:" + letter + ":\\ /Name:\"" + name.Replace("\"", "") + "\" /Compress:fast /CheckIntegrity");
            Log(code == 0 ? "Image créée : " + file : "Échec de la capture (code " + code + ").");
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
                Volumes().Where(v => !v.StartsWith(wim.Substring(0, 1)) && (AppLetter.Length == 0 || !v.StartsWith(AppLetter))).ToArray());
            if (target == null) return;
            var letter = target.Substring(0, 1);
            if (!Env.IsWinPE && letter.Equals(SysLetter, StringComparison.OrdinalIgnoreCase))
            {
                DarkMessageBox.Show(FindForm(), "Impossible de restaurer sur la partition de Windows en cours. Passe par la clé WinPE.", "Rsolve");
                return;
            }
            if (!Dialogs.ConfirmTyped(FindForm(), "La partition " + letter + ": va être formatée puis remplie avec l'image " + Path.GetFileName(wim) + "." + PartitionService.ContentWarning(letter[0]), "RESTAURER " + letter.ToUpperInvariant())) return;

            Log("> Formatage de " + letter + ":");
            var fmt = await PartitionService.Diskpart("select volume " + letter, "format fs=ntfs quick label=\"Windows\"");
            Log(fmt.code == 0 ? "Formatée." : fmt.output);

            Log("> Restauration de l'image");
            var code = await Dism("/Apply-Image /ImageFile:\"" + wim + "\" /Index:" + index.Value + " /ApplyDir:" + letter + ":\\ /CheckIntegrity");
            if (code != 0) { Log("Échec de la restauration (code " + code + ")."); return; }
            Log("Image restaurée.");

            var win = letter + ":\\Windows";
            if (Directory.Exists(win) && Dialogs.Confirm(FindForm(), "C'est une image de Windows. Recréer les fichiers de démarrage pour qu'il démarre ?"))
            {
                var b = await Runner.RunAsync(Runner.Sys("bcdboot.exe"), "\"" + win + "\" /f ALL", Log);
                Log(b == 0 ? "Démarrage configuré." : "bcdboot a échoué (code " + b + ") : utilise Réparations > Réparer le démarrage.");
            }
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
            });
        }

        // ---------- Clonage ----------

        async Task CloneAsync()
        {
            List<DiskLayout> disks;
            try { disks = await Task.Run(() => PartitionService.Read()); }
            catch (Exception ex) { Log("Lecture des disques impossible : " + ex.Message); return; }
            if (disks.Count < 2) { Log("Il faut au moins deux disques branchés."); return; }

            string Desc(DiskLayout d) => "Disque " + d.Number + " · " + d.Name + " · " + Fmt.Size(d.Size) + (d.HoldsWindows ? " · Windows en cours" : "");
            var srcPick = Dialogs.Choice(FindForm(), "Cloner", "Disque SOURCE (celui qu'on copie) :", disks.Select(Desc).ToArray());
            if (srcPick == null) return;
            var src = disks.First(d => Desc(d) == srcPick);
            if (src.HoldsWindows && !Env.IsWinPE)
            {
                DarkMessageBox.Show(FindForm(), "Ce disque contient le Windows en cours : le cloner pendant qu'il tourne donnerait une copie incohérente. Démarre sur la clé WinPE Rsolve.", "Rsolve");
                return;
            }
            var app = AppLetter;
            var targets = disks.Where(d => d.Number != src.Number && !d.HoldsWindows && d.Size >= src.Size
                                           && !d.Parts.Any(p => p.Letter != '\0' && char.ToUpperInvariant(p.Letter).ToString() == app)).ToList();
            if (targets.Count == 0) { Log("Aucun disque de destination assez grand (au moins " + Fmt.Size(src.Size) + ")."); return; }
            var dstPick = Dialogs.Choice(FindForm(), "Cloner", "Disque DESTINATION (sera entièrement écrasé) :", targets.Select(Desc).ToArray());
            if (dstPick == null) return;
            var dst = targets.First(d => Desc(d) == dstPick);

            // Les partitions sont décrites en numéros de secteurs : une copie 512 → 4096 octets (ou l'inverse)
            // donnerait une table de partitions fausse et un disque illisible
            var srcSector = await Task.Run(() => Native.LogicalSectorSize(src.Number));
            var dstSector = await Task.Run(() => Native.LogicalSectorSize(dst.Number));
            if (srcSector.HasValue && dstSector.HasValue && srcSector != dstSector)
            {
                Log("Clonage impossible : le disque source utilise des secteurs de " + srcSector + " octets et la destination de " + dstSector
                    + " octets. Une copie secteur par secteur donnerait un disque illisible. Passe par Capturer / Restaurer une image (partition par partition).");
                return;
            }
            var sector = srcSector ?? 512;
            if (!Dialogs.ConfirmTyped(FindForm(),
                    "Tout le contenu du disque " + dst.Number + " (" + dst.Name + ", " + Fmt.Size(dst.Size) + ") va être remplacé par une copie du disque " + src.Number + ".",
                    "CLONER " + dst.Number)) return;

            Log("> Préparation du disque " + dst.Number + " (effacement et mise hors ligne)");
            var prep = await PartitionService.Diskpart("select disk " + dst.Number, "online disk noerr", "attributes disk clear readonly noerr", "clean", "offline disk");
            if (prep.code != 0) { Log(prep.output); Log("Préparation impossible, clonage annulé."); return; }

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Log("> Clonage du disque " + src.Number + " vers le disque " + dst.Number);
            var ok = await Task.Run(() => RawCopy(src.Number, dst.Number, src.Size, sector, token));

            await PartitionService.Diskpart("select disk " + dst.Number, "online disk noerr");
            if (ok)
            {
                Log("Clonage terminé. " + (dst.Size > src.Size
                    ? "Le nouveau disque est plus grand : va dans Partitions et agrandis la dernière partition pour utiliser l'espace en plus."
                    : "") + " Débranche l'ancien disque avant de démarrer sur le nouveau, pour éviter les conflits.");
            }
        }

        bool RawCopy(int src, int dst, long size, int sectorSize, CancellationToken token)
        {
            const int Block = 4 * 1024 * 1024;
            var buffer = Native.AllocAligned(Block);
            var sw = Stopwatch.StartNew();
            long done = 0, badBytes = 0;
            try
            {
                using (var hs = Native.OpenRaw(src, false))
                using (var hd = Native.OpenRaw(dst, true))
                {
                    while (done < size)
                    {
                        if (token.IsCancellationRequested) { Log("Clonage arrêté : le disque de destination est incomplet et inutilisable en l'état."); return false; }
                        int len = (int)Math.Min(Block, size - done);
                        len -= len % sectorSize;   // lectures alignées sur les secteurs (512 ou 4096 octets, y compris la fin du disque)
                        if (len <= 0) break;
                        if (!ReadAt(hs, done, buffer, len))
                        {
                            // Zone abîmée : on relit par petits morceaux pour ne perdre que les secteurs vraiment illisibles
                            badBytes += ReadSlowly(hs, done, buffer, len, sectorSize);
                        }
                        if (!Native.SetFilePointerEx(hd, done, out _, 0) || !Native.WriteFile(hd, buffer, len, out var put, IntPtr.Zero) || put != len)
                        {
                            Log("Écriture impossible sur la destination à " + Fmt.Size(done) + " (code " + System.Runtime.InteropServices.Marshal.GetLastWin32Error() + "). Clonage arrêté.");
                            return false;
                        }
                        done += len;
                        if ((done / Block) % 16 == 0 || done >= size)
                        {
                            var secs = Math.Max(0.1, sw.Elapsed.TotalSeconds);
                            var speed = done / secs;
                            var left = TimeSpan.FromSeconds((size - done) / Math.Max(1, speed));
                            Progress(100.0 * done / size, Fmt.Size(done) + " / " + Fmt.Size(size) + "  ·  " + (speed / 1_000_000).ToString("0") + " Mo/s  ·  reste "
                                                          + (left.TotalHours >= 1 ? (int)left.TotalHours + " h " : "") + left.Minutes + " min");
                        }
                    }
                    Native.SimpleIoctl(hd, Native.IOCTL_DISK_UPDATE_PROPERTIES);
                }
                if (badBytes > 0)
                    Log("Attention : " + Fmt.Num(badBytes / sectorSize) + " secteur(s) illisible(s) sur la source, remplacés par des zéros. Les fichiers concernés peuvent être abîmés : remplace le disque source.");
                return true;
            }
            catch (Exception ex)
            {
                Log("Erreur pendant le clonage : " + ex.Message);
                return false;
            }
            finally
            {
                Native.FreeAligned(buffer);
            }
        }

        static bool ReadAt(Microsoft.Win32.SafeHandles.SafeFileHandle h, long offset, IntPtr buffer, int len)
            => Native.SetFilePointerEx(h, offset, out _, 0) && Native.ReadFile(h, buffer, len, out var got, IntPtr.Zero) && got == len;

        /// <summary>Relit une zone en morceaux de 64 Ko puis secteur par secteur. Retourne le nombre d'octets illisibles (mis à zéro).</summary>
        long ReadSlowly(Microsoft.Win32.SafeHandles.SafeFileHandle h, long offset, IntPtr buffer, int len, int sectorSize)
        {
            const int Chunk = 64 * 1024;
            long bad = 0;
            for (int o = 0; o < len; o += Chunk)
            {
                int clen = Math.Min(Chunk, len - o);
                if (ReadAt(h, offset + o, IntPtr.Add(buffer, o), clen)) continue;
                for (int so = 0; so < clen; so += sectorSize)
                {
                    var p = IntPtr.Add(buffer, o + so);
                    if (ReadAt(h, offset + o + so, p, sectorSize)) continue;
                    ZeroFill(p, sectorSize);
                    bad += sectorSize;
                }
            }
            if (bad > 0) Log("Secteurs illisibles vers " + Fmt.Size(offset) + " : " + Fmt.Num(bad / sectorSize) + " remplacé(s) par des zéros.");
            return bad;
        }

        static void ZeroFill(IntPtr p, int len)
        {
            var zeros = new byte[65536];
            for (int o = 0; o < len; o += zeros.Length)
                System.Runtime.InteropServices.Marshal.Copy(zeros, 0, IntPtr.Add(p, o), Math.Min(zeros.Length, len - o));
        }
    }
}

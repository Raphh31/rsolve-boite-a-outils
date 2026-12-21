using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.Disks;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>Gestion des partitions façon EaseUS Partition Master, en s'appuyant sur diskpart.</summary>
    public class PartitionsModule : ModuleView
    {
        readonly ScrollPage _page = new ScrollPage();
        readonly VStack _maps = new VStack { BackColor = Theme.Bg };
        readonly Card _actions = new Card("Partition sélectionnée");
        readonly Label _selLabel = Ui.Label("Clique sur une partition ou un espace libre.", Theme.Body, Theme.Muted);
        readonly FlowLayoutPanel _buttons = new FlowLayoutPanel { AutoSize = true, BackColor = Color.Transparent, WrapContents = true };
        readonly LogBox _console = Ui.Console();
        List<DiskLayout> _disks = new List<DiskLayout>();
        DiskLayout _selDisk;
        PartInfo _sel;
        bool _busy;

        public override string Title => "Partitions";

        public PartitionsModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Partitions", Theme.H1));
            _page.Add(Ui.Muted("Organisation des disques. Les partitions de Windows (démarrage, récupération) sont protégées : on peut agrandir ou réduire C:, pas la supprimer ni la formater."));
            var refresh = new RButton("Actualiser");
            refresh.Click += async (s, e) => await LoadAsync();
            _page.Add(Ui.Row(refresh));
            _page.Add(_maps);
            _actions.Controls.Add(_selLabel);
            _actions.Controls.Add(_buttons);
            _page.Add(_actions);
            var log = new Card("Journal");
            log.Controls.Add(_console);
            _page.Add(log);
        }

        public override async void OnFirstShow() => await LoadAsync();

        async Task LoadAsync()
        {
            Ui.Empty(_maps);
            _maps.Controls.Add(Ui.Muted("Lecture des disques…"));
            try { _disks = await Task.Run(() => PartitionService.Read()); }
            catch (Exception ex)
            {
                Ui.Empty(_maps);
                _maps.Controls.Add(Ui.Label("Lecture impossible : " + ex.Message + (Env.IsWinPE ? " (ajoute le composant WinPE-StorageWMI)" : ""), Theme.Body, Theme.Danger, true));
                return;
            }
            Ui.Empty(_maps);
            foreach (var d in _disks)
            {
                var card = new Card();
                var tags = new List<string> { d.Style, Fmt.Size(d.Size) };
                if (!string.IsNullOrEmpty(d.Bus)) tags.Add(d.Bus);
                if (d.HoldsWindows) tags.Add("disque de Windows");
                else if (PartitionService.HasWindows(d)) tags.Add("contient un Windows");
                if (d.Parts.Any(p => p.Letter != '\0' && Env.IsOwnDrive(p.Letter))) tags.Add("ta clé (protégée)");
                if (d.IsOffline) tags.Add("hors ligne");
                card.Controls.Add(Ui.Label("Disque " + d.Number + "  ·  " + d.Name, Theme.Bold));
                card.Controls.Add(Ui.Muted(string.Join("  ·  ", tags)));
                var map = new DiskMap(d) { Height = 74, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
                map.PartClicked += (p) => Select(d, p);
                card.Controls.Add(map);
                _maps.Controls.Add(card);
            }
            _sel = null;
            _selDisk = null;
            RefreshButtons();
        }

        void Select(DiskLayout d, PartInfo p)
        {
            _selDisk = d;
            _sel = p;
            foreach (Card c in _maps.Controls.OfType<Card>())
                foreach (var m in c.Controls.OfType<DiskMap>()) m.Selected = p;
            RefreshButtons();
        }

        void RefreshButtons()
        {
            Ui.Empty(_buttons);
            if (_sel == null)
            {
                _selLabel.Text = "Clique sur une partition ou un espace libre.";
                if (_selDisk != null) AddDiskButtons();
                return;
            }
            var p = _sel;
            _selLabel.Text = "Disque " + p.Disk + "  ·  " + p.Title + "  ·  " + Fmt.Size(p.Size)
                             + (p.Free >= 0 ? " (" + Fmt.Size(p.Free) + " libres)" : "")
                             + (string.IsNullOrEmpty(p.FileSystem) ? "" : "  ·  " + p.FileSystem)
                             + (p.IsBoot ? "  ·  Windows en cours" : "") + (p.IsProtected && !p.IsBoot ? "  ·  protégée" : "");

            if (p.IsUnallocated)
            {
                Btn("Créer une partition ici", true, CreateAsync);
            }
            else
            {
                // Changer la lettre du Windows en cours empêche de rouvrir une session : jamais proposé
                if (p.Kind.StartsWith("Données") && !p.IsBoot && !Own(p)) Btn("Changer la lettre", false, LetterAsync);
                if (!p.IsProtected) Btn("Formater", false, FormatAsync);
                if (!p.IsProtected || p.IsBoot) { Btn("Agrandir", false, ExtendAsync); Btn("Réduire", false, ShrinkAsync); }
                if (!p.IsProtected) Btn("Supprimer", false, DeleteAsync);
                if (p.Letter != '\0') Btn("Ouvrir", false, () => { Runner.Open(p.Letter + ":\\"); return Task.CompletedTask; });
            }
            AddDiskButtons();
        }

        void AddDiskButtons()
        {
            var d = _selDisk;
            if (d == null) return;
            if (d.IsOffline) Btn("Mettre en ligne", true, OnlineAsync);
            if (d.Style == "Non initialisé" && !d.IsOffline) Btn("Initialiser le disque (GPT)", true, InitAsync);
            if (d.Style == "MBR" && PartitionService.HasWindows(d)) Btn("Convertir le disque de Windows en GPT", false, Mbr2GptAsync);
            if (!d.HoldsWindows) Btn("Effacer tout le disque", false, CleanAsync);
        }

        void Btn(string text, bool primary, Func<Task> action)
        {
            var b = new RButton(text, primary);
            b.Click += async (s, e) =>
            {
                if (_busy) return;
                _busy = true;
                try { using (Operations.Begin("Partitions : " + text)) await action(); }
                catch (Exception ex) { Log("Erreur : " + ex.Message); }
                finally { _busy = false; }
            };
            _buttons.Controls.Add(b);
        }

        void Log(string s) => _console.Line(s);

        static bool Own(PartInfo p) => p.Letter != '\0' && Env.IsOwnDrive(p.Letter);

        /// <summary>
        /// Windows endormi (démarrage rapide, veille prolongée) sur une partition qu'on veut modifier depuis WinPE : ses fichiers
        /// ouverts sont figés dans hiberfil.sys, il écraserait nos changements au réveil.
        /// </summary>
        bool AwakeOrConfirmed()
        {
            if (_sel.IsBoot || _sel.Letter == '\0' || !PartitionService.IsHibernated(_sel.Letter + ":\\")) return true;
            return Dialogs.Confirm(FindForm(), "Le Windows de " + _sel.Letter + ": n'est pas vraiment éteint : il est en veille prolongée (« démarrage rapide »).\n\n"
                + "Modifier sa partition maintenant peut abîmer ses fichiers. Redémarre dessus et éteins-le avec la touche Maj enfoncée, puis reviens.\n\nContinuer quand même ?", true);
        }

        /// <summary>
        /// Disque hors ligne : souvent un clone (même identité qu'un disque déjà branché). Le mettre en ligne change son identité.
        /// </summary>
        async Task OnlineAsync()
        {
            var d = _selDisk;
            var twin = d.Identity.Length > 0 ? _disks.FirstOrDefault(x => x.Number != d.Number && !x.IsOffline && x.Identity == d.Identity) : null;
            if (!Dialogs.Confirm(FindForm(), twin != null
                    ? "Ce disque est un clone du disque " + twin.Number + " (" + twin.Name + ") : ils ont la même identité.\n\nEn le mettant en ligne maintenant, Windows lui en donne une nouvelle : s'il contient un Windows, il risque de ne plus démarrer. "
                      + "Débranche plutôt le disque " + twin.Number + " d'abord.\n\nMettre en ligne quand même ?"
                    : "Mettre le disque " + d.Number + " (" + d.Name + ") en ligne ? Ses lecteurs apparaîtront dans l'Explorateur.", twin != null)) return;
            await RunDiskpart("Mise en ligne du disque " + d.Number, "select disk " + d.Number, "online disk noerr", "attributes disk clear readonly noerr");
        }

        async Task RunDiskpart(string what, params string[] lines)
        {
            Log("> " + what);
            var r = await PartitionService.Diskpart(lines);
            foreach (var line in r.output.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0 && !l.StartsWith("Microsoft DiskPart") && !l.StartsWith("Copyright") && !l.StartsWith("Sur l'ordinateur") && !l.StartsWith("On computer")))
                Log("  " + line);
            Log(r.code == 0 ? "Terminé." : "diskpart a renvoyé une erreur (code " + r.code + ") : voir ci-dessus.");
            var on = _selDisk != null ? " (disque " + _selDisk.Number + ", " + _selDisk.Name + ")" : "";
            InterventionLog.Add("Partitions", r.code == 0 ? HealthLevel.Good : HealthLevel.Caution, what + on + (r.code == 0 ? "." : " : échec."));
            await LoadAsync();
        }

        string Sel => "select disk " + _sel.Disk;
        string SelPart => "select partition " + _sel.Number;

        async Task LetterAsync()
        {
            var used = DriveInfo.GetDrives().Select(x => char.ToUpperInvariant(x.Name[0])).ToList();
            var free = Enumerable.Range('D', 23).Select(c => (char)c).Where(c => !used.Contains(c)).Select(c => c + ":").ToArray();
            var pick = Dialogs.Choice(FindForm(), "Changer la lettre", "Nouvelle lettre pour " + _sel.Title + " :", free);
            if (pick == null) return;
            if (!await VerifySelection()) return;
            var lines = new List<string> { Sel, SelPart };
            if (_sel.Letter != '\0') lines.Add("remove letter=" + _sel.Letter + " noerr");
            lines.Add("assign letter=" + pick[0]);
            await RunDiskpart("Lettre " + pick, lines.ToArray());
        }

        /// <summary>
        /// Sécurité : avant d'effacer, on demande à diskpart le détail de la partition sélectionnée et on
        /// vérifie que c'est bien celle attendue : même position sur le disque (décalage en octets, présent
        /// dans la sortie quelle que soit la langue) et même lettre s'il y en a une. Diskpart et Windows ne
        /// numérotent pas toujours les partitions pareil (partitions étendues MBR) : ce contrôle l'évite.
        /// </summary>
        async Task<bool> VerifySelection()
        {
            var r = await PartitionService.Diskpart(Sel, SelPart, "detail partition");
            var re = System.Text.RegularExpressions.Regex.Escape(_sel.Offset.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var okOffset = _sel.Offset > 0 && System.Text.RegularExpressions.Regex.IsMatch(r.output, @"(?<!\d)" + re + @"(?!\d)");
            var okLetter = _sel.Letter == '\0' || System.Text.RegularExpressions.Regex.IsMatch(r.output, @"Volume\s+\d+\s+" + _sel.Letter + @"\s",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!okOffset || !okLetter)
                Log("Sécurité : diskpart ne pointe pas sur la partition attendue (" + _sel.Title + "). Opération annulée : actualise la liste et réessaie.");
            return okOffset && okLetter;
        }

        static int MaxLabel(string fs) => fs == "FAT32" ? 11 : fs == "exFAT" ? 15 : 32;

        /// <summary>Demande le nom du volume et le rend sûr (caractères autorisés, longueur selon le système de fichiers).</summary>
        string AskLabel(string title, string fs, string current)
        {
            var label = Dialogs.Text(FindForm(), title, "Nom du volume (" + MaxLabel(fs) + " caractères max) :", current);
            if (label == null) return null;
            var safe = PartitionService.SafeLabel(label, MaxLabel(fs));
            if (fs == "FAT32") safe = safe.ToUpperInvariant();
            return safe;
        }

        /// <summary>Lecteurs (lettres) présents sur un disque, pour repérer une installation de Windows ou la clé de l'appli.</summary>
        static List<char> LettersOf(DiskLayout d) => d.Parts.Where(p => p.Letter != '\0').Select(p => char.ToUpperInvariant(p.Letter)).ToList();

        static bool HostsThisApp(DiskLayout d) => LettersOf(d).Any(Env.IsOwnDrive);

        async Task FormatAsync()
        {
            var fs = Dialogs.Choice(FindForm(), "Formater", "Système de fichiers :\nNTFS pour un disque interne, exFAT pour un disque ou une clé partagée avec un Mac / une TV, FAT32 pour les vieux appareils (fichiers de 4 Go max).",
                new[] { "NTFS", "exFAT", "FAT32" });
            if (fs == null) return;
            var label = AskLabel("Formater", fs, string.IsNullOrEmpty(_sel.Label) ? "Données" : _sel.Label);
            if (label == null) return;
            if (Own(_sel)) { Log("Impossible : la boîte à outils ou ses données sont sur ce lecteur."); return; }
            if (!Dialogs.ConfirmTyped(FindForm(), "Toutes les données de " + _sel.Title + " (" + Fmt.Size(_sel.Size) + ") seront effacées." + PartitionService.ContentWarning(_sel.Letter), "FORMATER")) return;
            if (!await VerifySelection()) return;
            await RunDiskpart("Formatage en " + fs, Sel, SelPart, "format fs=" + fs.ToLowerInvariant() + " label=\"" + label + "\" quick");
        }

        async Task DeleteAsync()
        {
            if (Own(_sel)) { Log("Impossible : la boîte à outils ou ses données sont sur ce lecteur."); return; }
            if (!Dialogs.ConfirmTyped(FindForm(), "La partition " + _sel.Title + " (" + Fmt.Size(_sel.Size) + ") et tout son contenu vont être supprimés." + PartitionService.ContentWarning(_sel.Letter), "SUPPRIMER")) return;
            if (!await VerifySelection()) return;
            await RunDiskpart("Suppression de la partition", Sel, SelPart, "delete partition override");
        }

        async Task ShrinkAsync()
        {
            if (!AwakeOrConfirmed()) return;
            var range = await Task.Run(() => PartitionService.SupportedSize(_sel));
            long maxShrinkMb = range.HasValue ? (_sel.Size - range.Value.min) / (1024 * 1024) : 0;
            if (maxShrinkMb < 16)
            {
                Log("Impossible de réduire cette partition : pas assez d'espace libre à la fin."
                    + (_sel.IsBoot ? " Des fichiers de Windows y sont bloqués (mémoire virtuelle, points de restauration) : depuis la clé WinPE, on peut souvent réduire beaucoup plus." : ""));
                return;
            }
            var mb = Dialogs.Number(FindForm(), "Réduire", "Espace à libérer en Mo (la partition gardera ses données) :", 16, maxShrinkMb, Math.Min(maxShrinkMb, 51200));
            if (mb == null) return;
            if (!Dialogs.Confirm(FindForm(), "Réduire " + _sel.Title + " de " + Fmt.Num(mb.Value) + " Mo (" + Fmt.Size(_sel.Size) + " → " + Fmt.Size(_sel.Size - mb.Value * 1048576) + ") ?\n\nFais une sauvegarde avant si les données sont importantes.")) return;
            if (!await VerifySelection()) return;
            await RunDiskpart("Réduction de " + mb + " Mo", Sel, SelPart, "shrink desired=" + mb);
        }

        async Task ExtendAsync()
        {
            if (!AwakeOrConfirmed()) return;
            var range = await Task.Run(() => PartitionService.SupportedSize(_sel));
            long maxGrowMb = range.HasValue ? (range.Value.max - _sel.Size) / (1024 * 1024) : 0;
            if (maxGrowMb < 1)
            {
                var rec = RecoveryMover.Find(_selDisk, _sel);
                if (rec != null && _sel.IsBoot && !Env.IsWinPE) { await MoveRecoveryAsync(rec); return; }
                Log("Pas d'espace libre juste après cette partition : Windows ne peut agrandir que vers un espace non alloué situé immédiatement à droite."
                    + (rec != null ? " C'est la partition de récupération qui gêne : ouvre la boîte à outils depuis ce Windows (pas depuis WinPE), le bouton « Agrandir » saura la déplacer." : ""));
                return;
            }
            var mb = Dialogs.Number(FindForm(), "Agrandir", "Espace à ajouter en Mo :", 1, maxGrowMb, maxGrowMb);
            if (mb == null) return;
            if (!Dialogs.Confirm(FindForm(), "Agrandir " + _sel.Title + " de " + Fmt.Num(mb.Value) + " Mo (" + Fmt.Size(_sel.Size) + " → " + Fmt.Size(_sel.Size + mb.Value * 1048576) + ") ? Les données sont gardées.")) return;
            if (!await VerifySelection()) return;
            await RunDiskpart("Agrandissement de " + _sel.Title.Trim() + " de " + Fmt.Num(mb.Value) + " Mo", Sel, SelPart, "extend size=" + mb);
        }

        async Task MoveRecoveryAsync(PartInfo rec)
        {
            var free = _selDisk.Parts[_selDisk.Parts.IndexOf(rec) + 1];
            if (!Dialogs.ConfirmTyped(FindForm(), "L'espace libre (" + Fmt.Size(free.Size) + ") est derrière la partition de récupération de Windows, qui bloque l'agrandissement.\n\n"
                    + "La boîte à outils peut la recréer au bout du disque et agrandir " + _sel.Letter + ": :\n1. l'environnement de récupération est mis à l'abri sur " + _sel.Letter + ":\n2. l'ancienne partition est supprimée\n3. " + _sel.Letter
                    + ": est agrandie\n4. la récupération est recréée au bout\n\nTes fichiers ne sont pas touchés. Fais quand même une sauvegarde de ce qui est important, et branche le secteur sur un portable.", "AGRANDIR")) return;
            if (!await VerifySelection()) return;
            var (ok, message) = await RecoveryMover.RunAsync(_selDisk, _sel, rec, Log);
            Log(message + ".");
            InterventionLog.Add("Partitions", ok ? HealthLevel.Good : HealthLevel.Caution, message + ".");
            await LoadAsync();
        }

        async Task CreateAsync()
        {
            var maxMb = _sel.Size / (1024 * 1024);
            var mb = Dialogs.Number(FindForm(), "Créer une partition", "Taille en Mo :", 16, maxMb, maxMb);
            if (mb == null) return;
            var fs = Dialogs.Choice(FindForm(), "Créer une partition", "Système de fichiers :", new[] { "NTFS", "exFAT", "FAT32" });
            if (fs == null) return;
            var label = AskLabel("Créer une partition", fs, "Données");
            if (label == null) return;
            var sizeArg = mb.Value >= maxMb - 1 ? "" : " size=" + mb.Value;
            // Sans « offset », diskpart prend le plus grand espace libre du disque, pas forcément celui choisi
            var offsetArg = " offset=" + SafetyRules.CreateOffsetKb(_sel.Offset);
            await RunDiskpart("Création d'une partition de " + Fmt.Num(mb.Value) + " Mo", Sel, "create partition primary" + sizeArg + offsetArg,
                "format fs=" + fs.ToLowerInvariant() + " label=\"" + label + "\" quick", "assign");
        }

        async Task InitAsync()
        {
            if (!Dialogs.Confirm(FindForm(), "Initialiser le disque " + _selDisk.Number + " en GPT ? (nécessaire avant de créer des partitions sur un disque neuf)")) return;
            await RunDiskpart("Initialisation GPT", "select disk " + _selDisk.Number, "online disk noerr", "attributes disk clear readonly noerr", "convert gpt");
        }

        async Task CleanAsync()
        {
            var d = _selDisk;
            if (d.HoldsWindows) return;
            if (HostsThisApp(d)) { Log("Impossible : la boîte à outils tourne depuis ce disque."); return; }
            var windows = PartitionService.HasWindows(d) ? "\n\nATTENTION : ce disque contient une installation de Windows." : "";
            if (!Dialogs.ConfirmTyped(FindForm(), "TOUT le disque " + d.Number + " (" + d.Name + ", " + Fmt.Size(d.Size) + ") va être effacé : toutes les partitions et toutes les données." + windows, "EFFACER " + d.Number)) return;
            // Les numéros changent si on branche ou débranche un disque : on revérifie juste avant d'effacer
            var now = (await Task.Run(() => PartitionService.Read())).FirstOrDefault(x => x.Number == d.Number);
            if (now == null || now.Name != d.Name || now.Size != d.Size || now.HoldsWindows || HostsThisApp(now)) { Log("Sécurité : les disques ont changé entre-temps. Rien n'a été effacé : actualise et recommence."); return; }
            await RunDiskpart("Effacement du disque " + d.Number, "select disk " + d.Number, "clean", "convert gpt");
        }

        async Task Mbr2GptAsync()
        {
            var d = _selDisk;
            var tool = Runner.Sys("mbr2gpt.exe");
            if (!File.Exists(tool)) { Log("mbr2gpt.exe introuvable (Windows 10 1703 minimum)."); return; }
            var full = Env.IsWinPE ? "" : " /allowFullOS";
            Log("> Vérification de la compatibilité (mbr2gpt /validate)");
            var code = await Runner.RunAsync(tool, "/validate /disk:" + d.Number + full, Log);
            if (code != 0) { Log("Le disque ne peut pas être converti sans risque (voir ci-dessus). Rien n'a été modifié."); return; }
            if (!Dialogs.ConfirmTyped(FindForm(),
                    "Le disque de Windows va passer de MBR à GPT, sans perte de données.\n\nAprès la conversion, il FAUT passer le BIOS en mode UEFI (désactiver CSM / Legacy), sinon le PC ne démarrera plus.",
                    "CONVERTIR")) return;
            code = await Runner.RunAsync(tool, "/convert /disk:" + d.Number + full, Log);
            InterventionLog.Add("Partitions", code == 0 ? HealthLevel.Good : HealthLevel.Bad, code == 0 ? "Disque de Windows converti en GPT : passer le BIOS en mode UEFI." : "Conversion du disque en GPT : échec.");
            Log(code == 0 ? "Conversion réussie. Redémarre, entre dans le BIOS et passe en mode UEFI." : "Échec de la conversion (code " + code + ").");
            await LoadAsync();
        }

        /// <summary>Barre horizontale d'un disque, chaque partition proportionnelle à sa taille (avec une largeur mini).</summary>
        class DiskMap : Control
        {
            readonly DiskLayout _disk;
            readonly List<(PartInfo part, Rectangle rect)> _hits = new List<(PartInfo, Rectangle)>();
            PartInfo _selected;
            public event Action<PartInfo> PartClicked;

            public DiskMap(DiskLayout d)
            {
                _disk = d;
                Cursor = Cursors.Hand;
                Margin = new Padding(0, 8, 0, 0);
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            }

            public PartInfo Selected { get => _selected; set { _selected = value; Invalidate(); } }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                foreach (var h in _hits)
                    if (h.rect.Contains(e.Location)) { PartClicked?.Invoke(h.part); return; }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Behind(this));
                _hits.Clear();
                var parts = _disk.Parts;
                if (parts.Count == 0)
                {
                    TextRenderer.DrawText(g, _disk.Style == "Non initialisé" ? "Disque vierge, non initialisé" : "Aucune partition", Theme.Body, ClientRectangle, Theme.Muted,
                        TextFormatFlags.VerticalCenter);
                    return;
                }

                int minW = Scaling.Px(64), gap = Scaling.Px(4);
                int avail = Width - gap * (parts.Count - 1) - 1;
                double total = parts.Sum(p => (double)p.Size);
                var widths = parts.Select(p => Math.Max(minW, (int)(avail * p.Size / total))).ToArray();
                // Ajuste pour tomber pile sur la largeur
                int over = widths.Sum() - avail;
                for (int i = 0; over != 0 && i < 1000; i++)
                {
                    var idx = Array.IndexOf(widths, widths.Max());
                    widths[idx] -= Math.Sign(over);
                    over -= Math.Sign(over);
                }

                int x = 0;
                for (int i = 0; i < parts.Count; i++)
                {
                    var p = parts[i];
                    var r = new Rectangle(x, 0, widths[i], Height - 1);
                    _hits.Add((p, r));
                    Color fill = p.IsUnallocated ? Theme.Bg : p.IsProtected && !p.IsBoot ? Theme.Surface2 : Theme.Mix(Theme.Surface2, Theme.Accent, 0.25);
                    using (var path = Theme.Rounded(r, 6))
                    {
                        using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                        var border = p == _selected ? Theme.Accent : Theme.Line;
                        using (var pen = new Pen(border, p == _selected ? 2 : 1) { DashStyle = p.IsUnallocated ? DashStyle.Dash : DashStyle.Solid })
                            g.DrawPath(pen, path);
                    }
                    // Remplissage (espace utilisé)
                    if (!p.IsUnallocated && p.Free >= 0 && p.Size > 0)
                    {
                        var used = 1.0 - (double)p.Free / p.Size;
                        var bar = new Rectangle(r.X + Scaling.Px(6), r.Bottom - Scaling.Px(10), (int)((r.Width - Scaling.Px(12)) * used), Scaling.Px(4));
                        using (var b = new SolidBrush(used > 0.9 ? Theme.Danger : Theme.Accent)) g.FillRectangle(b, bar);
                    }
                    var text = new Rectangle(r.X + Scaling.Px(6), r.Y + Scaling.Px(6), r.Width - Scaling.Px(12), r.Height - Scaling.Px(18));
                    TextRenderer.DrawText(g, p.Title, Theme.Bold, new Rectangle(text.X, text.Y, text.Width, Scaling.Px(20)), p.IsUnallocated ? Theme.Muted : Theme.Text,
                        TextFormatFlags.EndEllipsis);
                    TextRenderer.DrawText(g, Fmt.Size(p.Size) + (string.IsNullOrEmpty(p.FileSystem) ? "" : " · " + p.FileSystem), Theme.Small,
                        new Rectangle(text.X, text.Y + Scaling.Px(20), text.Width, Scaling.Px(18)), Theme.Muted, TextFormatFlags.EndEllipsis);
                    x += widths[i] + gap;
                }
            }
        }
    }
}

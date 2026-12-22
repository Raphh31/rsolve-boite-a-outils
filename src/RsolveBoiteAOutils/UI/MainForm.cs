using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.Modules;

namespace Rsolve.UI
{
    /// <summary>Base de chaque module de la boîte à outils.</summary>
    public class ModuleView : UserControl
    {
        public virtual string Title => "";
        public virtual string Hint => "";
        /// <summary>Faux si le module n'a pas de sens dans WinPE.</summary>
        public virtual bool WorksInWinPE => true;

        public ModuleView()
        {
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            Dock = DockStyle.Fill;
        }

        /// <summary>Appelé la première fois que le module est affiché.</summary>
        public virtual void OnFirstShow() { }

        /// <summary>Appelé à chaque fois que le module revient à l'écran (après OnFirstShow la première fois).</summary>
        public virtual void OnShow() { }

        /// <summary>Descend jusqu'à une carte (par son titre) et la fait briller un instant. Faux si elle n'existe pas ici.</summary>
        public bool Reveal(string cardTitle)
        {
            var card = FindCard(this, cardTitle);
            if (card == null) return false;
            for (Control p = card.Parent; p != null; p = p.Parent)
                if (p is ScrollPage page) { page.ScrollTo(card); break; }
            card.Flash();
            return true;
        }

        public static Card FindCard(Control root, string title)
        {
            foreach (Control c in root.Controls)
            {
                if (c is Card card && string.Equals(card.Title, title, StringComparison.OrdinalIgnoreCase)) return card;
                var inside = FindCard(c, title);
                if (inside != null) return inside;
            }
            return null;
        }

        protected void Safe(Action a)
        {
            if (IsDisposed) return;
            try { if (InvokeRequired) BeginInvoke(a); else a(); }
            catch (InvalidOperationException) { }   // fenêtre fermée entre-temps
        }
    }

    public class MainForm : Form
    {
        readonly Panel _content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        readonly FlowLayoutPanel _nav = new FlowLayoutPanel();
        readonly List<(string title, Func<ModuleView> factory, Button button)> _items = new List<(string, Func<ModuleView>, Button)>();
        readonly Dictionary<Button, ModuleView> _views = new Dictionary<Button, ModuleView>();
        Button _active;

        /// <summary>Fenêtre principale en cours (pour qu'un module puisse en ouvrir un autre).</summary>
        public static MainForm Current { get; private set; }

        public MainForm()
        {
            Current = this;
            DarkWindows.Apply(this);
            Text = "Rsolve Boîte à outils" + (Env.IsWinPE ? " (WinPE)" : "");
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            AutoScaleMode = AutoScaleMode.None;   // l'agrandissement est fait par Scaling
            StartPosition = FormStartPosition.CenterScreen;
            Size = Scaling.Window(1240, 840);
            MinimumSize = Scaling.Window(940, 600);
            KeyPreview = true;
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Rsolve.rsolve.ico"))
                    if (s != null) Icon = new Icon(s);
            }
            catch { }

            var side = new Panel { Dock = DockStyle.Left, Width = 220, BackColor = Theme.Surface, Padding = new Padding(12, 16, 12, 12) };
            side.Paint += (s, e) => { using (var p = new Pen(Theme.Line)) e.Graphics.DrawLine(p, side.Width - 1, 0, side.Width - 1, side.Height); };

            var logo = new PictureBox { Dock = DockStyle.Top, Height = 34, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent };
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Rsolve.logo-sombre.png"))
                    if (s != null) logo.Image = Image.FromStream(s);
            }
            catch { }
            var sub = new Label
            {
                Text = "Boîte à outils",
                Dock = DockStyle.Top,
                Height = 26,
                ForeColor = Theme.Muted,
                Font = Theme.Body,
                TextAlign = ContentAlignment.MiddleCenter,
            };

            foreach (var list in new[] { _nav, _found })
            {
                list.Dock = DockStyle.Fill;
                list.FlowDirection = FlowDirection.TopDown;
                list.WrapContents = false;
                list.AutoScroll = true;
                list.Padding = new Padding(0, 4, 0, 0);
            }
            _found.Visible = false;
            _nav.Layout += (s, e) => FitNav();
            _nav.SizeChanged += (s, e) => FitNav();
            _found.Layout += (s, e) =>
            {
                var w = _found.ClientSize.Width - 2;
                foreach (Control c in _found.Controls)
                {
                    // Un résultat peut prendre deux ou trois lignes : jamais coupé, jamais de barre de défilement en bas
                    var cw = w - c.Margin.Horizontal;
                    var h = TextRenderer.MeasureText(c.Text, c.Font, new Size(cw - Scaling.Px(18), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Scaling.Px(14);
                    if (c.Width != cw || c.Height != h) c.Size = new Size(cw, h);
                }
            };

            var searchWrap = new Panel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(0, 4, 0, 4), BackColor = Theme.Surface };
            _search.Dock = DockStyle.Fill;
            searchWrap.Controls.Add(_search);
            _search.TextChanged += (s, e) => ShowResults();
            _search.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) { _search.Clear(); e.SuppressKeyPress = true; }
                if (e.KeyCode == Keys.Enter) { (_found.Controls.Cast<Control>().OfType<Button>().FirstOrDefault())?.PerformClick(); e.SuppressKeyPress = true; }
                if (e.KeyCode == Keys.Down && _found.Visible) { (_found.Controls.Cast<Control>().OfType<Button>().FirstOrDefault())?.Focus(); e.SuppressKeyPress = true; }
            };

            _version = new Label
            {
                Text = "Version " + Assembly.GetExecutingAssembly().GetName().Version.ToString(3),
                Dock = DockStyle.Bottom,
                Height = 22,
                ForeColor = Theme.Muted,
                Font = Theme.Small,
            };

            _updateButton.Visible = false;
            _updateButton.Dock = DockStyle.Bottom;
            _updateButton.Click += async (s, e) => await ApplyUpdateAsync();

            var endWrap = new Panel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(0, 8, 0, 4), BackColor = Theme.Surface };
            _endButton.Dock = DockStyle.Fill;
            endWrap.Controls.Add(_endButton);
            _busy.Dock = DockStyle.Bottom;
            _busy.Height = 40;
            _busy.Visible = false;
            _busy.ForeColor = Theme.Warning;
            _busy.Font = Theme.Small;
            _busy.TextAlign = ContentAlignment.MiddleLeft;
            _busy.AutoEllipsis = true;
            _busy.Cursor = Cursors.Hand;
            _busy.Click += (s, e) => { var t = Operations.Screen(); if (t != null) Open(t); };
            Operations.CurrentScreen = () => _activeTitle;
            Operations.Changed += ShowBusy;

            side.Controls.Add(_nav);
            side.Controls.Add(_found);
            side.Controls.Add(_busy);
            side.Controls.Add(endWrap);
            side.Controls.Add(_updateButton);
            side.Controls.Add(_version);
            side.Controls.Add(searchWrap);
            side.Controls.Add(sub);
            side.Controls.Add(logo);

            Controls.Add(_content);
            Controls.Add(side);

            // Le menu suit le déroulé d'un dépannage : commencer, comprendre, réparer, sauver ou réinstaller
            AddModule("Bilan", () => new SummaryModule());
            AddModule("Scénarios", () => new ScenariosModule(), winpe: false);

            AddSection("Diagnostiquer");
            AddModule("Disques", () => new DisksModule());
            AddModule("Performances", () => new PerformanceModule(), winpe: false);
            AddModule("Plantages", () => new CrashModule());
            AddModule("Système", () => new SystemModule());
            AddModule("Réseau", () => new NetworkModule());

            AddSection("Réparer");
            AddModule("Réparations", () => new RepairModule());
            AddModule("Pilotes", () => new DriversModule(), winpe: false);
            AddModule(DeviceRepairModule.ModuleTitle, () => new DeviceRepairModule(), winpe: false);
            AddModule("Nettoyage", () => new CleanupModule(), winpe: false);
            AddModule("Démarrage", () => new StartupModule(), winpe: false);
            AddModule("Logiciels", () => new SoftwareModule(), winpe: false);

            AddSection("Sauver et installer");
            AddModule("Sauvegarde", () => new BackupModule());
            AddModule("Image et clonage", () => new ImageModule());
            AddModule("Partitions", () => new PartitionsModule());
            AddModule(Env.IsWinPE ? "Outils WinPE" : "Clé WinPE", () => new WinPEModule());

            // Toujours visible en bas : on termine chaque intervention par là
            _items.Add(("Fin d'intervention", () => new EndModule(), _endButton));
            _endButton.Click += (s, e) => Select(_endButton);

            Shown += async (s, e) =>
            {
                if (_items.Count > 0) Select(_items[0].button);
                await CheckUpdateAsync();
            };
            FormClosing += OnClosing;
        }

        /// <summary>Prévient avant de quitter pendant une opération longue (clonage, image, formatage, sauvegarde…).</summary>
        void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.ApplicationExitCall) return;
            var running = Operations.Current();
            if (running.Length == 0) return;
            if (e.CloseReason == CloseReason.WindowsShutDown)
            {
                // Windows Update qui redémarre le PC en plein clonage : Windows affiche la raison et laisse choisir
                try { ShutdownBlockReasonCreate(Handle, "Opération en cours : " + string.Join(", ", running)); } catch { }
                e.Cancel = true;
                return;
            }
            var answer = DarkMessageBox.Show(this,
                "Opération en cours : " + string.Join(", ", running) + ".\n\n"
                + "Fermer maintenant peut laisser un disque ou des fichiers dans un état incomplet (un clonage ou une restauration interrompus rendent le disque de destination inutilisable).\n\n"
                + "Fermer quand même ?",
                "Rsolve", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) e.Cancel = true;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern bool ShutdownBlockReasonCreate(IntPtr hwnd, string reason);

        /// <summary>« En cours : clonage » au-dessus de « Fin d'intervention », visible depuis tous les écrans.</summary>
        void ShowBusy()
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    var names = Operations.Current();
                    _busy.Text = names.Length == 0 ? "" : "● En cours : " + string.Join(", ", names);
                    _busy.Visible = names.Length > 0;
                }));
            }
            catch (InvalidOperationException) { }
        }

        // ---------- Menu qui s'adapte à la hauteur ----------

        bool _fitting;

        /// <summary>Tous les écrans doivent tenir sans barre de défilement, même sur un portable en 1366 × 768 : les lignes se resserrent.</summary>
        void FitNav()
        {
            if (_fitting || _nav.ClientSize.Height < 50) return;
            _fitting = true;
            try
            {
                var buttons = _nav.Controls.OfType<Button>().ToList();
                var labels = _nav.Controls.OfType<Label>().ToList();
                if (buttons.Count == 0) return;
                int fixedPart = _nav.Padding.Vertical + buttons.Sum(b => b.Margin.Vertical) + 2;
                // Peu de place : les titres de groupe se resserrent aussi
                var tight = _nav.Height < fixedPart + labels.Count * Scaling.Px(28) + buttons.Count * Scaling.Px(28);
                foreach (var l in labels)
                {
                    var m = new Padding(0, tight ? 1 : Scaling.Px(4), 0, 0);
                    if (l.Margin != m) l.Margin = m;
                    if (l.Height != Scaling.Px(tight ? 19 : 24)) l.Height = Scaling.Px(tight ? 19 : 24);
                }
                int free = _nav.Height - fixedPart - labels.Sum(l => l.Height + l.Margin.Vertical);
                int h = Math.Max(Scaling.Px(23), Math.Min(Scaling.Px(34), free / buttons.Count));
                foreach (var b in buttons) if (b.Height != h) b.Height = h;
                // Largeur disponible, moins la barre de défilement si elle est quand même là
                var w = _nav.ClientSize.Width - 2;
                foreach (Control c in _nav.Controls) if (c.Width != w) c.Width = w;
            }
            finally { _fitting = false; }
        }

        // ---------- Recherche ----------

        readonly FlowLayoutPanel _found = new FlowLayoutPanel();
        readonly DarkTextBox _search = new DarkTextBox { Placeholder = "Rechercher (Ctrl+K)" };
        readonly Label _busy = new Label();
        Label _version;
        string _activeTitle;

        /// <summary>Captures d'écran (Captures.cs) : fenêtre plus grande que l'écran de la machine de test.</summary>
        public Size? FreeSize;

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x24 || !FreeSize.HasValue) return;   // WM_GETMINMAXINFO : ptMaxTrackSize
            System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 32, FreeSize.Value.Width);
            System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 36, FreeSize.Value.Height);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.K) || keyData == (Keys.Control | Keys.F)) { _search.Focus(); _search.SelectAll(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>« imprimante », « wifi », « écran bleu »… : montre les outils qui correspondent à la place du menu.</summary>
        void ShowResults()
        {
            var q = _search.Text.Trim();
            Ui.Empty(_found);
            if (q.Length > 0)
            {
                var hits = ActionIndex.Find(q).Where(a => (a.WinPE ?? Env.IsWinPE) == Env.IsWinPE && _items.Any(i => i.title == a.Module)).Take(12).ToList();
                foreach (var a in hits)
                {
                    var action = a;
                    var b = NavButton(a.Label);
                    b.Font = Theme.Body;
                    b.Text = a.Label;
                    b.Padding = new Padding(6, 0, 0, 0);
                    b.Click += (s, e) => { _search.Clear(); Open(action.Module, action.Card); };
                    _found.Controls.Add(b);
                }
                if (hits.Count == 0) _found.Controls.Add(new Label { Text = "Rien trouvé pour « " + q + " ».", ForeColor = Theme.Muted, Font = Theme.Small, Height = 40, TextAlign = ContentAlignment.MiddleLeft });
            }
            _found.Visible = q.Length > 0;
            _nav.Visible = q.Length == 0;
        }

        readonly RButton _updateButton = new RButton("Mise à jour disponible", true);
        RsolvePilotes.Services.UpdateInfo _update;

        async System.Threading.Tasks.Task CheckUpdateAsync()
        {
            if (Env.IsWinPE) return;
            RsolvePilotes.Services.UpdateService.Repo = "Raphh31/rsolve-boite-a-outils";
            RsolvePilotes.Services.UpdateService.AssetName = "RsolveBoiteAOutils.exe";
            RsolvePilotes.Infra.Http.Init();
            _update = await System.Threading.Tasks.Task.Run(() => RsolvePilotes.Services.UpdateService.Check());
            if (_update == null) return;
            _updateButton.Text = "Version " + _update.Version.ToString(3) + " disponible";
            _updateButton.Visible = true;
            _version.Visible = false;   // le bouton dit déjà l'essentiel, et la place manque sur un petit écran
        }

        async System.Threading.Tasks.Task ApplyUpdateAsync()
        {
            if (_update == null) return;
            if (DarkMessageBox.Show(this, "Installer la version " + _update.Version.ToString(3) + " ? La boîte à outils va se fermer puis se relancer.",
                    "Rsolve", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            var info = _update;
            var r = await System.Threading.Tasks.Task.Run(() => RsolvePilotes.Services.UpdateService.Apply(info));
            if (r.Ok) Application.Exit();
            else DarkMessageBox.Show(this, r.Message, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        readonly Button _endButton = NavButton("Fin d'intervention", true);

        /// <summary>Titre de groupe dans le menu (« Diagnostiquer », « Réparer »…).</summary>
        void AddSection(string title)
        {
            _nav.Controls.Add(new Label
            {
                Text = title.ToUpperInvariant(),
                Width = 194,
                Height = 24,
                ForeColor = Theme.Muted,
                Font = Theme.F("Segoe UI Semibold", 8f),
                TextAlign = ContentAlignment.BottomLeft,
                Padding = new Padding(10, 0, 0, 3),
                Margin = new Padding(0, 4, 0, 0),
                BackColor = Theme.Surface,
            });
        }

        static Button NavButton(string title, bool accent = false)
        {
            var b = new Button
            {
                Text = "   " + title,
                Width = 194,
                Height = accent ? 40 : 34,
                FlatStyle = FlatStyle.Flat,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Theme.Muted,
                BackColor = Theme.Surface,
                Font = Theme.F("Segoe UI", 10.5f),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 0, 1),
                UseMnemonic = false,
            };
            b.FlatAppearance.BorderSize = accent ? 1 : 0;
            b.FlatAppearance.BorderColor = Theme.Accent;
            b.FlatAppearance.MouseOverBackColor = Theme.Hover;
            b.FlatAppearance.MouseDownBackColor = Theme.Surface2;
            if (accent) b.ForeColor = Theme.Accent;
            return b;
        }

        void AddModule(string title, Func<ModuleView> factory, bool winpe = true)
        {
            // Certains modules n'ont pas de sens dans WinPE (ils agissent sur le Windows en cours)
            if (Env.IsWinPE && !winpe) return;
            var b = NavButton(title);
            b.Click += (s, e) => Select(b);
            _nav.Controls.Add(b);
            _items.Add((title, factory, b));
        }

        /// <summary>Construit un écran sans l'afficher (auto-test).</summary>
        public ModuleView CreateModule(string title) => _items.First(i => i.title == title).factory();

        /// <summary>Titres des écrans, dans l'ordre du menu.</summary>
        public IEnumerable<string> Titles => _items.Select(i => i.title);

        /// <summary>Écran affiché en ce moment.</summary>
        public ModuleView ActiveView => _active != null && _views.TryGetValue(_active, out var v) ? v : null;

        /// <summary>Ouvre un module par son titre (depuis un autre module : « ouvrir la Sauvegarde »…). Faux s'il n'existe pas ici.</summary>
        public bool Open(string title, string card = null)
        {
            var item = _items.FirstOrDefault(i => string.Equals(i.title, title, StringComparison.OrdinalIgnoreCase));
            if (item.button == null) return false;
            Select(item.button);
            // Après la mise en page de l'écran, sinon les positions ne sont pas encore bonnes
            if (!string.IsNullOrEmpty(card) && IsHandleCreated) BeginInvoke((Action)(() => ActiveView?.Reveal(card)));
            return true;
        }

        void Select(Button b)
        {
            if (_active != null) { _active.BackColor = Theme.Surface; _active.ForeColor = _active == _endButton ? Theme.Accent : Theme.Muted; }
            var previous = ActiveView;
            _active = b;
            _activeTitle = _items.Find(i => i.button == b).title;
            b.BackColor = Theme.Surface2;
            b.ForeColor = b == _endButton ? Theme.Accent : Theme.Text;

            if (!_views.TryGetValue(b, out var view))
            {
                var item = _items.Find(i => i.button == b);
                view = item.factory();
                _views[b] = view;
                _content.Controls.Add(view);
                view.BringToFront();
                if (previous != null) previous.Visible = false;
                view.OnFirstShow();
            }
            else if (view != previous)
            {
                view.Visible = true;
                view.BringToFront();
                if (previous != null) previous.Visible = false;
            }
            view.OnShow();
        }
    }
}

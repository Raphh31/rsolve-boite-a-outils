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

        protected void Safe(Action a)
        {
            if (IsDisposed) return;
            if (InvokeRequired) BeginInvoke(a); else a();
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
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1180, 780);
            MinimumSize = new Size(960, 620);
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
                Height = 30,
                ForeColor = Theme.Muted,
                Font = Theme.Body,
                TextAlign = ContentAlignment.MiddleCenter,
            };

            _nav.Dock = DockStyle.Fill;
            _nav.FlowDirection = FlowDirection.TopDown;
            _nav.WrapContents = false;
            _nav.AutoScroll = true;
            _nav.Padding = new Padding(0, 6, 0, 0);
            // Les boutons prennent la largeur disponible (moins la barre de défilement si elle apparaît)
            _nav.Layout += (s, e) =>
            {
                var w = _nav.ClientSize.Width - 2;
                foreach (Control c in _nav.Controls) if (c.Width != w) c.Width = w;
            };

            var version = new Label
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
            side.Controls.Add(_nav);
            side.Controls.Add(endWrap);
            side.Controls.Add(_updateButton);
            side.Controls.Add(version);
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
            // Fermeture de Windows ou mise à jour de l'appli : on ne bloque pas
            if (e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.ApplicationExitCall) return;
            var running = Operations.Current();
            if (running.Length == 0) return;
            var answer = DarkMessageBox.Show(this,
                "Opération en cours : " + string.Join(", ", running) + ".\n\n"
                + "Fermer maintenant peut laisser un disque ou des fichiers dans un état incomplet (un clonage ou une restauration interrompus rendent le disque de destination inutilisable).\n\n"
                + "Fermer quand même ?",
                "Rsolve", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) e.Cancel = true;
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
                Height = 26,
                ForeColor = Theme.Muted,
                Font = new Font("Segoe UI Semibold", 8f),
                TextAlign = ContentAlignment.BottomLeft,
                Padding = new Padding(10, 0, 0, 3),
                Margin = new Padding(0, 8, 0, 2),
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
                Font = new Font("Segoe UI", 10.5f),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 0, 2),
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

        /// <summary>Titres des écrans, dans l'ordre du menu.</summary>
        public IEnumerable<string> Titles => _items.Select(i => i.title);

        /// <summary>Écran affiché en ce moment.</summary>
        public ModuleView ActiveView => _active != null && _views.TryGetValue(_active, out var v) ? v : null;

        /// <summary>Ouvre un module par son titre (depuis un autre module : « ouvrir la Sauvegarde »…). Faux s'il n'existe pas ici.</summary>
        public bool Open(string title)
        {
            var item = _items.FirstOrDefault(i => string.Equals(i.title, title, StringComparison.OrdinalIgnoreCase));
            if (item.button == null) return false;
            Select(item.button);
            return true;
        }

        void Select(Button b)
        {
            if (_active != null) { _active.BackColor = Theme.Surface; _active.ForeColor = _active == _endButton ? Theme.Accent : Theme.Muted; }
            _active = b;
            b.BackColor = Theme.Surface2;
            b.ForeColor = b == _endButton ? Theme.Accent : Theme.Text;

            if (!_views.TryGetValue(b, out var view))
            {
                var item = _items.Find(i => i.button == b);
                view = item.factory();
                _views[b] = view;
                _content.Controls.Add(view);
                view.OnFirstShow();
            }
            view.BringToFront();
        }
    }
}

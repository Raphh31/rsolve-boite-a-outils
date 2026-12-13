using System;
using System.Collections.Generic;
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
        readonly List<(Func<ModuleView> factory, Button button)> _items = new List<(Func<ModuleView>, Button)>();
        readonly Dictionary<Button, ModuleView> _views = new Dictionary<Button, ModuleView>();
        Button _active;

        public MainForm()
        {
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
            _nav.Padding = new Padding(0, 12, 0, 0);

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

            side.Controls.Add(_nav);
            side.Controls.Add(_updateButton);
            side.Controls.Add(version);
            side.Controls.Add(sub);
            side.Controls.Add(logo);

            Controls.Add(_content);
            Controls.Add(side);

            AddModule("Bilan", () => new SummaryModule());
            AddModule("Disques", () => new DisksModule());
            AddModule("Partitions", () => new PartitionsModule());
            AddModule("Pilotes", () => new DriversModule(), winpe: false);
            AddModule("Performances", () => new PerformanceModule(), winpe: false);
            AddModule("Sauvegarde", () => new BackupModule());
            AddModule("Image et clonage", () => new ImageModule());
            AddModule("Plantages", () => new CrashModule());
            AddModule("Réparations", () => new RepairModule());
            AddModule("Nettoyage", () => new CleanupModule(), winpe: false);
            AddModule("Démarrage", () => new StartupModule(), winpe: false);
            AddModule("Logiciels", () => new SoftwareModule(), winpe: false);
            AddModule("Réseau", () => new NetworkModule());
            AddModule("Système", () => new SystemModule());
            AddModule(Env.IsWinPE ? "Outils WinPE" : "Clé WinPE", () => new WinPEModule());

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
            var answer = MessageBox.Show(this,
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
            if (MessageBox.Show(this, "Installer la version " + _update.Version.ToString(3) + " ? La boîte à outils va se fermer puis se relancer.",
                    "Rsolve", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            var info = _update;
            var r = await System.Threading.Tasks.Task.Run(() => RsolvePilotes.Services.UpdateService.Apply(info));
            if (r.Ok) Application.Exit();
            else MessageBox.Show(this, r.Message, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        void AddModule(string title, Func<ModuleView> factory, bool winpe = true)
        {
            // Certains modules n'ont pas de sens dans WinPE (ils agissent sur le Windows en cours)
            if (Env.IsWinPE && !winpe) return;
            var b = new Button
            {
                Text = "   " + title,
                Width = 194,
                Height = 38,
                FlatStyle = FlatStyle.Flat,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Theme.Muted,
                BackColor = Theme.Surface,
                Font = new Font("Segoe UI", 10.5f),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 0, 4),
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Theme.Hover;
            b.FlatAppearance.MouseDownBackColor = Theme.Surface2;
            b.Click += (s, e) => Select(b);
            _nav.Controls.Add(b);
            _items.Add((factory, b));
        }

        void Select(Button b)
        {
            if (_active != null) { _active.BackColor = Theme.Surface; _active.ForeColor = Theme.Muted; }
            _active = b;
            b.BackColor = Theme.Surface2;
            b.ForeColor = Theme.Text;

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

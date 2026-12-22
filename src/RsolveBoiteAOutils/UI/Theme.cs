using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Rsolve.UI
{
    /// <summary>Palette et polices Rsolve (thème sombre des applis, voir la charte).</summary>
    public static class Theme
    {
        public static readonly Color Bg = ColorTranslator.FromHtml("#0A1A2B");
        public static readonly Color Surface = ColorTranslator.FromHtml("#10243A");
        public static readonly Color Surface2 = ColorTranslator.FromHtml("#163050");
        public static readonly Color Hover = ColorTranslator.FromHtml("#1B3A5E");
        public static readonly Color Line = ColorTranslator.FromHtml("#22405F");
        public static readonly Color Text = ColorTranslator.FromHtml("#E8EEF3");
        public static readonly Color Muted = ColorTranslator.FromHtml("#8CA3BA");
        public static readonly Color Accent = ColorTranslator.FromHtml("#14B8A6");
        public static readonly Color AccentHover = ColorTranslator.FromHtml("#2DD4BF");
        public static readonly Color OnAccent = ColorTranslator.FromHtml("#04342C");
        public static readonly Color Warning = ColorTranslator.FromHtml("#F2B84B");
        public static readonly Color Danger = ColorTranslator.FromHtml("#EF6B6B");
        public static readonly Color Success = ColorTranslator.FromHtml("#34D399");

        public static readonly Font Body = F("Segoe UI", 9.75f);
        public static readonly Font Small = F("Segoe UI", 8.75f);
        public static readonly Font Bold = F("Segoe UI Semibold", 9.75f);
        public static readonly Font H2 = F("Segoe UI Semibold", 12.5f);
        public static readonly Font H1 = F("Segoe UI Semibold", 16f);
        public static readonly Font Big = F("Segoe UI Semibold", 26f);
        public static readonly Font Mono = F("Consolas", 9.5f);

        /// <summary>Police du thème (suit l'échelle forcée des essais).</summary>
        public static Font F(string family, float size) => new Font(UiFonts.Pick(family), size * Scaling.FontBoost);

        /// <summary>Premier fond opaque en remontant les parents : les rangées sont transparentes, et « transparent » se dessine en noir.</summary>
        public static Color Behind(Control c)
        {
            for (var p = c?.Parent; p != null; p = p.Parent)
                if (p.BackColor.A == 255) return p.BackColor;
            return Bg;
        }

        public static Color Mix(Color a, Color b, double t)
            => Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

        public static GraphicsPath Rounded(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = radius * 2;
            if (radius <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    /// <summary>Bouton plat aux couleurs Rsolve (principal turquoise ou secondaire en contour).</summary>
    public class RButton : Button
    {
        bool _primary;
        bool _hover;

        public RButton(string text, bool primary = false)
        {
            Text = text;
            _primary = primary;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Font = primary ? Theme.Bold : Theme.Body;
            Cursor = Cursors.Hand;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(10, 5, 10, 5);
            Margin = new Padding(0, 0, 8, 8);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            MouseEnter += (s, e) => { _hover = true; Invalidate(); };
            MouseLeave += (s, e) => { _hover = false; Invalidate(); };
            GotFocus += (s, e) => Invalidate();
            LostFocus += (s, e) => Invalidate();
            EnabledChanged += (s, e) => { if (!Enabled) _hover = false; Invalidate(); };
        }

        public bool Primary { get => _primary; set { _primary = value; Font = value ? Theme.Bold : Theme.Body; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Behind(this));
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.Rounded(r, Scaling.Px(7)))
            {
                Color fill, border, text;
                if (_primary)
                {
                    fill = _hover ? Theme.AccentHover : Theme.Accent;
                    border = fill;
                    text = Theme.OnAccent;
                }
                else
                {
                    fill = _hover ? Theme.Hover : Theme.Mix(Theme.Behind(this), Theme.Surface2, 0.55);
                    // Bord turquoise au survol et quand le bouton a le focus clavier (Tab)
                    border = _hover || Focused ? Theme.Accent : Theme.Line;
                    text = Theme.Text;
                }
                if (!Enabled) { fill = Theme.Mix(Theme.Behind(this), Theme.Surface2, 0.35); text = Theme.Mix(Theme.Muted, Theme.Bg, 0.35); border = fill; }
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                using (var p = new Pen(border)) g.DrawPath(p, path);
                // Focus clavier bien visible aussi sur un bouton turquoise
                if (_primary && Focused && ShowFocusCues)
                    using (var inner = Theme.Rounded(Rectangle.Inflate(r, -3, -3), Scaling.Px(5)))
                    using (var p = new Pen(Theme.OnAccent)) g.DrawPath(p, inner);
                TextRenderer.DrawText(g, Text, Font, r, text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }
    }

    /// <summary>
    /// Pile verticale : chaque enfant prend toute la largeur (les textes passent à la ligne),
    /// et la pile ajuste sa propre hauteur. Base de toutes les pages et cartes.
    /// </summary>
    public class VStack : Panel
    {
        public bool AutoHeight = true;

        public VStack()
        {
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        int Measure(int width, bool apply)
        {
            int y = Padding.Top;
            int w = width - Padding.Horizontal;
            foreach (Control c in Controls)
            {
                if (!c.Visible) continue;
                int cw = Math.Max(10, w - c.Margin.Horizontal);
                int h, cwidth = cw;
                if (c is Label l && l.AutoSize)
                {
                    var p = LabelSize(l, cw, apply);
                    cwidth = Math.Min(p.Width, cw);
                    h = p.Height;
                }
                // Une zone de texte se dit « taille automatique » et ne demanderait qu'une ligne : on garde sa hauteur
                else if (c is TextBoxBase)
                {
                    h = c.Height;
                    if (!((TextBoxBase)c).Multiline) cwidth = Math.Min(c.Width, cw);
                }
                else if (c is VStack || c.AutoSize)
                {
                    var p = c.GetPreferredSize(new Size(cw, 0));
                    h = p.Height;
                    if (!Stretches(c)) cwidth = Math.Min(p.Width, cw);
                }
                else
                {
                    h = c.Height;
                    if (!Stretches(c)) cwidth = Math.Min(c.Width, cw);
                }

                if (apply)
                {
                    c.SetBounds(Padding.Left + c.Margin.Left, y + c.Margin.Top, cwidth, h);
                    // Une pile recalcule sa hauteur quand sa largeur change : c'est la vraie hauteur qui compte
                    if (c is VStack) h = c.Height;
                }
                y += c.Margin.Top + h + c.Margin.Bottom;
            }
            return y + Padding.Bottom;
        }

        /// <summary>
        /// Taille d'un texte pour cette largeur. La largeur maximale gardée de l'affichage d'avant (fenêtre plus étroite)
        /// ne doit pas compter, sinon la hauteur est surestimée et la page se retrouve pleine de trous.
        /// </summary>
        static Size LabelSize(Label l, int width, bool apply)
        {
            var max = new Size(width, 0);
            if (l.MaximumSize == max) return l.GetPreferredSize(max);
            if (apply) { l.MaximumSize = max; return l.GetPreferredSize(max); }
            var t = TextRenderer.MeasureText(string.IsNullOrEmpty(l.Text) ? " " : l.Text, l.Font, new Size(width - l.Padding.Horizontal, int.MaxValue),
                TextFormatFlags.WordBreak | (l.UseMnemonic ? 0 : TextFormatFlags.NoPrefix));
            return new Size(t.Width + l.Padding.Horizontal, t.Height + l.Padding.Vertical);
        }

        /// <summary>Conteneurs, tableaux et barres prennent toute la largeur ; boutons et pastilles gardent la leur.</summary>
        static bool Stretches(Control c)
            => c is Panel || c is DataGridView || c is TextBoxBase || c is FillBar || c is ProgressBar || c is ListView
               || (c.Anchor & (AnchorStyles.Left | AnchorStyles.Right)) == (AnchorStyles.Left | AnchorStyles.Right);

        public override Size GetPreferredSize(Size proposed)
        {
            var w = proposed.Width > 0 ? proposed.Width : Width;
            return new Size(w, Measure(w, false));
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            // Grandir peut faire apparaître la barre de défilement de la page, donc réduire notre largeur pendant ce calcul.
            // Windows Forms ignore alors la demande de recalcul (on est déjà dedans) : sans cette boucle, les cartes dépassent à droite.
            for (int i = 0; i < 3; i++)
            {
                var width = ClientSize.Width;
                var h = Measure(width, true);
                if (AutoHeight && Dock != DockStyle.Fill && Height != h) Height = h;
                if (ClientSize.Width == width) break;
            }
        }

        protected override void OnControlAdded(ControlEventArgs e)
        {
            base.OnControlAdded(e);
            e.Control.SizeChanged += (s, a) => PerformLayout();
            e.Control.VisibleChanged += (s, a) => PerformLayout();
        }
    }

    /// <summary>Page qui défile, avec une pile verticale dedans.</summary>
    public class ScrollPage : Panel
    {
        public readonly VStack Body = new VStack { Dock = DockStyle.Top, Padding = new Padding(20, 16, 20, 20) };

        public ScrollPage()
        {
            AutoScroll = true;
            BackColor = Theme.Bg;
            Dock = DockStyle.Fill;
            Controls.Add(Body);
        }

        public void Add(Control c) => Body.Controls.Add(c);
        public void Clear() => Ui.Empty(Body);

        /// <summary>Fait défiler de tant de pixels (négatif : vers le haut).</summary>
        public void ScrollBy(int pixels)
        {
            var y = Math.Max(0, -AutoScrollPosition.Y + pixels);
            AutoScrollPosition = new Point(0, y);
        }

        /// <summary>Amène une carte en haut de l'écran.</summary>
        public void ScrollTo(Control c)
        {
            if (c == null || !Contains(c)) return;
            var y = c.PointToScreen(Point.Empty).Y - Body.PointToScreen(Point.Empty).Y;
            AutoScrollPosition = new Point(0, Math.Max(0, y - Scaling.Px(12)));
        }

        /// <summary>Un clic dans une grande carte ne doit pas faire sauter la page : on ne défile que si le contrôle est hors de l'écran.</summary>
        protected override Point ScrollToControl(Control activeControl)
        {
            var r = RectangleToClient(activeControl.RectangleToScreen(activeControl.ClientRectangle));
            return ClientRectangle.IntersectsWith(r) ? DisplayRectangle.Location : base.ScrollToControl(activeControl);
        }
    }

    /// <summary>Carte : fond légèrement plus clair, bord fin, coins arrondis.</summary>
    public class Card : VStack
    {
        public Color BorderColor = Theme.Line;

        public Card()
        {
            BackColor = Theme.Surface;
            Padding = new Padding(16, 12, 16, 12);
            Margin = new Padding(0, 0, 0, 10);
            SetStyle(ControlStyles.UserPaint, true);
        }

        /// <summary>Titre de la carte (sert à la recherche et aux raccourcis « ouvrir la réparation »).</summary>
        public string Title { get; private set; } = "";

        /// <summary>Entoure la carte de turquoise un instant : « c'est ici ».</summary>
        public void Flash()
        {
            var back = BorderColor;
            BorderColor = Theme.Accent;
            Invalidate();
            var t = new Timer { Interval = 1600 };
            t.Tick += (s, e) => { t.Dispose(); if (IsDisposed) return; BorderColor = back; Invalidate(); };
            t.Start();
        }

        public Card(string title, string hint = null) : this()
        {
            Title = title;
            Controls.Add(Ui.Label(title, Theme.H2));
            if (!string.IsNullOrEmpty(hint)) Controls.Add(Ui.Muted(hint));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Behind(this));
            using (var path = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Scaling.Px(9)))
            using (var b = new SolidBrush(BackColor))
            using (var p = new Pen(BorderColor))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
        }
    }

    /// <summary>Petite pastille de statut.</summary>
    public class Pill : Control, ISelfScaled
    {
        public Color Fill = Theme.Surface2;

        public Pill(string text, Color fg, Color fill)
        {
            Text = text;
            ForeColor = fg;
            Fill = fill;
            Font = Theme.Small;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            Fit();
        }

        public void Set(string text, Color fg, Color fill) { Text = text; ForeColor = fg; Fill = fill; Fit(); Invalidate(); }

        void Fit()
        {
            var s = TextRenderer.MeasureText(Text, Font);
            Size = new Size(s.Width + Scaling.Px(14), s.Height + Scaling.Px(4));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Behind(this));
            using (var path = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), (Height - 1) / 2))
            using (var b = new SolidBrush(Fill))
                g.FillPath(b, path);
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        public static Color SoftOf(Color c) => Theme.Mix(Theme.Surface, c, 0.22);
    }

    /// <summary>Jauge circulaire de santé (comme Hard Disk Sentinel / CrystalDiskInfo, en plus lisible).</summary>
    public class HealthGauge : Control
    {
        int _value;
        string _label = "";
        Color _color = Theme.Accent;
        bool _unknown = true;

        public HealthGauge()
        {
            Size = new Size(120, 120);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public void Set(int value, string label, Color color, bool unknown)
        {
            _value = value; _label = label; _color = color; _unknown = unknown;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Behind(this));
            int stroke = Math.Max(8, Width / 12);
            var r = new Rectangle(stroke / 2 + 2, stroke / 2 + 2, Width - stroke - 4, Height - stroke - 4);
            using (var bg = new Pen(Theme.Surface2, stroke))
                g.DrawArc(bg, r, 135, 270);
            if (!_unknown)
                using (var fg = new Pen(_color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(fg, r, 135, Math.Max(1, 270f * _value / 100f));
            var big = _unknown ? "?" : _value + " %";
            var rect = new Rectangle(0, Height / 2 - Scaling.Px(26), Width, Scaling.Px(40));
            TextRenderer.DrawText(g, big, Theme.Big, rect, Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, _label, Theme.Body, new Rectangle(0, Height / 2 + Scaling.Px(12), Width, Scaling.Px(22)), _unknown ? Theme.Muted : _color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>Barre de remplissage (espace disque, capacité batterie…).</summary>
    public class FillBar : Control
    {
        double _ratio;
        Color _color = Theme.Accent;

        public FillBar()
        {
            Height = 8;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public void Set(double ratio, Color color) { _ratio = Math.Max(0, Math.Min(1, ratio)); _color = color; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Behind(this));
            using (var path = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), (Height - 1) / 2))
            using (var b = new SolidBrush(Theme.Surface2)) g.FillPath(b, path);
            var w = (int)((Width - 1) * _ratio);
            if (w > Height)
                using (var path = Theme.Rounded(new Rectangle(0, 0, w, Height - 1), (Height - 1) / 2))
                using (var b = new SolidBrush(_color)) g.FillPath(b, path);
        }
    }

    /// <summary>Case à cocher dessinée aux couleurs du thème (celle de Windows garde un carré blanc).</summary>
    public class DarkCheck : CheckBox
    {
        bool _hover;

        public DarkCheck()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            MouseEnter += (s, e) => { _hover = true; Invalidate(); };
            MouseLeave += (s, e) => { _hover = false; Invalidate(); };
        }

        public override Size GetPreferredSize(Size proposed)
        {
            var t = TextRenderer.MeasureText(Text ?? "", Font, Size.Empty, TextFormatFlags.NoPrefix);
            return new Size(t.Width + Scaling.Px(26), Math.Max(Scaling.Px(20), t.Height + Scaling.Px(4)));
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); if (AutoSize) Size = GetPreferredSize(Size.Empty); Invalidate(); }
        protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Behind(this));
            int s = Scaling.Px(15), y = (Height - s) / 2;
            var box = new Rectangle(1, y, s, s);
            var accent = Enabled ? Theme.Accent : Theme.Mix(Theme.Accent, Theme.Bg, 0.5);
            using (var path = Theme.Rounded(box, Scaling.Px(4)))
            {
                using (var b = new SolidBrush(Checked ? accent : (_hover ? Theme.Hover : Theme.Surface2))) g.FillPath(b, path);
                using (var p = new Pen(Checked ? accent : (_hover || Focused ? Theme.Accent : Theme.Line))) g.DrawPath(p, path);
            }
            if (Checked)
            {
                using (var p = new Pen(Theme.OnAccent, Scaling.Px(2f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLines(p, new[] { new PointF(box.X + s * 0.25f, box.Y + s * 0.52f), new PointF(box.X + s * 0.45f, box.Y + s * 0.73f), new PointF(box.X + s * 0.78f, box.Y + s * 0.28f) });
            }
            var color = Enabled ? ForeColor : Theme.Mix(ForeColor, Theme.Bg, 0.5);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(box.Right + Scaling.Px(7), 0, Width - box.Right - Scaling.Px(7), Height), color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>
    /// Liste déroulante aux couleurs du thème. En style « Flat », celle de Windows garde un bouton et un cadre
    /// gris clair, et la ligne choisie en bleu : on repeint le cadre et la flèche, et on dessine les lignes.
    /// </summary>
    public class DarkCombo : ComboBox
    {
        bool _hover;

        public DarkCombo()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            FlatStyle = FlatStyle.Flat;
            DrawMode = DrawMode.OwnerDrawFixed;
            BackColor = Theme.Surface2;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            MouseEnter += (s, e) => { _hover = true; Invalidate(); };
            MouseLeave += (s, e) => { _hover = false; Invalidate(); };
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            ItemHeight = Math.Max(Scaling.Px(18), TextRenderer.MeasureText("Ag", Font).Height + Scaling.Px(4));
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        /// <summary>
        /// La molette au-dessus d'une liste fermée changerait le choix sans qu'on s'en rende compte (un disque, une
        /// partition…) : elle fait défiler la page à la place.
        /// </summary>
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (DroppedDown) { base.OnMouseWheel(e); return; }
            Wheel.ToPage(this, e);
        }

        /// <summary>La liste ouverte s'élargit pour montrer les noms en entier.</summary>
        protected override void OnDropDown(EventArgs e)
        {
            int w = Width;
            foreach (var i in Items) w = Math.Max(w, TextRenderer.MeasureText(GetItemText(i), Font).Width + SystemInformation.VerticalScrollBarWidth + Scaling.Px(8));
            DropDownWidth = Math.Min(w, Scaling.Px(700));
            base.OnDropDown(e);
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) { using (var b = new SolidBrush(BackColor)) e.Graphics.FillRectangle(b, e.Bounds); return; }
            var editPart = (e.State & DrawItemState.ComboBoxEdit) != 0;
            var selected = !editPart && (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(selected ? Theme.Hover : BackColor)) e.Graphics.FillRectangle(b, e.Bounds);
            var color = !Enabled ? Theme.Muted : ForeColor;
            TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, new Rectangle(e.Bounds.X + 4, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height), color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            // Après le dessin de Windows : cadre et bouton repeints par-dessus
            if (m.Msg != 0x000F || !IsHandleCreated) return;   // WM_PAINT
            try
            {
                using (var g = Graphics.FromHwnd(Handle))
                {
                    var r = ClientRectangle;
                    if (r.Width < 20 || r.Height < 8) return;
                    var w = SystemInformation.VerticalScrollBarWidth;
                    var btn = new Rectangle(r.Width - w - 1, 1, w, r.Height - 2);
                    using (var b = new SolidBrush(_hover && Enabled ? Theme.Hover : BackColor)) g.FillRectangle(b, btn);
                    using (var p = new Pen(BackColor)) g.DrawRectangle(p, 1, 1, r.Width - 3, r.Height - 3);
                    using (var p = new Pen(Focused || DroppedDown ? Theme.Accent : _hover && Enabled ? Theme.Muted : Theme.Line)) g.DrawRectangle(p, 0, 0, r.Width - 1, r.Height - 1);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    int cx = btn.X + btn.Width / 2, cy = btn.Y + btn.Height / 2;
                    using (var p = new Pen(Enabled ? Theme.Text : Theme.Muted, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLines(p, new[] { new PointF(cx - Scaling.Px(4f), cy - Scaling.Px(2f)), new PointF(cx, cy + Scaling.Px(2f)), new PointF(cx + Scaling.Px(4f), cy - Scaling.Px(2f)) });
                }
            }
            catch { }
        }
    }

    public static class Ui
    {
        public static Label Label(string text, Font font = null, Color? color = null, bool wrap = false)
        {
            var l = new Label
            {
                Text = text,
                Font = font ?? Theme.Body,
                ForeColor = color ?? Theme.Text,
                BackColor = Color.Transparent,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 4),
            };
            if (wrap) l.MaximumSize = new Size(820, 0);
            return l;
        }

        public static Label Muted(string text, bool wrap = true) => Label(text, Theme.Small, Theme.Muted, wrap);

        /// <summary>Ligne « libellé : valeur » sur deux colonnes.</summary>
        public static TableLayoutPanel KeyValues(IEnumerable<KeyValuePair<string, string>> rows, int labelWidth = 170)
        {
            var t = new TableLayoutPanel
            {
                ColumnCount = 2,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 4, 0, 4),
            };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Scaling.Px(labelWidth)));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var kv in rows)
            {
                t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                t.Controls.Add(Label(kv.Key, Theme.Body, Theme.Muted));
                var v = Label(kv.Value ?? "");
                v.MaximumSize = new Size(600, 0);
                t.Controls.Add(v);
            }
            return t;
        }

        public static void Fill(DataGridView g, int maxRows = 40)
        {
            var rows = Math.Min(Math.Max(1, g.Rows.Count), maxRows);
            g.Height = g.ColumnHeadersHeight + rows * g.RowTemplate.Height + 3;
        }

        public static FlowLayoutPanel Row(params Control[] controls)
        {
            var f = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 2, 0, 2),
            };
            f.ControlAdded += (s, e) => Align(e.Control);
            f.Controls.AddRange(controls);
            return f;
        }

        /// <summary>Dans une rangée, libellés, champs et boutons sont centrés sur la même ligne.</summary>
        static void Align(Control c)
        {
            if (!(c is Label || c is TextBoxBase || c is ButtonBase || c is ComboBox || c is Pill)) return;
            c.Anchor = AnchorStyles.None;
            c.Margin = new Padding(c.Margin.Left, 3, Math.Max(c.Margin.Right, 6), 3);
        }

        /// <summary>Vide un conteneur en libérant ce qu'il contenait (sinon chaque « Actualiser » garde des poignées Windows).</summary>
        public static void Empty(Control container)
        {
            var old = new List<Control>();
            foreach (Control c in container.Controls) old.Add(c);
            container.SuspendLayout();
            container.Controls.Clear();
            foreach (var c in old) c.Dispose();
            container.ResumeLayout(true);
        }

        /// <summary>Tableau du thème. empty : message affiché tant qu'il est vide (il ne prend alors qu'une ligne de haut).</summary>
        public static DarkGrid Grid(string empty = "")
        {
            var g = new DarkGrid
            {
                BackgroundColor = Theme.Surface,
                BorderStyle = BorderStyle.None,
                GridColor = Theme.Line,
                EnableHeadersVisualStyles = false,
                RowHeadersVisible = false,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                ReadOnly = true,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ColumnHeadersHeight = 30,
                Font = Theme.Body,
            };
            g.RowTemplate.Height = 26;
            g.ColumnHeadersDefaultCellStyle.BackColor = Theme.Surface2;
            g.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Muted;
            g.ColumnHeadersDefaultCellStyle.Font = Theme.Small;
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Surface2;
            g.DefaultCellStyle.BackColor = Theme.Surface;
            g.DefaultCellStyle.ForeColor = Theme.Text;
            g.DefaultCellStyle.SelectionBackColor = Theme.Hover;
            g.DefaultCellStyle.SelectionForeColor = Theme.Text;
            g.DefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
            if (empty.Length > 0) { g.EmptyText = empty; Fill(g); }
            return g;
        }

        /// <summary>Journal d'une opération : se remplit ligne par ligne, clic droit pour copier ou enregistrer.</summary>
        public static LogBox Console() => new LogBox();

        public static TextBox Input(string placeholder = "") => new DarkTextBox { Width = 240, Placeholder = placeholder };

        /// <summary>Zone de texte sur plusieurs lignes (notes).</summary>
        public static TextBox Notes(int height = 110) => new DarkTextBox { Multiline = true, Height = height, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };

        public static CheckBox Check(string text, bool on = false)
        {
            return new DarkCheck
            {
                Text = text,
                Checked = on,
                ForeColor = Theme.Text,
                BackColor = Color.Transparent,
                Font = Theme.Body,
                AutoSize = true,
                FlatStyle = FlatStyle.Flat,
                Margin = new Padding(0, 2, 12, 2),
            };
        }

        /// <summary>Menu du clic droit aux couleurs du thème (le fond vient de DarkWindows.EnableForApp).</summary>
        public static ContextMenuStrip Menu()
        {
            return new ContextMenuStrip
            {
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                Font = Theme.Body,
                ShowImageMargin = false,
                RenderMode = ToolStripRenderMode.ManagerRenderMode,
            };
        }

        /// <summary>Infobulles sombres (celles de Windows restent jaunes ou blanches quoi qu'on fasse sans les dessiner soi-même).</summary>
        public static ToolTip Tips()
        {
            var t = new ToolTip { AutoPopDelay = 20000, InitialDelay = 300, OwnerDraw = true };
            t.Popup += (s, e) =>
            {
                var text = t.GetToolTip(e.AssociatedControl) ?? "";
                var size = TextRenderer.MeasureText(text, Theme.Small, new Size(Scaling.Px(420), 0), TextFormatFlags.WordBreak);
                e.ToolTipSize = new Size(Math.Min(Scaling.Px(440), size.Width + Scaling.Px(20)), size.Height + Scaling.Px(14));
            };
            t.Draw += (s, e) =>
            {
                using (var b = new SolidBrush(Theme.Surface2)) e.Graphics.FillRectangle(b, e.Bounds);
                using (var p = new Pen(Theme.Line)) e.Graphics.DrawRectangle(p, new Rectangle(e.Bounds.X, e.Bounds.Y, e.Bounds.Width - 1, e.Bounds.Height - 1));
                var r = new Rectangle(e.Bounds.X + Scaling.Px(10), e.Bounds.Y + Scaling.Px(7), e.Bounds.Width - Scaling.Px(20), e.Bounds.Height - Scaling.Px(14));
                TextRenderer.DrawText(e.Graphics, e.ToolTipText, Theme.Small, r, Theme.Text, TextFormatFlags.WordBreak | TextFormatFlags.Left);
            };
            return t;
        }

        public static Color LevelColor(Rsolve.Disks.HealthLevel l)
        {
            switch (l)
            {
                case Rsolve.Disks.HealthLevel.Good: return Theme.Success;
                case Rsolve.Disks.HealthLevel.Caution: return Theme.Warning;
                case Rsolve.Disks.HealthLevel.Bad: return Theme.Danger;
                default: return Theme.Muted;
            }
        }
    }
}

using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace Rsolve.UI
{
    /// <summary>Contrôle qui calcule lui-même ses tailles (avec Scaling.Px) : l'agrandissement automatique n'y touche pas.</summary>
    public interface ISelfScaled { }

    /// <summary>
    /// Écrans réglés à 125, 150 % ou plus dans Windows (presque tous les portables) : les textes grandissent tout
    /// seuls, mais pas les marges et les tailles écrites en pixels. Chaque contrôle ajouté à une fenêtre est donc
    /// agrandi une fois, automatiquement (voir DarkWindows.Hook). Dans un dessin fait à la main : Scaling.Px(n).
    /// </summary>
    public static class Scaling
    {
        /// <summary>1 = 100 %, 1,25 = 125 %…</summary>
        public static readonly float Factor;
        /// <summary>Agrandissement des polices, seulement quand l'échelle est forcée pour un essai (« --echelle=1.5 »).</summary>
        public static readonly float FontBoost = 1f;

        static readonly ConditionalWeakTable<Control, object> Done = new ConditionalWeakTable<Control, object>();
        static readonly object Mark = new object();

        static Scaling()
        {
            float dpi = 96;
            try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) dpi = g.DpiX; } catch { }
            Factor = Math.Max(1f, dpi / 96f);
            try
            {
                var arg = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--echelle=", StringComparison.OrdinalIgnoreCase));
                if (arg != null && float.TryParse(arg.Substring(10).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f >= 1 && f <= 4)
                {
                    FontBoost = f / Factor;
                    Factor = f;
                }
            }
            catch { }
        }

        public static int Px(int n) => (int)Math.Round(n * Factor);
        public static float Px(float n) => n * Factor;
        public static Size Px(Size s) => new Size(Px(s.Width), Px(s.Height));
        public static Padding Px(Padding p) => new Padding(Px(p.Left), Px(p.Top), Px(p.Right), Px(p.Bottom));

        /// <summary>Taille de fenêtre agrandie, mais jamais plus grande que l'écran.</summary>
        public static Size Window(int width, int height)
        {
            var s = Px(new Size(width, height));
            try
            {
                var area = Screen.FromPoint(Cursor.Position).WorkingArea;
                return new Size(Math.Min(s.Width, area.Width), Math.Min(s.Height, area.Height));
            }
            catch { return s; }
        }

        /// <summary>Contrôle déjà mesuré à la bonne échelle : ne plus y toucher.</summary>
        public static void Skip(Control c) { if (!Done.TryGetValue(c, out _)) Done.Add(c, Mark); }

        /// <summary>Agrandit un contrôle une seule fois. Vrai s'il n'avait encore jamais été vu.</summary>
        public static bool Once(Control c)
        {
            if (Done.TryGetValue(c, out _)) return false;
            Done.Add(c, Mark);
            if (Factor > 1.001f && !(c is Form)) Apply(c);
            return true;
        }

        static void Apply(Control c)
        {
            c.Margin = Px(c.Margin);
            if (c is ISelfScaled) return;
            c.Padding = Px(c.Padding);
            if (c.MinimumSize != Size.Empty) c.MinimumSize = Px(c.MinimumSize);
            if (c.MaximumSize != Size.Empty) c.MaximumSize = Px(c.MaximumSize);
            if (c is DataGridView g)
            {
                g.ColumnHeadersHeight = Px(g.ColumnHeadersHeight);
                g.RowTemplate.Height = Px(g.RowTemplate.Height);
                foreach (DataGridViewRow r in g.Rows) r.Height = Px(r.Height);
                foreach (DataGridViewColumn col in g.Columns) Column(col);
                g.ColumnAdded += (s, e) => Column(e.Column);
                g.DefaultCellStyle.Padding = Px(g.DefaultCellStyle.Padding);
            }
            // Un texte sur une ligne garde la hauteur de sa police ; les autres grandissent dans les deux sens
            if (!c.AutoSize || c is TextBoxBase) c.Size = Px(c.Size);
        }

        static void Column(DataGridViewColumn col)
        {
            if (col.InheritedAutoSizeMode != DataGridViewAutoSizeColumnMode.Fill) col.Width = Px(col.Width);
        }
    }

    /// <summary>Molette : une liste déroulante fermée, un tableau ou un journal sans rien à faire défiler la rendent à la page.</summary>
    static class Wheel
    {
        public static void ToPage(Control from, MouseEventArgs e)
        {
            for (var p = from.Parent; p != null; p = p.Parent)
                if (p is ScrollPage page) { page.ScrollBy(-e.Delta); break; }
            if (e is HandledMouseEventArgs h) h.Handled = true;
        }
    }
}

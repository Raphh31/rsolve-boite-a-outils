using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Rsolve.UI
{
    /// <summary>Courbes en direct (les 2 dernières minutes par défaut), dessinées à la main pour rester légères.</summary>
    public class LiveChart : Control
    {
        class Series
        {
            public string Name;
            public Color Color;
            public readonly List<float?> Values = new List<float?>();
        }

        readonly List<Series> _series = new List<Series>();
        public int Capacity = 120;
        public string Unit = "";
        /// <summary>Si renseigné, l'échelle va de 0 à cette valeur (ex. 100 pour des pourcentages).</summary>
        public float? FixedMax;
        public string Title = "";

        public LiveChart()
        {
            Height = 190;
            // Prend toute la largeur dans les piles verticales
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;
            Margin = new Padding(0, 0, 0, 10);
        }

        public void AddSeries(string name, Color color) => _series.Add(new Series { Name = name, Color = color });

        public void Clear()
        {
            foreach (var s in _series) s.Values.Clear();
            Invalidate();
        }

        /// <summary>Ajoute un point à chaque courbe (dans l'ordre des séries).</summary>
        public void Push(params float?[] values)
        {
            for (int i = 0; i < _series.Count; i++)
            {
                var list = _series[i].Values;
                list.Add(i < values.Length ? values[i] : null);
                if (list.Count > Capacity) list.RemoveAt(0);
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Behind(this));
            var frame = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.Rounded(frame, Scaling.Px(9)))
            using (var b = new SolidBrush(BackColor))
            using (var p = new Pen(Theme.Line))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }

            // Titre et légende avec la valeur actuelle
            int x = Scaling.Px(12);
            TextRenderer.DrawText(g, Title, Theme.Bold, new Point(x, Scaling.Px(8)), Theme.Text);
            x += TextRenderer.MeasureText(Title, Theme.Bold).Width + Scaling.Px(14);
            foreach (var s in _series)
            {
                var last = s.Values.LastOrDefault(v => v.HasValue);
                var label = s.Name + " " + (last.HasValue ? last.Value.ToString("0", CultureInfo.InvariantCulture) + " " + Unit : "–");
                using (var b = new SolidBrush(s.Color)) g.FillEllipse(b, x, Scaling.Px(13), Scaling.Px(8), Scaling.Px(8));
                TextRenderer.DrawText(g, label, Theme.Small, new Point(x + Scaling.Px(11), Scaling.Px(9)), Theme.Muted);
                x += TextRenderer.MeasureText(label, Theme.Small).Width + Scaling.Px(22);
            }

            var plot = new Rectangle(Scaling.Px(40), Scaling.Px(34), Width - Scaling.Px(54), Height - Scaling.Px(46));
            if (plot.Width < 20 || plot.Height < 20) return;

            float max = FixedMax ?? 0;
            if (!FixedMax.HasValue)
            {
                foreach (var s in _series)
                    foreach (var v in s.Values)
                        if (v.HasValue && v.Value > max) max = v.Value;
                max = max > 0 ? NiceMax(max * 1.1f) : 0;
            }
            bool empty = !_series.Any(s => s.Values.Any(v => v.HasValue));
            if (max <= 0) max = 100;

            using (var grid = new Pen(Theme.Mix(Theme.Surface, Theme.Line, 0.7)))
            {
                for (int i = 0; i <= 4; i++)
                {
                    int y = plot.Bottom - plot.Height * i / 4;
                    g.DrawLine(grid, plot.Left, y, plot.Right, y);
                    var t = (max * i / 4).ToString("0", CultureInfo.InvariantCulture);
                    TextRenderer.DrawText(g, t, Theme.Small, new Rectangle(0, y - Scaling.Px(8), plot.Left - Scaling.Px(6), Scaling.Px(16)), Theme.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                }
            }

            foreach (var s in _series)
            {
                var pts = new List<PointF>();
                int n = s.Values.Count;
                for (int i = 0; i < n; i++)
                {
                    var v = s.Values[i];
                    if (!v.HasValue) { Draw(g, s.Color, pts); pts.Clear(); continue; }
                    float px = plot.Right - (n - 1 - i) * (float)plot.Width / (Capacity - 1);
                    float py = plot.Bottom - Math.Min(1f, Math.Max(0f, v.Value / max)) * plot.Height;
                    pts.Add(new PointF(px, py));
                }
                Draw(g, s.Color, pts);
            }
            if (empty) TextRenderer.DrawText(g, "Pas de mesure", Theme.Small, plot, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        static void Draw(Graphics g, Color c, List<PointF> pts)
        {
            if (pts.Count < 2) return;
            using (var p = new Pen(c, 2f) { LineJoin = LineJoin.Round })
                g.DrawLines(p, pts.ToArray());
        }

        static float NiceMax(float v)
        {
            if (v <= 0) return 1;
            var e = (float)Math.Pow(10, Math.Floor(Math.Log10(v)));
            foreach (var m in new[] { 1f, 2f, 2.5f, 5f, 10f })
                if (m * e >= v) return m * e;
            return 10 * e;
        }
    }
}

namespace Rsolve.UI
{
    /// <summary>Petite tuile « valeur + libellé » qui se met à jour sans clignoter.</summary>
    public class MetricTile : Control
    {
        string _value = "–";
        string _caption;
        System.Drawing.Color _color = Theme.Text;

        public MetricTile(string caption, int width = 132)
        {
            _caption = caption;
            Size = new System.Drawing.Size(width, 58);
            Margin = new System.Windows.Forms.Padding(0, 4, 10, 4);
            SetStyle(System.Windows.Forms.ControlStyles.AllPaintingInWmPaint | System.Windows.Forms.ControlStyles.OptimizedDoubleBuffer
                     | System.Windows.Forms.ControlStyles.UserPaint | System.Windows.Forms.ControlStyles.ResizeRedraw, true);
        }

        public void Set(string value, System.Drawing.Color? color = null)
        {
            var c = color ?? Theme.Text;
            if (value == _value && c == _color) return;
            _value = value;
            _color = c;
            Invalidate();
        }

        public string Caption { get => _caption; set { _caption = value; Invalidate(); } }

        protected override void OnPaint(System.Windows.Forms.PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Theme.Behind(this));
            using (var path = Theme.Rounded(new System.Drawing.Rectangle(0, 0, Width - 1, Height - 1), 7))
            using (var b = new System.Drawing.SolidBrush(Theme.Surface2))
                g.FillPath(b, path);
            System.Windows.Forms.TextRenderer.DrawText(g, _caption, Theme.Small, new System.Drawing.Point(Scaling.Px(10), Scaling.Px(6)), Theme.Muted);
            System.Windows.Forms.TextRenderer.DrawText(g, _value, Theme.H1, new System.Drawing.Point(Scaling.Px(8), Scaling.Px(24)), _color);
        }
    }
}

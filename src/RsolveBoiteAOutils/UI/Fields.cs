using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Rsolve.Core;

namespace Rsolve.UI
{
    /// <summary>Champ de saisie aux couleurs du thème : cadre discret, turquoise quand on écrit dedans.</summary>
    public class DarkTextBox : TextBox
    {
        [DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        const int WM_PAINT = 0x000F, WM_NCPAINT = 0x0085, WM_PRINTCLIENT = 0x0318;

        /// <summary>Texte gris affiché quand le champ est vide.</summary>
        public string Placeholder = "";

        public DarkTextBox()
        {
            BackColor = Theme.Surface2;
            ForeColor = Theme.Text;
            BorderStyle = BorderStyle.FixedSingle;
            Font = Theme.Body;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Border(); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Border(); Invalidate(); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); if (Placeholder.Length > 0 && TextLength <= 1) Invalidate(); }

        /// <summary>L'aide grise de Windows est presque invisible sur fond sombre : on la dessine dans la couleur du thème.</summary>
        void DrawPlaceholder(Graphics target = null)
        {
            if (TextLength > 0 || string.IsNullOrEmpty(Placeholder) || Multiline) return;
            using (var g = target ?? CreateGraphics())
                TextRenderer.DrawText(g, Placeholder, Font, new Rectangle(Scaling.Px(1), 0, ClientSize.Width - 2, ClientSize.Height), Theme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            // Windows ne gère pas Ctrl+A dans une zone de plusieurs lignes
            if (e.Control && e.KeyCode == Keys.A) { SelectAll(); e.Handled = e.SuppressKeyPress = true; }
            base.OnKeyDown(e);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == WM_PAINT) DrawPlaceholder();
            if (m.Msg == WM_PRINTCLIENT && m.WParam != IntPtr.Zero) DrawPlaceholder(Graphics.FromHdc(m.WParam));   // captures d'écran
            if (m.Msg == WM_NCPAINT || m.Msg == WM_PAINT) Border();
        }

        void Border()
        {
            if (!IsHandleCreated || BorderStyle != BorderStyle.FixedSingle) return;
            var dc = GetWindowDC(Handle);
            if (dc == IntPtr.Zero) return;
            try
            {
                using (var g = Graphics.FromHdc(dc))
                using (var p = new Pen(Focused && !ReadOnly ? Theme.Accent : Theme.Line))
                    g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            }
            catch { }
            finally { ReleaseDC(Handle, dc); }
        }
    }

    /// <summary>
    /// Journal d'une opération. Caché tant qu'il est vide. Les lignes d'avancement (« 12 % », « 13 % »… de SFC, DISM
    /// ou robocopy) se remplacent au lieu de s'empiler. Line() peut être appelée depuis n'importe quel fil.
    /// </summary>
    public class LogBox : DarkTextBox
    {
        const int MaxChars = 400000;
        readonly SynchronizationContext _ui;
        readonly List<string> _queue = new List<string>();
        bool _posted, _started;
        string _lastKey;

        public LogBox()
        {
            _ui = SynchronizationContext.Current;
            Multiline = true;
            ReadOnly = true;
            WordWrap = true;
            ScrollBars = ScrollBars.Vertical;
            BackColor = Theme.Bg;
            ForeColor = Theme.Muted;
            Font = Theme.Mono;
            Height = 220;
            MaxLength = 0;
            Visible = false;
            Margin = new Padding(0, 6, 0, 4);
            var menu = Ui.Menu();
            menu.Items.Add("Tout copier", null, (s, e) => { try { if (TextLength > 0) Clipboard.SetText(Text); } catch { } });
            menu.Items.Add("Enregistrer dans un fichier", null, (s, e) => Save());
            menu.Items.Add("Effacer", null, (s, e) => { Clear(); _lastKey = null; });
            ContextMenuStrip = menu;
        }

        /// <summary>Une carte qui ne contient que ce journal reste cachée avec lui.</summary>
        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            if (!_started && Parent is Card c && c.Title == "Journal") c.Visible = false;
        }

        public void Line(string text)
        {
            lock (_queue)
            {
                _queue.Add(text ?? "");
                if (_posted) return;
                _posted = true;
            }
            if (_ui != null) _ui.Post(_ => Flush(), null); else Flush();
        }

        void Flush()
        {
            string[] lines;
            lock (_queue) { lines = _queue.ToArray(); _queue.Clear(); _posted = false; }
            if (IsDisposed || lines.Length == 0) return;
            var first = !_started;
            if (first)
            {
                _started = true;
                Visible = true;
                if (Parent is Card c && !c.Visible) c.Visible = true;
            }
            var add = new StringBuilder();
            foreach (var l in lines)
            {
                var key = LogRules.ProgressKey(l);
                if (key != null && key == _lastKey)
                {
                    // Même barre d'avancement : on remplace la dernière ligne
                    if (add.Length > 0) RemoveLastLine(add); else RemoveLastLine();
                }
                _lastKey = key;
                add.Append(l).Append(Environment.NewLine);
            }
            if (TextLength > MaxChars) Text = "[…]" + Environment.NewLine + Text.Substring(TextLength - MaxChars / 2);
            AppendText(add.ToString());
            if (first) BeginInvoke((Action)Reveal);
        }

        /// <summary>À la première ligne : la page descend juste assez pour montrer le journal.</summary>
        void Reveal()
        {
            for (var p = Parent; p != null; p = p.Parent)
                if (p is ScrollPage page) { page.ScrollControlIntoView(this); return; }
        }

        static void RemoveLastLine(StringBuilder b)
        {
            var s = b.ToString().TrimEnd('\r', '\n');
            var i = s.LastIndexOf('\n');
            b.Length = i + 1;
        }

        void RemoveLastLine()
        {
            var t = Text;
            var end = t.TrimEnd('\r', '\n').Length;
            var i = end == 0 ? 0 : t.LastIndexOf('\n', end - 1) + 1;
            Select(i, t.Length - i);
            SelectedText = "";
        }

        void Save()
        {
            try
            {
                var file = Path.Combine(Env.DataDir("Rapports"), "Journal_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".txt");
                File.WriteAllText(file, Text, new UTF8Encoding(true));
                DarkMessageBox.Show(FindForm(), "Journal enregistré :\n" + file, "Rsolve");
            }
            catch (Exception ex) { DarkMessageBox.Show(FindForm(), "Enregistrement impossible : " + ex.Message, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            // Rien à faire défiler dans le journal : la molette fait défiler la page
            var lineCount = GetLineFromCharIndex(TextLength) + 1;
            if (lineCount * Font.Height < ClientSize.Height) { Wheel.ToPage(this, e); return; }
            base.OnMouseWheel(e);
        }
    }

    /// <summary>
    /// Tableau : tri selon la vraie valeur (Tag d'une cellule : taille, date…) au lieu de l'ordre alphabétique,
    /// molette rendue à la page quand tout est déjà visible, message quand il est vide.
    /// </summary>
    public class DarkGrid : DataGridView
    {
        public string EmptyText = "";

        public DarkGrid()
        {
            DoubleBuffered = true;
            SortCompare += (s, e) =>
            {
                var a = Rows[e.RowIndex1].Cells[e.Column.Index].Tag as IComparable;
                var b = Rows[e.RowIndex2].Cells[e.Column.Index].Tag as IComparable;
                if (a == null || b == null || a.GetType() != b.GetType()) return;
                e.SortResult = a.CompareTo(b);
                e.Handled = true;
            };
        }

        /// <summary>
        /// Vrai si les colonnes respectent les largeurs demandées (FillWeight). Un tableau passé par une largeur minuscule
        /// (page pas encore affichée) les met toutes à égalité, et Windows Forms ne revient pas en arrière tout seul.
        /// </summary>
        public bool WeightsRespected
        {
            get
            {
                var cols = Columns.Cast<DataGridViewColumn>().Where(c => c.Visible && c.InheritedAutoSizeMode == DataGridViewAutoSizeColumnMode.Fill).ToList();
                if (cols.Count < 2) return true;
                double weights = cols.Sum(c => c.FillWeight), width = cols.Sum(c => c.Width);
                return cols.All(c => c.Width <= c.MinimumWidth || Math.Abs(c.Width - width * c.FillWeight / weights) <= Math.Max(12, width * 0.03));
            }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (Width < 200 || WeightsRespected) return;
            foreach (var c in Columns.Cast<DataGridViewColumn>().ToList())
            {
                var w = c.FillWeight;
                c.FillWeight = w + 1;
                c.FillWeight = w;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (RowCount == 0 || DisplayedRowCount(false) >= RowCount) { Wheel.ToPage(this, e); return; }
            base.OnMouseWheel(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (RowCount > 0 || string.IsNullOrEmpty(EmptyText)) return;
            var r = new Rectangle(Scaling.Px(8), ColumnHeadersHeight, Width - Scaling.Px(16), Math.Min(Height - ColumnHeadersHeight, Scaling.Px(28)));
            TextRenderer.DrawText(e.Graphics, EmptyText, Theme.Small, r, Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }
    }
}

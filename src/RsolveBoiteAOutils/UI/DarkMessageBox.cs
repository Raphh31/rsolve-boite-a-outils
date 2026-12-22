using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Media;
using System.Windows.Forms;

namespace Rsolve.UI
{
    /// <summary>
    /// Remplace MessageBox (blanc, aux couleurs de Windows) par une fenêtre aux couleurs Rsolve.
    /// Mêmes paramètres et même résultat que MessageBox.Show : il suffit de changer le nom de la classe.
    /// Si on est appelé depuis un autre fil que celui de l'interface, on repasse par la vraie MessageBox
    /// (une fenêtre WinForms ne doit être créée que sur le fil de l'interface).
    /// </summary>
    public static class DarkMessageBox
    {
        public static DialogResult Show(string text) => Show(null, text, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.None, MessageBoxDefaultButton.Button1);
        public static DialogResult Show(string text, string caption) => Show(null, text, caption, MessageBoxButtons.OK, MessageBoxIcon.None, MessageBoxDefaultButton.Button1);
        public static DialogResult Show(string text, string caption, MessageBoxButtons buttons) => Show(null, text, caption, buttons, MessageBoxIcon.None, MessageBoxDefaultButton.Button1);
        public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon) => Show(null, text, caption, buttons, icon, MessageBoxDefaultButton.Button1);
        public static DialogResult Show(IWin32Window owner, string text) => Show(owner, text, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.None, MessageBoxDefaultButton.Button1);
        public static DialogResult Show(IWin32Window owner, string text, string caption) => Show(owner, text, caption, MessageBoxButtons.OK, MessageBoxIcon.None, MessageBoxDefaultButton.Button1);
        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons) => Show(owner, text, caption, buttons, MessageBoxIcon.None, MessageBoxDefaultButton.Button1);
        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon) => Show(owner, text, caption, buttons, icon, MessageBoxDefaultButton.Button1);

        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton defaultButton)
        {
            var ownerControl = owner as Control ?? Form.ActiveForm;
            var uiProbe = ownerControl ?? (Application.OpenForms.Count > 0 ? Application.OpenForms[0] : null);
            if (uiProbe != null && uiProbe.InvokeRequired)
                return MessageBox.Show(text, caption, buttons, icon, defaultButton);
            try
            {
                using (var f = new MessageForm(text ?? "", string.IsNullOrEmpty(caption) ? "Rsolve" : caption, buttons, icon, defaultButton))
                {
                    Sound(icon);
                    return ownerControl != null && !ownerControl.IsDisposed ? f.ShowDialog(ownerControl) : f.ShowDialog();
                }
            }
            catch (InvalidOperationException)
            {
                // Pas de boucle de messages (tout au début du lancement) : la MessageBox de Windows marche toujours
                return MessageBox.Show(text, caption, buttons, icon, defaultButton);
            }
        }

        static void Sound(MessageBoxIcon icon)
        {
            try
            {
                switch (icon)
                {
                    case MessageBoxIcon.Error: SystemSounds.Hand.Play(); break;
                    case MessageBoxIcon.Warning: SystemSounds.Exclamation.Play(); break;
                    case MessageBoxIcon.Question: SystemSounds.Question.Play(); break;
                    case MessageBoxIcon.Information: SystemSounds.Asterisk.Play(); break;
                }
            }
            catch { }
        }

        sealed class MessageForm : Form
        {
            public MessageForm(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton defaultButton)
            {
                Text = caption;
                BackColor = Theme.Surface;
                ForeColor = Theme.Text;
                Font = Theme.Body;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = false;
                MinimizeBox = false;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.CenterParent;
                AutoScaleMode = AutoScaleMode.None;
                KeyPreview = true;
                try { Icon = Form.ActiveForm?.Icon; } catch { }
                if (Icon == null) ShowIcon = false;

                // Texte : largeur adaptée, retour à la ligne au-delà de 520 pixels
                var label = new Label
                {
                    Text = text,
                    AutoSize = true,
                    MaximumSize = new Size(Scaling.Px(520), 0),
                    ForeColor = Theme.Text,
                    BackColor = Color.Transparent,
                    Font = Theme.Body,
                    UseMnemonic = false,
                };
                var glyph = new IconGlyph(icon) { Size = new Size(36, 36), Visible = icon != MessageBoxIcon.None };
                Scaling.Skip(label);
                var textSize = label.GetPreferredSize(new Size(Scaling.Px(520), 0));
                int left = Scaling.Px(icon != MessageBoxIcon.None ? 72 : 24);
                glyph.Location = new Point(Scaling.Px(22), Scaling.Px(20));
                label.Location = new Point(left, Scaling.Px(22) + Math.Max(0, (Scaling.Px(36) - textSize.Height) / 2));

                var bar = new FlowLayoutPanel
                {
                    Dock = DockStyle.Bottom,
                    Height = 54,
                    FlowDirection = FlowDirection.RightToLeft,
                    BackColor = Theme.Bg,
                    Padding = new Padding(12, 10, 12, 10),
                };

                var list = Buttons(buttons);
                RButton accept = null, cancel = null;
                int defaultIndex = defaultButton == MessageBoxDefaultButton.Button2 ? 1 : defaultButton == MessageBoxDefaultButton.Button3 ? 2 : 0;
                defaultIndex = Math.Min(defaultIndex, list.Count - 1);
                // Ordre de lecture gauche → droite comme Windows ; le panneau est rempli de droite à gauche
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var (caption2, result) = list[i];
                    var b = new RButton(caption2, i == defaultIndex) { DialogResult = result, MinimumSize = new Size(96, 0), Margin = new Padding(6, 0, 0, 0) };
                    bar.Controls.Add(b);
                    if (i == defaultIndex) accept = b;
                    if (result == DialogResult.Cancel || (cancel == null && result == DialogResult.No)) cancel = b;
                    if (list.Count == 1) cancel = b;
                }
                AcceptButton = accept;
                CancelButton = cancel;
                // Sans bouton Annuler / Non, la croix et Échap ne doivent rien choisir à la place de l'utilisateur
                if (cancel == null) ControlBox = false;

                Controls.Add(glyph);
                Controls.Add(label);
                Controls.Add(bar);
                ClientSize = new Size(Math.Max(Scaling.Px(340), left + textSize.Width + Scaling.Px(30)), Math.Max(Scaling.Px(36), textSize.Height) + Scaling.Px(46 + 54));
                Shown += (s, e) => accept?.Focus();
                DarkWindows.Apply(this);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                // Ctrl+C : copie le message (pratique pour le noter dans une fiche ou le chercher sur internet)
                if (e.Control && e.KeyCode == Keys.C)
                {
                    try { Clipboard.SetText(Text + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, MessageText())); } catch { }
                    e.Handled = true;
                }
                base.OnKeyDown(e);
            }

            IEnumerable<string> MessageText()
            {
                foreach (Control c in Controls) if (c is Label l) yield return l.Text;
            }

            static List<(string, DialogResult)> Buttons(MessageBoxButtons b)
            {
                switch (b)
                {
                    case MessageBoxButtons.OKCancel: return new List<(string, DialogResult)> { ("OK", DialogResult.OK), ("Annuler", DialogResult.Cancel) };
                    case MessageBoxButtons.YesNo: return new List<(string, DialogResult)> { ("Oui", DialogResult.Yes), ("Non", DialogResult.No) };
                    case MessageBoxButtons.YesNoCancel: return new List<(string, DialogResult)> { ("Oui", DialogResult.Yes), ("Non", DialogResult.No), ("Annuler", DialogResult.Cancel) };
                    case MessageBoxButtons.RetryCancel: return new List<(string, DialogResult)> { ("Réessayer", DialogResult.Retry), ("Annuler", DialogResult.Cancel) };
                    case MessageBoxButtons.AbortRetryIgnore: return new List<(string, DialogResult)> { ("Abandonner", DialogResult.Abort), ("Réessayer", DialogResult.Retry), ("Ignorer", DialogResult.Ignore) };
                    default: return new List<(string, DialogResult)> { ("OK", DialogResult.OK) };
                }
            }
        }

        /// <summary>Pastille ronde avec ! ? i ou × dans la couleur du thème.</summary>
        sealed class IconGlyph : Control
        {
            readonly Color _color;
            readonly string _mark;

            public IconGlyph(MessageBoxIcon icon)
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
                switch (icon)
                {
                    case MessageBoxIcon.Error: _color = Theme.Danger; _mark = "×"; break;
                    case MessageBoxIcon.Warning: _color = Theme.Warning; _mark = "!"; break;
                    case MessageBoxIcon.Question: _color = Theme.Accent; _mark = "?"; break;
                    default: _color = Theme.Accent; _mark = "i"; break;
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var r = new Rectangle(1, 1, Width - 3, Height - 3);
                using (var b = new SolidBrush(Theme.Mix(Theme.Surface, _color, 0.22))) g.FillEllipse(b, r);
                using (var p = new Pen(_color, 2)) g.DrawEllipse(p, r);
                using (var f = Theme.F("Segoe UI Semibold", 14f))
                    TextRenderer.DrawText(g, _mark, f, r, _color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }
    }
}

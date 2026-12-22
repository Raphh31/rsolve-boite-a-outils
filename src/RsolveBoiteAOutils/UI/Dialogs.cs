using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Rsolve.UI
{
    /// <summary>Petites fenêtres de saisie et de confirmation aux couleurs Rsolve.</summary>
    public static class Dialogs
    {
        static Form Base(string title, out VStack body, out RButton ok, out RButton cancel, int width = 460)
        {
            var f = new Form
            {
                Text = title,
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                Font = Theme.Body,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent,
                ShowInTaskbar = false,
                AutoScaleMode = AutoScaleMode.None,
                Width = Scaling.Px(width),
            };
            body = new VStack { Dock = DockStyle.Top, BackColor = Theme.Surface, Padding = new Padding(18, 14, 18, 6) };
            ok = new RButton("Valider", true);
            cancel = new RButton("Annuler");
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.Surface, Padding = new Padding(12, 8, 12, 8) };
            buttons.Controls.Add(ok);
            buttons.Controls.Add(cancel);
            f.Controls.Add(body);
            f.Controls.Add(buttons);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
            ok.DialogResult = DialogResult.OK;
            cancel.DialogResult = DialogResult.Cancel;
            var b = body;
            f.Load += (s, e) => { b.PerformLayout(); f.ClientSize = new Size(f.ClientSize.Width, b.Height + buttons.Height); };
            DarkWindows.Apply(f);
            return f;
        }

        public static string Text(IWin32Window owner, string title, string message, string value = "")
        {
            using (var f = Base(title, out var body, out _, out _))
            {
                body.Controls.Add(Ui.Label(message, Theme.Body, Theme.Text, true));
                var box = Ui.Input();
                box.Text = value;
                box.Width = 400;
                box.Margin = new Padding(0, 6, 0, 6);
                body.Controls.Add(box);
                return f.ShowDialog(owner) == DialogResult.OK ? box.Text.Trim() : null;
            }
        }

        /// <summary>Plusieurs champs dans la même fenêtre. Retourne les valeurs, ou null si annulé.</summary>
        public static string[] Fields(IWin32Window owner, string title, string message, params (string label, string value)[] fields)
        {
            using (var f = Base(title, out var body, out _, out _))
            {
                body.Controls.Add(Ui.Label(message, Theme.Body, Theme.Text, true));
                var boxes = fields.Select(x =>
                {
                    var l = Ui.Label(x.label, Theme.Small, Theme.Muted);
                    l.Margin = new Padding(0, 6, 0, 2);
                    var b = Ui.Input();
                    b.Text = x.value;
                    b.Width = 400;
                    b.Margin = new Padding(0, 0, 0, 2);
                    body.Controls.Add(l);
                    body.Controls.Add(b);
                    return b;
                }).ToArray();
                return f.ShowDialog(owner) == DialogResult.OK ? boxes.Select(b => b.Text.Trim()).ToArray() : null;
            }
        }

        public static string Choice(IWin32Window owner, string title, string message, string[] options, int selected = 0)
        {
            using (var f = Base(title, out var body, out _, out _))
            {
                body.Controls.Add(Ui.Label(message, Theme.Body, Theme.Text, true));
                var combo = new DarkCombo
                {
                    DropDownStyle = ComboBoxStyle.DropDownList,
                    BackColor = Theme.Surface2,
                    ForeColor = Theme.Text,
                    FlatStyle = FlatStyle.Flat,
                    Width = 400,
                    Margin = new Padding(0, 6, 0, 6),
                };
                combo.Items.AddRange(options.Cast<object>().ToArray());
                if (options.Length > 0) combo.SelectedIndex = Math.Min(selected, options.Length - 1);
                body.Controls.Add(combo);
                return f.ShowDialog(owner) == DialogResult.OK ? combo.SelectedItem as string : null;
            }
        }

        public static long? Number(IWin32Window owner, string title, string message, long min, long max, long value)
        {
            var s = Text(owner, title, message + "\n(entre " + min + " et " + max + ")", value.ToString());
            if (s == null) return null;
            if (long.TryParse(s.Replace(" ", ""), out var v) && v >= min && v <= max) return v;
            DarkMessageBox.Show(owner, "Valeur invalide.", title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }

        /// <summary>Liste de cases à cocher. Retourne l'état des cases, ou null si annulé.</summary>
        public static bool[] Checklist(IWin32Window owner, string title, string message, (string label, bool on)[] items)
        {
            using (var f = Base(title, out var body, out _, out _, 520))
            {
                body.Controls.Add(Ui.Label(message, Theme.Body, Theme.Text, true));
                var flow = new FlowLayoutPanel { AutoSize = true, BackColor = Color.Transparent, WrapContents = true, MaximumSize = new Size(470, 0), Margin = new Padding(0, 6, 0, 6) };
                var boxes = items.Select(i => Ui.Check(i.label, i.on)).ToArray();
                foreach (var b in boxes) { b.AutoSize = false; b.Size = new Size(items.Any(i => i.label.Length > 26) ? 460 : 225, 26); flow.Controls.Add(b); }
                body.Controls.Add(flow);
                return f.ShowDialog(owner) == DialogResult.OK ? boxes.Select(b => b.Checked).ToArray() : null;
            }
        }

        public static bool Confirm(IWin32Window owner, string message, bool danger = false)
            // Quand il y a un risque, « Non » est le bouton par défaut : appuyer sur Entrée sans lire ne casse rien
            => DarkMessageBox.Show(owner, message, "Rsolve", MessageBoxButtons.YesNo, danger ? MessageBoxIcon.Warning : MessageBoxIcon.Question,
                danger ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1) == DialogResult.Yes;

        /// <summary>Confirmation forte : il faut retaper un mot exact (ex. le numéro du disque).</summary>
        public static bool ConfirmTyped(IWin32Window owner, string message, string expected)
        {
            var s = Text(owner, "Confirmation", message + "\n\nPour confirmer, tape : " + expected);
            return s != null && string.Equals(s, expected, StringComparison.OrdinalIgnoreCase);
        }
    }
}

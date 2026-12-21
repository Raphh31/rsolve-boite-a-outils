using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Rsolve.Core;

namespace Rsolve.UI
{
    /// <summary>
    /// Choix d'un dossier ou d'un fichier. Sous Windows, la fenêtre habituelle ; dans WinPE, où il n'y a pas d'Explorateur,
    /// une petite fenêtre maison (disques, dossiers, fichiers). Un seul endroit pour toute l'appli.
    /// </summary>
    public static class PathPicker
    {
        public static string Folder(IWin32Window owner, string title, string start = null)
        {
            if (!Env.IsWinPE)
                try
                {
                    using (var dlg = new FolderBrowserDialog { Description = title, ShowNewFolderButton = true })
                    {
                        if (!string.IsNullOrEmpty(start) && Directory.Exists(start)) dlg.SelectedPath = start;
                        return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.SelectedPath : null;
                    }
                }
                catch { }
            return Own(owner, title, null, start);
        }

        /// <summary>extensions : « .wim », « .inf »…</summary>
        public static string File(IWin32Window owner, string title, params string[] extensions)
        {
            if (!Env.IsWinPE)
                try
                {
                    var pattern = string.Join(";", extensions.Select(x => "*" + x));
                    using (var dlg = new OpenFileDialog { Filter = title + " (" + pattern + ")|" + pattern, Title = title })
                        return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.FileName : null;
                }
                catch { }
            return Own(owner, title, extensions, null);
        }

        static string Own(IWin32Window owner, string title, string[] extensions, string start)
        {
            using (var f = new PickerForm(title, extensions, start))
                return f.ShowDialog(owner) == DialogResult.OK ? f.Picked : null;
        }

        sealed class PickerForm : Form
        {
            readonly DarkGrid _list = (DarkGrid)Ui.Grid();
            readonly DarkTextBox _path = new DarkTextBox { ReadOnly = true, Dock = DockStyle.Fill };
            readonly string[] _extensions;
            string _dir;   // null : liste des disques
            public string Picked;

            public PickerForm(string title, string[] extensions, string start)
            {
                _extensions = extensions;
                Text = title;
                BackColor = Theme.Surface;
                ForeColor = Theme.Text;
                Font = Theme.Body;
                AutoScaleMode = AutoScaleMode.None;
                StartPosition = FormStartPosition.CenterParent;
                Size = Scaling.Window(640, 520);
                MinimizeBox = MaximizeBox = false;
                ShowInTaskbar = false;

                var head = new Panel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(12, 10, 12, 6), BackColor = Theme.Surface };
                head.Controls.Add(_path);
                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.Surface, Padding = new Padding(12, 8, 12, 8) };
                var ok = new RButton(extensions == null ? "Choisir ce dossier" : "Ouvrir", true);
                var cancel = new RButton("Annuler") { DialogResult = DialogResult.Cancel };
                bar.Controls.Add(ok);
                bar.Controls.Add(cancel);
                if (extensions == null)
                {
                    var create = new RButton("Nouveau dossier");
                    create.Click += (s, e) => NewFolder();
                    bar.Controls.Add(create);
                }
                _list.Dock = DockStyle.Fill;
                _list.ColumnHeadersVisible = false;
                _list.Columns.Add("name", "Nom");
                _list.Columns.Add("info", "Taille");
                _list.Columns[0].FillWeight = 300;
                _list.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) Open(_list.Rows[e.RowIndex].Tag as string); };
                _list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.Handled = true; Open(_list.CurrentRow?.Tag as string); } };
                Controls.Add(_list);
                Controls.Add(head);
                Controls.Add(bar);
                CancelButton = cancel;
                ok.Click += (s, e) => Accept();
                DarkWindows.Apply(this);
                Show(!string.IsNullOrEmpty(start) && Directory.Exists(start) ? start : null);
            }

            void Show(string dir)
            {
                var rows = new List<(string text, string info, string path)>();
                try
                {
                    if (dir == null)
                        foreach (var d in DriveInfo.GetDrives().Where(x => { try { return x.IsReady; } catch { return false; } }))
                            rows.Add((d.Name + "  " + d.VolumeLabel, Fmt.Size(d.AvailableFreeSpace) + " libres", d.Name));
                    else
                    {
                        rows.Add(("↑  Dossier du dessus", "", Path.GetDirectoryName(dir.TrimEnd('\\')) ?? ""));
                        foreach (var d in new DirectoryInfo(dir).GetDirectories().Where(x => (x.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0).OrderBy(x => x.Name))
                            rows.Add(("📁  " + d.Name, "", d.FullName));
                        if (_extensions != null)
                            foreach (var f in new DirectoryInfo(dir).GetFiles().Where(x => _extensions.Contains(x.Extension.ToLowerInvariant())).OrderBy(x => x.Name))
                                rows.Add((f.Name, Fmt.Size(f.Length, false), f.FullName));
                    }
                }
                catch (Exception ex) { DarkMessageBox.Show(this, "Dossier illisible : " + ex.Message, "Rsolve"); return; }
                _dir = dir;
                _path.Text = dir ?? "Choisis un disque";
                _list.Rows.Clear();
                foreach (var r in rows) { var i = _list.Rows.Add(r.text, r.info); _list.Rows[i].Tag = r.path; }
            }

            void Open(string path)
            {
                if (path == null) return;
                if (path.Length == 0) { Show(null); return; }
                if (Directory.Exists(path)) { Show(path); return; }
                if (System.IO.File.Exists(path)) { Picked = path; DialogResult = DialogResult.OK; }
            }

            void Accept()
            {
                var sel = _list.CurrentRow?.Tag as string;
                if (_extensions != null) { Open(sel); return; }
                Picked = _dir ?? (string.IsNullOrEmpty(sel) ? null : sel);
                if (Picked != null) DialogResult = DialogResult.OK;
            }

            void NewFolder()
            {
                if (_dir == null) return;
                var n = Dialogs.Text(this, "Nouveau dossier", "Nom du dossier :");
                if (string.IsNullOrWhiteSpace(n)) return;
                try { var p = Path.Combine(_dir, string.Concat(n.Split(Path.GetInvalidFileNameChars()))); Directory.CreateDirectory(p); Show(p); }
                catch (Exception ex) { DarkMessageBox.Show(this, "Création impossible : " + ex.Message, "Rsolve"); }
            }
        }
    }
}

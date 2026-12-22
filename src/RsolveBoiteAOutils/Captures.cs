using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.UI;

namespace Rsolve
{
    /// <summary>
    /// « RsolveBoiteAOutils.exe --captures dossier [--echelle=1.5] » : ouvre chaque écran et l'enregistre en image.
    /// Sert à relire l'interface sans PC sous la main (GitHub) et à illustrer le README. Lectures seulement.
    /// L'échelle imite un écran réglé à 125 ou 150 % dans Windows.
    /// </summary>
    static class Captures
    {
        public static int Run(string dir)
        {
            Directory.CreateDirectory(dir);
            Watch(Path.Combine(dir, "fige.txt"));
            int n = 0;
            using (var f = new MainForm())
            {
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(0, 0);
                f.FreeSize = new Size(5000, 5000);
                f.Size = Scaling.Px(new Size(1240, 840));
                f.Show();
                Pump(1500);
                foreach (var title in f.Titles.ToList())
                {
                    try
                    {
                        f.Open(title);
                        Pump(title == "Bilan" ? 12000 : 3000);
                        foreach (var g in Grids(f.ActiveView).Where(g => g.Width > 0 && !g.WeightsRespected))
                            File.AppendAllText(Path.Combine(dir, "erreurs.txt"), title + " : largeurs de colonnes ignorées (" + string.Join(", ", g.Columns.Cast<DataGridViewColumn>().Select(c => c.HeaderText + " " + c.Width + "/" + c.FillWeight)) + ")" + Environment.NewLine);
                        n++;
                        var name = n.ToString("00") + "_" + Env.SafeFileName(title);
                        Save(f, Path.Combine(dir, name + ".png"));
                        // Page entière (ce qu'on voit en faisant défiler), si elle dépasse la fenêtre
                        var body = Find(f.ActiveView);
                        if (body != null && body.Height > f.ClientSize.Height + 40)
                            Save(body, Path.Combine(dir, name + "_page.png"), 3200);
                    }
                    catch (Exception ex) { File.AppendAllText(Path.Combine(dir, "erreurs.txt"), title + " : " + ex + Environment.NewLine); }
                }
            }
            return 0;
        }

        static System.Collections.Generic.IEnumerable<DarkGrid> Grids(Control c)
            => c == null ? new DarkGrid[0] : c.Controls.Cast<Control>().SelectMany(x => x is DarkGrid g ? new[] { g } : Grids(x));

        static VStack Find(Control c)
        {
            if (c == null) return null;
            if (c is ScrollPage p) return p.Body;
            return c.Controls.Cast<Control>().Select(Find).FirstOrDefault(x => x != null);
        }

        static void Pump(int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { _beat = Environment.TickCount; Application.DoEvents(); Thread.Sleep(15); }
        }

        static volatile int _beat;

        /// <summary>L'interface ne répond plus depuis 40 s : écrit où elle est bloquée, puis arrête (sinon l'essai attendrait pour rien).</summary>
        static void Watch(string file)
        {
            var ui = Thread.CurrentThread;
            _beat = Environment.TickCount;
            new Thread(() =>
            {
                while (unchecked(Environment.TickCount - _beat) < 40000) Thread.Sleep(1000);
                var where = "";
#pragma warning disable CS0618   // figer le fil le temps de lire sa pile : seul moyen de savoir où il est bloqué
                try { ui.Suspend(); try { where = new StackTrace(ui, false).ToString(); } finally { ui.Resume(); } } catch (Exception ex) { where = ex.Message; }
#pragma warning restore CS0618
                File.WriteAllText(file, "Interface figée." + Environment.NewLine + where);
                Environment.Exit(3);
            }) { IsBackground = true }.Start();
        }

        static void Save(Control c, string file, int maxHeight = 10000)
        {
            int w = Math.Max(1, c.Width), h = Math.Max(1, c.Height);
            using (var bmp = new Bitmap(w, h))
            {
                c.DrawToBitmap(bmp, new Rectangle(0, 0, w, h));
                if (h > maxHeight)
                    using (var cut = bmp.Clone(new Rectangle(0, 0, w, maxHeight), PixelFormat.Format24bppRgb)) cut.Save(file, ImageFormat.Png);
                else
                    using (var rgb = bmp.Clone(new Rectangle(0, 0, w, h), PixelFormat.Format24bppRgb)) rgb.Save(file, ImageFormat.Png);
            }
        }
    }
}

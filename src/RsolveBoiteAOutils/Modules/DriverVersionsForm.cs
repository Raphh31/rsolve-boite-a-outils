using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.UI;
using RsolvePilotes.Infra;
using RsolvePilotes.Models;
using RsolvePilotes.Services;

namespace Rsolve.Modules
{
    /// <summary>
    /// Toutes les versions d'un pilote publiées dans le Catalogue Microsoft, pour revenir à une version
    /// précédente (pilote récent incompatible avec une mise à jour de Windows, bug…).
    /// </summary>
    public class DriverVersionsForm : Form
    {
        readonly InstalledDriver _driver;
        readonly Engine _engine;
        readonly DataGridView _grid = Ui.Grid();
        readonly Label _status = Ui.Muted("Recherche des versions…");
        readonly RButton _install = new RButton("Installer cette version", true);
        List<CatalogVersion> _versions = new List<CatalogVersion>();
        public bool Changed { get; private set; }

        public DriverVersionsForm(InstalledDriver driver, Engine engine)
        {
            DarkWindows.Apply(this);
            _driver = driver;
            _engine = engine;
            Text = "Versions du pilote : " + driver.DeviceName;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            Size = Scaling.Window(860, 560);
            MinimumSize = Scaling.Window(640, 420);

            var page = new ScrollPage();
            page.Add(Ui.Label(driver.DeviceName, Theme.H1));
            page.Add(Ui.Muted("Installé : " + driver.Version + (driver.Date.HasValue ? " du " + driver.DateText : "") + " · " + driver.Provider +
                              "\nUn point de restauration est créé avant le changement. La version actuelle reste dans le magasin de pilotes de Windows."));
            _grid.Columns.Add("ver", "Version");
            _grid.Columns.Add("date", "Date");
            _grid.Columns.Add("size", "Taille");
            _grid.Columns.Add("title", "Nom dans le catalogue");
            _grid.Columns[3].FillWeight = 260;
            page.Add(Ui.Row(_install));
            page.Add(_status);
            var card = new Card();
            card.Controls.Add(_grid);
            page.Add(card);
            Controls.Add(page);

            _install.Enabled = false;
            _grid.SelectionChanged += (s, e) => _install.Enabled = Selected() != null;
            _install.Click += async (s, e) => await InstallAsync();
            Shown += async (s, e) => await LoadAsync();
        }

        CatalogVersion Selected() => _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0].Tag as CatalogVersion : null;

        async Task LoadAsync()
        {
            try
            {
                _versions = await Task.Run(() => CatalogService.ListVersions(_driver.HardwareId));
            }
            catch (Exception ex)
            {
                _status.Text = "Catalogue Microsoft injoignable : " + ex.Message;
                return;
            }
            _grid.Rows.Clear();
            var installed = Versions.Parse(_driver.Version);
            foreach (var v in _versions.OrderByDescending(x => Versions.Parse(x.Version) ?? new Version(0, 0)))
            {
                var i = _grid.Rows.Add(v.Version, Format.Date(v.Date), v.SizeBytes > 0 ? Format.Size(v.SizeBytes) : "", v.Title);
                _grid.Rows[i].Tag = v;
                var pv = Versions.Parse(v.Version);
                if (pv != null && installed != null && pv == installed) _grid.Rows[i].DefaultCellStyle.ForeColor = Theme.Success;
            }
            Ui.Fill(_grid, 25);
            _status.Text = _versions.Count == 0
                ? "Aucune version trouvée dans le Catalogue Microsoft pour ce matériel."
                : _versions.Count + " version(s). En vert : celle installée. Choisis-en une puis « Installer cette version ».";
        }

        async Task InstallAsync()
        {
            var v = Selected();
            if (v == null) return;
            var older = Versions.Parse(v.Version) < Versions.Parse(_driver.Version);
            if (!Dialogs.Confirm(this, (older ? "Revenir à la version " : "Installer la version ") + v.Version + " pour « " + _driver.DeviceName + " » ?\n" +
                                       "Un point de restauration est créé avant. Le périphérique peut se couper quelques secondes.")) return;
            _install.Enabled = false;
            try
            {
                _status.Text = "Création du point de restauration…";
                await Task.Run(() => BackupService.CreateRestorePoint("Rsolve - avant changement de version de pilote"));
                var outcome = await Task.Run(() => _engine.InstallVersion(_driver, v, st => BeginInvoke((Action)(() => _status.Text = st))));
                _status.Text = outcome.Message + (outcome.RebootRequired ? " Redémarrage nécessaire." : "");
                Changed = outcome.Success;
            }
            catch (Exception ex)
            {
                _status.Text = "Échec : " + ex.Message;
            }
            finally
            {
                _install.Enabled = true;
            }
        }
    }
}

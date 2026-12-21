using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Media;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.Perf;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>
    /// Performances : capteurs en direct, overlay en jeu via RTSS, benchmark PresentMon,
    /// test de chauffe du processeur et liste complète des capteurs.
    /// </summary>
    public class PerformanceModule : ModuleView
    {
        static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly Color CpuColor = Theme.Warning;
        static readonly Color GpuColor = Theme.Accent;
        static readonly Color HotColor = Theme.Danger;

        const int HotkeyBench = 1, HotkeyOverlay = 2;

        public override string Title => "Performances";
        public override bool WorksInWinPE => false;

        readonly Timer _timer = new Timer { Interval = 1000 };
        KeyMetrics _lastKey;
        GlobalHotkeys _hotkeys;
        string _hotkeyInfo = "";

        // ---- En-tête ----
        readonly Pill _pSensors = new Pill("Capteurs…", Theme.Muted, Theme.Surface2);
        readonly Pill _pPawn = new Pill("PawnIO…", Theme.Muted, Theme.Surface2);
        readonly Pill _pRtss = new Pill("RTSS…", Theme.Muted, Theme.Surface2);
        readonly Pill _pPm = new Pill("PresentMon…", Theme.Muted, Theme.Surface2);
        readonly RButton _bPawn = new RButton("Installer PawnIO");
        readonly RButton _bRtss = new RButton("Installer RTSS");
        readonly Panel _content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        readonly List<(RButton button, Control page)> _tabs = new List<(RButton, Control)>();
        Control _activePage;

        public PerformanceModule()
        {
            var head = new VStack { Dock = DockStyle.Top, Padding = new Padding(20, 16, 20, 4) };
            head.Controls.Add(Ui.Label("Performances", Theme.H1));
            head.Controls.Add(Ui.Muted("Températures et charge en direct, infos dans le jeu, mesure des FPS et test de chauffe."));
            foreach (var p in new[] { _pSensors, _pPawn, _pRtss, _pPm }) p.Margin = new Padding(0, 6, 8, 0);
            head.Controls.Add(Ui.Row(_pSensors, _pPawn, _pRtss, _pPm, _bPawn, _bRtss));

            var tabRow = Ui.Row();
            head.Controls.Add(tabRow);

            Controls.Add(_content);
            Controls.Add(head);

            AddTab(tabRow, "En direct", BuildLive());
            AddTab(tabRow, "Overlay en jeu", BuildOverlay());
            AddTab(tabRow, "Benchmark", BuildBench());
            AddTab(tabRow, "Test de chauffe", BuildStress());
            AddTab(tabRow, "Tous les capteurs", BuildSensors());

            _bPawn.Visible = false;
            _bRtss.Visible = false;
            _bPawn.Click += async (s, e) => await InstallPawnIOAsync();
            _bRtss.Click += async (s, e) => await EnsureRtssAsync(true);

            _timer.Tick += (s, e) => Tick();
            Application.ApplicationExit += (s, e) => Cleanup();
        }

        void AddTab(FlowLayoutPanel row, string title, Control page)
        {
            var b = new RButton(title);
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            _content.Controls.Add(page);
            _tabs.Add((b, page));
            b.Click += (s, e) => ShowTab(page);
            row.Controls.Add(b);
        }

        void ShowTab(Control page)
        {
            foreach (var (button, p) in _tabs)
            {
                button.Primary = p == page;
                p.Visible = p == page;
            }
            _activePage = page;
            if (page == _sensorsPage) UpdateGrid(HardwareMonitor.Last, true);
            if (page == _benchPage) RefreshProcesses();
        }

        public override void OnFirstShow()
        {
            ShowTab(_tabs[0].page);
            HardwareMonitor.Start();
            _timer.Start();
            RegisterHotkeys();
            LoadHistory();
            Tick();
        }

        void RegisterHotkeys()
        {
            try
            {
                _hotkeys = new GlobalHotkeys();
                var okBench = _hotkeys.Register(HotkeyBench, Keys.F9, true, true);
                var okOverlay = _hotkeys.Register(HotkeyOverlay, Keys.F8, true, true);
                _hotkeys.Pressed += id =>
                {
                    if (id == HotkeyBench) ToggleBenchFromHotkey();
                    else if (id == HotkeyOverlay) ToggleOverlayFromHotkey();
                };
                _hotkeyInfo = (okBench ? "" : "Ctrl+Maj+F9 est déjà pris par un autre logiciel. ") + (okOverlay ? "" : "Ctrl+Maj+F8 est déjà pris par un autre logiciel.");
            }
            catch (Exception ex)
            {
                _hotkeyInfo = "Raccourcis clavier indisponibles : " + ex.Message;
            }
            if (_hotkeyInfo.Length > 0) { _benchStatus.Text = _hotkeyInfo; _ovStatus.Text = _hotkeyInfo; }
        }

        void Cleanup()
        {
            try { _timer.Stop(); } catch { }
            try { if (_ovActive) RtssOsd.Release(); } catch { }
            try { _capture?.Stop(); } catch { }
            try { _stress.Stop(); } catch { }
            try { _log?.Dispose(); _log = null; } catch { }
            try { _hotkeys?.Dispose(); } catch { }
        }

        // =====================================================================
        //  Boucle : une fois par seconde
        // =====================================================================

        void Tick()
        {
            UpdateHeader();
            var snap = HardwareMonitor.Last;
            var fresh = snap != null && !ReferenceEquals(snap.Key, _lastKey);
            if (fresh)
            {
                _lastKey = snap.Key;
                PushCharts(snap.Key);
                if (_activePage == _livePage) UpdateLive(snap.Key);
                if (_activePage == _sensorsPage) UpdateGrid(snap, false);
                WriteLog(snap);
                if (_capture != null) _benchSensors.Add(snap.Key);
                if (_stress.Running) StressTick(snap.Key);
            }
            else if (snap == null && _activePage == _livePage)
            {
                _liveNotice.Text = HardwareMonitor.Status;
            }
            // Capteurs muets pendant le test : plus de surveillance de la température, donc plus de test
            if (_stress.Running && (DateTime.Now - _stressLast).TotalSeconds > 15) EndStress("Arrêt de sécurité : les capteurs ne répondent plus.");
            BenchTick();
            if (_ovActive) UpdateOverlay(snap?.Key);
        }

        int _headerTicks;

        void UpdateHeader()
        {
            // Les vérifications système (registre, mémoire partagée) toutes les 3 secondes suffisent
            if (_headerTicks++ % 3 != 0) return;

            if (HardwareMonitor.Failed) _pSensors.Set("Capteurs : erreur", Theme.Danger, Pill.SoftOf(Theme.Danger));
            else if (HardwareMonitor.Ready) _pSensors.Set("Capteurs actifs", Theme.Success, Pill.SoftOf(Theme.Success));
            else _pSensors.Set("Capteurs : démarrage…", Theme.Muted, Theme.Surface2);

            var pawn = PawnIO.InstalledVersion();
            if (pawn == null)
            {
                _pPawn.Set("PawnIO absent : pas de température CPU", Theme.Warning, Pill.SoftOf(Theme.Warning));
                _bPawn.Text = "Installer PawnIO";
                _bPawn.Visible = true;
            }
            else if (!PawnIO.UpToDate)
            {
                _pPawn.Set("PawnIO " + VersionText(pawn) + " trop ancien", Theme.Warning, Pill.SoftOf(Theme.Warning));
                _bPawn.Text = "Mettre à jour PawnIO";
                _bPawn.Visible = true;
            }
            else
            {
                _pPawn.Set("PawnIO " + VersionText(pawn), Theme.Success, Pill.SoftOf(Theme.Success));
                _bPawn.Visible = false;
            }

            if (RtssOsd.IsRunning)
            {
                _pRtss.Set("RTSS lancé", Theme.Success, Pill.SoftOf(Theme.Success));
                _bRtss.Visible = false;
            }
            else if (RtssExe() != null)
            {
                _pRtss.Set("RTSS installé, pas lancé", Theme.Muted, Theme.Surface2);
                _bRtss.Text = "Lancer RTSS";
                _bRtss.Visible = true;
            }
            else
            {
                _pRtss.Set("RTSS absent (overlay)", Theme.Muted, Theme.Surface2);
                _bRtss.Text = "Installer RTSS";
                _bRtss.Visible = true;
            }

            var pm = PresentMonTool.Find();
            if (pm != null) _pPm.Set("PresentMon " + VersionText(RsolvePilotes.Infra.Versions.Parse(Path.GetFileName(pm)), "prêt"), Theme.Success, Pill.SoftOf(Theme.Success));
            else _pPm.Set("PresentMon : téléchargé au 1er benchmark", Theme.Muted, Theme.Surface2);
        }

        static string VersionText(Version v, string fallback = "?")
            => v == null ? fallback : v.Build >= 0 ? v.ToString(3) : v.ToString();

        string _rtssExe;
        DateTime _rtssExeChecked;

        /// <summary>Emplacement de RTSS, vérifié au plus toutes les 30 secondes (lecture du registre).</summary>
        string RtssExe(bool force = false)
        {
            if (force || (DateTime.Now - _rtssExeChecked).TotalSeconds > 30)
            {
                _rtssExe = RtssApp.FindExe();
                _rtssExeChecked = DateTime.Now;
            }
            return _rtssExe;
        }

        async Task InstallPawnIOAsync()
        {
            var msg = "PawnIO est un petit pilote open source et signé, utilisé par LibreHardwareMonitor et FanControl. " +
                      "Il remplace WinRing0, que Windows Defender bloque désormais.\n\n" +
                      "Il permet de lire la température du processeur et les sondes de la carte mère (ventilateurs, tensions).\n" +
                      "Il se désinstalle comme un logiciel normal (Paramètres > Applications).\n\nL'installer maintenant ?";
            if (DarkMessageBox.Show(FindForm(), msg, "Rsolve", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _bPawn.Enabled = false;
            _pPawn.Set("Installation de PawnIO…", Theme.Muted, Theme.Surface2);
            var err = await Task.Run(() => PawnIO.Install(l => Safe(() => _pPawn.Set(l, Theme.Muted, Theme.Surface2))));
            _bPawn.Enabled = true;
            if (err != null)
            {
                DarkMessageBox.Show(FindForm(), err, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                // Relance des capteurs pour profiter du pilote
                await Task.Run(() => HardwareMonitor.Restart());
                _cpuTempChart.Clear();
            }
            _headerTicks = 0;
            UpdateHeader();
        }

        /// <summary>Lance RTSS, ou propose de l'installer. Retourne vrai si RTSS tourne.</summary>
        async Task<bool> EnsureRtssAsync(bool fromButton)
        {
            if (RtssOsd.IsRunning) return true;
            if (RtssExe(true) != null)
            {
                _pRtss.Set("Lancement de RTSS…", Theme.Muted, Theme.Surface2);
                var ok = await Task.Run(() => RtssApp.Start());
                _headerTicks = 0;
                UpdateHeader();
                if (!ok) DarkMessageBox.Show(FindForm(), "RTSS ne répond pas. Lance-le à la main puis réessaie.", "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return ok;
            }

            var ask = "RivaTuner Statistics Server (RTSS) n'est pas installé. C'est lui qui dessine les infos dans le jeu " +
                      "(gratuit, utilisé par MSI Afterburner, toléré par les anti-triche).\n\nL'installer maintenant avec winget ?";
            if (DarkMessageBox.Show(FindForm(), ask, "Rsolve", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;

            _bRtss.Enabled = false;
            _pRtss.Set("Installation de RTSS…", Theme.Muted, Theme.Surface2);
            var log = new StringBuilder();
            var code = await Winget.RunAsync("install --id " + RtssApp.WingetId + " -e --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
                l => { lock (log) log.AppendLine(l); });
            _bRtss.Enabled = true;
            if (RtssExe(true) == null)
            {
                var text = code == 9009
                    ? "winget est introuvable sur ce PC. La page officielle de RTSS (Guru3D) va s'ouvrir : télécharge-le uniquement là, il existe de faux sites."
                    : "L'installation automatique n'a pas abouti (code " + code + "). La page officielle de RTSS (Guru3D) va s'ouvrir.";
                DarkMessageBox.Show(FindForm(), text, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Information);
                Runner.Open(RtssApp.OfficialPage);
                _headerTicks = 0;
                UpdateHeader();
                return false;
            }
            // Installé par nous : retiré à la Fin d'intervention
            Footprint.Remember(Footprint.Rtss);
            var started = await Task.Run(() => RtssApp.Start());
            _headerTicks = 0;
            UpdateHeader();
            return started;
        }

        // =====================================================================
        //  En direct
        // =====================================================================

        Control _livePage;
        Label _liveNotice;
        Label _cpuName, _gpuName, _cpuHint;
        MetricTile _tCpuTemp, _tCpuLoad, _tCpuClock, _tCpuPower;
        MetricTile _tGpuTemp, _tGpuHot, _tGpuLoad, _tGpuClock, _tGpuPower, _tGpuFan, _tVram;
        MetricTile _tRam, _tDisk;
        LiveChart _cpuTempChart, _loadChart;
        RButton _logButton;
        Label _logInfo;
        StreamWriter _log;
        List<string> _logIds;

        Control BuildLive()
        {
            var page = new ScrollPage();
            _livePage = page;
            _liveNotice = Ui.Muted("");
            page.Add(_liveNotice);

            var cpu = new Card("Processeur");
            _cpuName = Ui.Muted("");
            _cpuHint = Ui.Muted("");
            cpu.Controls.Add(_cpuName);
            _tCpuTemp = new MetricTile("Température");
            _tCpuLoad = new MetricTile("Charge");
            _tCpuClock = new MetricTile("Fréquence moyenne", 150);
            _tCpuPower = new MetricTile("Consommation");
            cpu.Controls.Add(Ui.Row(_tCpuTemp, _tCpuLoad, _tCpuClock, _tCpuPower));
            cpu.Controls.Add(_cpuHint);
            page.Add(cpu);

            var gpu = new Card("Carte graphique");
            _gpuName = Ui.Muted("");
            gpu.Controls.Add(_gpuName);
            _tGpuTemp = new MetricTile("Température");
            _tGpuHot = new MetricTile("Point chaud");
            _tGpuLoad = new MetricTile("Charge");
            _tGpuClock = new MetricTile("Fréquence");
            _tGpuPower = new MetricTile("Consommation");
            _tGpuFan = new MetricTile("Ventilateurs");
            _tVram = new MetricTile("Mémoire vidéo", 160);
            gpu.Controls.Add(Ui.Row(_tGpuTemp, _tGpuHot, _tGpuLoad, _tGpuClock, _tGpuPower, _tGpuFan, _tVram));
            page.Add(gpu);

            var other = new Card("Mémoire et disques");
            _tRam = new MetricTile("Mémoire vive utilisée", 190);
            _tDisk = new MetricTile("Disque le plus chaud", 220);
            other.Controls.Add(Ui.Row(_tRam, _tDisk));
            page.Add(other);

            _cpuTempChart = new LiveChart { Title = "Températures", Unit = "°C" };
            _cpuTempChart.AddSeries("CPU", CpuColor);
            _cpuTempChart.AddSeries("GPU", GpuColor);
            _cpuTempChart.AddSeries("Point chaud", HotColor);
            page.Add(_cpuTempChart);

            _loadChart = new LiveChart { Title = "Charge", Unit = "%", FixedMax = 100 };
            _loadChart.AddSeries("CPU", CpuColor);
            _loadChart.AddSeries("GPU", GpuColor);
            page.Add(_loadChart);

            var logCard = new Card("Enregistrer les capteurs", "Écrit toutes les valeurs chaque seconde dans un fichier CSV (ouvrable dans Excel) : pratique pour traquer une surchauffe ou un plantage aléatoire.");
            _logButton = new RButton("Démarrer l'enregistrement");
            _logInfo = Ui.Muted("");
            _logButton.Click += (s, e) => ToggleLog();
            logCard.Controls.Add(Ui.Row(_logButton));
            logCard.Controls.Add(_logInfo);
            page.Add(logCard);
            return page;
        }

        static string V(float? v, string unit, string fmt = "0") => v.HasValue ? v.Value.ToString(fmt, Fr) + " " + unit : "–";

        static Color TempColor(float? t, float warn, float bad)
            => !t.HasValue ? Theme.Muted : t >= bad ? Theme.Danger : t >= warn ? Theme.Warning : Theme.Text;

        void PushCharts(KeyMetrics k)
        {
            _cpuTempChart.Push(k.CpuTemp, k.GpuTemp, k.GpuHotSpot);
            _loadChart.Push(k.CpuLoad, k.GpuLoad);
        }

        void UpdateLive(KeyMetrics k)
        {
            _liveNotice.Text = HardwareMonitor.Failed ? HardwareMonitor.Status : "";
            _liveNotice.Visible = _liveNotice.Text.Length > 0;
            _cpuName.Text = k.CpuName;
            _tCpuTemp.Set(V(k.CpuTemp, "°C"), TempColor(k.CpuTemp, 85, 95));
            _tCpuLoad.Set(V(k.CpuLoad, "%"));
            _tCpuClock.Set(V(k.CpuClock, "MHz"));
            _tCpuPower.Set(V(k.CpuPower, "W"));
            _cpuHint.Text = !k.CpuTemp.HasValue && PawnIO.InstalledVersion() == null
                ? "La température du processeur demande le pilote PawnIO (bouton « Installer PawnIO » en haut)."
                : "";
            _cpuHint.Visible = _cpuHint.Text.Length > 0;

            _gpuName.Text = string.IsNullOrEmpty(k.GpuName) ? "Aucune carte graphique détectée par les capteurs" : k.GpuName;
            _tGpuTemp.Set(V(k.GpuTemp, "°C"), TempColor(k.GpuTemp, 80, 90));
            _tGpuHot.Set(V(k.GpuHotSpot, "°C"), TempColor(k.GpuHotSpot, 95, 105));
            _tGpuLoad.Set(V(k.GpuLoad, "%"));
            _tGpuClock.Set(V(k.GpuClock, "MHz"));
            _tGpuPower.Set(V(k.GpuPower, "W"));
            _tGpuFan.Set(k.GpuFanRpm.HasValue ? V(k.GpuFanRpm, "tr/min") : V(k.GpuFanPercent, "%"));
            _tVram.Set(k.VramUsedMb.HasValue
                ? (k.VramUsedMb.Value / 1024f).ToString("0.0", Fr) + (k.VramTotalMb.HasValue ? " / " + (k.VramTotalMb.Value / 1024f).ToString("0", Fr) : "") + " Go"
                : "–");

            if (k.RamUsedGb.HasValue)
            {
                var total = k.RamUsedGb.Value + (k.RamAvailableGb ?? 0);
                _tRam.Set(k.RamUsedGb.Value.ToString("0.0", Fr) + " / " + total.ToString("0", Fr) + " Go", k.RamLoad >= 90 ? Theme.Warning : Theme.Text);
            }
            else _tRam.Set("–");
            _tDisk.Caption = string.IsNullOrEmpty(k.MaxDiskTempName) ? "Disque le plus chaud" : Short(k.MaxDiskTempName, 30);
            _tDisk.Set(V(k.MaxDiskTemp, "°C"), TempColor(k.MaxDiskTemp, 60, 70));
        }

        static string Short(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 1) + "…";

        void ToggleLog()
        {
            if (_log != null)
            {
                _log.Dispose();
                _log = null;
                _logButton.Text = "Démarrer l'enregistrement";
                _logButton.Primary = false;
                return;
            }
            try
            {
                var file = Path.Combine(Env.DataDir("Rapports"), "Capteurs_" + Environment.MachineName + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".csv");
                _log = new StreamWriter(file, false, new UTF8Encoding(true)) { AutoFlush = true };
                _logIds = null;
                _logButton.Text = "Arrêter l'enregistrement";
                _logButton.Primary = true;
                _logInfo.Text = "Fichier : " + file;
            }
            catch (Exception ex)
            {
                _logInfo.Text = "Impossible de créer le fichier : " + ex.Message;
            }
        }

        void WriteLog(MonitorSnapshot snap)
        {
            if (_log == null) return;
            try
            {
                if (_logIds == null)
                {
                    _logIds = snap.All.Select(r => r.Id).ToList();
                    _log.WriteLine("Heure;" + string.Join(";", snap.All.Select(r => (r.Hardware + " - " + r.Name + " (" + r.Unit + ")").Replace(";", ","))));
                }
                var map = snap.All.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
                var sb = new StringBuilder(DateTime.Now.ToString("HH:mm:ss", Inv));
                foreach (var id in _logIds)
                {
                    sb.Append(';');
                    if (map.TryGetValue(id, out var r) && r.Value.HasValue) sb.Append(r.Value.Value.ToString("0.###", Fr));
                }
                _log.WriteLine(sb.ToString());
            }
            catch { }
        }

        // =====================================================================
        //  Overlay en jeu (RTSS)
        // =====================================================================

        OverlayOptions _ovOpt;
        bool _ovActive;
        RButton _ovButton;
        Label _ovStatus;
        TextBox _ovPreview;
        string _ovFlash;
        DateTime _ovFlashUntil;

        Control BuildOverlay()
        {
            var page = new ScrollPage();
            _ovOpt = OverlayOptions.Load();

            var c = new Card("Infos dans le jeu", "Rsolve envoie ses mesures à RivaTuner Statistics Server (RTSS), qui les affiche dans le jeu comme avec MSI Afterburner. " +
                                                  "Rsolve n'injecte rien dans le jeu, et RTSS est toléré par les anti-triche depuis des années.");
            _ovButton = new RButton("Activer l'overlay", true);
            _ovButton.Click += async (s, e) => await ToggleOverlayAsync();
            _ovStatus = Ui.Muted("Raccourci dans le jeu : Ctrl+Maj+F8 pour afficher ou masquer. Laisse la boîte à outils ouverte (tu peux la réduire).");
            c.Controls.Add(Ui.Row(_ovButton));
            c.Controls.Add(_ovStatus);
            page.Add(c);

            var opts = new Card("Ce qui s'affiche");
            var groups = new (string title, (string label, string field)[] items)[]
            {
                ("Images", new[] { ("FPS", "Fps"), ("Temps d'image (ms)", "FrameTime") }),
                ("Carte graphique", new[] { ("Température", "GpuTemp"), ("Point chaud", "GpuHotSpot"), ("Charge", "GpuLoad"), ("Fréquence", "GpuClock"), ("Consommation", "GpuPower"), ("Ventilateurs", "GpuFan"), ("Mémoire vidéo", "Vram") }),
                ("Processeur", new[] { ("Température", "CpuTemp"), ("Charge", "CpuLoad"), ("Fréquence", "CpuClock"), ("Consommation", "CpuPower") }),
                ("Autres", new[] { ("Mémoire vive", "Ram"), ("Heure", "Time") }),
            };
            foreach (var g in groups)
            {
                opts.Controls.Add(Ui.Label(g.title, Theme.Bold));
                var row = Ui.Row();
                foreach (var (label, field) in g.items)
                {
                    var f = typeof(OverlayOptions).GetField(field);
                    var cb = Ui.Check(label, (bool)f.GetValue(_ovOpt));
                    cb.CheckedChanged += (s, e) =>
                    {
                        f.SetValue(_ovOpt, cb.Checked);
                        _ovOpt.Save();
                        UpdatePreview();
                    };
                    row.Controls.Add(cb);
                }
                opts.Controls.Add(row);
            }
            page.Add(opts);

            var prev = new Card("Aperçu (sans les couleurs)");
            _ovPreview = Ui.Notes(130);
            _ovPreview.ReadOnly = true;
            _ovPreview.Font = Theme.Mono;
            _ovPreview.BackColor = Theme.Bg;
            prev.Controls.Add(_ovPreview);
            page.Add(prev);

            var help = new Card("Si rien ne s'affiche dans le jeu");
            help.Controls.Add(Ui.Muted("• Dans RTSS (icône près de l'horloge), « Show On-Screen Display » doit être sur ON.\n" +
                                       "• « Application detection level » ne doit pas être sur None.\n" +
                                       "• Certains jeux avec anti-triche très strict refusent tout overlay : c'est normal, la mesure benchmark marche quand même.\n" +
                                       "• La position et la taille du texte se règlent dans RTSS (On-Screen Display zoom et position)."));
            page.Add(help);
            UpdatePreview();
            return page;
        }

        void UpdatePreview()
        {
            if (_ovPreview == null) return;
            var k = HardwareMonitor.Last?.Key ?? new KeyMetrics { GpuTemp = 64, GpuLoad = 98, GpuClock = 2430, GpuPower = 245, VramUsedMb = 9400, CpuTemp = 71, CpuLoad = 38, RamUsedGb = 10.2f };
            var text = OverlayText.Build(k, _ovOpt, false).Replace("\n", Environment.NewLine);
            if (_ovOpt.Fps || _ovOpt.FrameTime) text += Environment.NewLine + "FPS  (valeurs fournies par RTSS dans le jeu)";
            _ovPreview.Text = text;
        }

        async Task ToggleOverlayAsync()
        {
            if (_ovActive)
            {
                _ovActive = false;
                RtssOsd.Release();
                _ovButton.Text = "Activer l'overlay";
                _ovButton.Primary = true;
                _ovStatus.Text = "Overlay désactivé.";
                return;
            }
            if (!await EnsureRtssAsync(false)) return;
            _ovActive = true;
            _ovButton.Text = "Désactiver l'overlay";
            _ovButton.Primary = false;
            _ovStatus.Text = "Overlay actif : lance ton jeu. Ctrl+Maj+F8 pour masquer.";
            UpdateOverlay(HardwareMonitor.Last?.Key);
        }

        void ToggleOverlayFromHotkey()
        {
            if (_ovActive)
            {
                _ovActive = false;
                RtssOsd.Release();
                _ovButton.Text = "Activer l'overlay";
                _ovButton.Primary = true;
                _ovStatus.Text = "Overlay masqué (Ctrl+Maj+F8 pour le réafficher).";
            }
            else if (RtssOsd.IsRunning)
            {
                _ovActive = true;
                _ovButton.Text = "Désactiver l'overlay";
                _ovButton.Primary = false;
                _ovStatus.Text = "Overlay actif.";
                UpdateOverlay(HardwareMonitor.Last?.Key);
            }
            else
            {
                SystemSounds.Exclamation.Play();
                _ovStatus.Text = "RTSS n'est pas lancé : ouvre l'onglet Overlay et clique sur « Activer l'overlay ».";
            }
        }

        /// <summary>Message temporaire dans l'overlay (retour visuel des raccourcis pendant le jeu).</summary>
        void Flash(string text, int seconds = 3)
        {
            _ovFlash = text;
            _ovFlashUntil = DateTime.Now.AddSeconds(seconds);
            if (_ovActive) UpdateOverlay(HardwareMonitor.Last?.Key);
        }

        void UpdateOverlay(KeyMetrics k)
        {
            string rec = null;
            if (_capture != null)
            {
                var el = DateTime.Now - _capture.Started;
                rec = ((int)el.TotalMinutes).ToString("00") + ":" + el.Seconds.ToString("00") + (_capture.Seconds > 0 ? " / " + (_capture.Seconds / 60).ToString("00") + ":" + (_capture.Seconds % 60).ToString("00") : "");
            }
            else if (_countdown > 0) rec = "départ dans " + _countdown + " s";
            var tags = RtssOsd.SupportsTags;
            var text = OverlayText.Build(k, _ovOpt, tags, rec);
            if (_ovFlash != null && DateTime.Now < _ovFlashUntil) text += "\n" + (tags ? "<C0>" + _ovFlash + "<C>" : _ovFlash);
            if (!RtssOsd.Update(text) && !RtssOsd.IsRunning)
                _ovStatus.Text = "RTSS ne tourne plus : relance-le pour retrouver l'overlay.";
        }

        // =====================================================================
        //  Benchmark (PresentMon)
        // =====================================================================

        Control _benchPage;
        ComboBox _procCombo, _durationCombo;
        RButton _benchStart, _benchStop;
        Label _benchStatus;
        Card _benchResultCard;
        DataGridView _history;
        BenchCapture _capture;
        WindowedProcess _captureTarget;
        List<KeyMetrics> _benchSensors = new List<KeyMetrics>();
        int _countdown;
        WindowedProcess _pendingTarget;
        string _pcLine;

        static readonly (string label, int seconds)[] Durations =
        {
            ("30 secondes", 30), ("1 minute", 60), ("1 min 30", 90), ("2 minutes", 120), ("3 minutes", 180), ("5 minutes", 300), ("Jusqu'à l'arrêt (Ctrl+Maj+F9)", 0),
        };

        Control BuildBench()
        {
            var page = new ScrollPage();
            _benchPage = page;

            var c = new Card("Mesurer les FPS d'un jeu",
                "Mesure image par image avec PresentMon (Intel), sans rien injecter dans le jeu. Le plus simple : lance ton jeu, place-toi dans une scène, " +
                "appuie sur Ctrl+Maj+F9 pour démarrer, rappuie pour arrêter (ou laisse la durée choisie s'écouler). Le rapport s'ouvre à la fin.");

            _procCombo = new DarkCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420, BackColor = Theme.Surface2, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat, Font = Theme.Body };
            var refresh = new RButton("Actualiser");
            refresh.Click += (s, e) => RefreshProcesses();
            c.Controls.Add(Ui.Label("Jeu (ou appli) à mesurer", Theme.Bold));
            c.Controls.Add(Ui.Row(_procCombo, refresh));

            _durationCombo = new DarkCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, BackColor = Theme.Surface2, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat, Font = Theme.Body };
            foreach (var d in Durations) _durationCombo.Items.Add(d.label);
            _durationCombo.SelectedIndex = 1;
            c.Controls.Add(Ui.Label("Durée", Theme.Bold));
            c.Controls.Add(Ui.Row(_durationCombo));

            _benchStart = new RButton("Démarrer dans 10 s", true);
            _benchStop = new RButton("Arrêter") { Enabled = false };
            _benchStart.Click += async (s, e) => await StartBenchAsync(_procCombo.SelectedItem as WindowedProcess, 10);
            _benchStop.Click += (s, e) => StopBench();
            c.Controls.Add(Ui.Row(_benchStart, _benchStop));
            _benchStatus = Ui.Muted("Astuce : avec le bouton, tu as 10 secondes pour revenir dans le jeu. Avec Ctrl+Maj+F9, la mesure démarre tout de suite sur le jeu affiché.");
            c.Controls.Add(_benchStatus);
            page.Add(c);

            _benchResultCard = new Card("Dernier résultat") { Visible = false };
            page.Add(_benchResultCard);

            var h = new Card("Historique", "Double-clic pour rouvrir un rapport. Pratique pour comparer avant et après une mise à jour de pilote ou un nettoyage.");
            _history = Ui.Grid();
            _history.Columns.Add("date", "Date");
            _history.Columns.Add("jeu", "Jeu");
            _history.Columns.Add("duree", "Durée");
            _history.Columns.Add("fps", "FPS moyen");
            _history.Columns.Add("low1", "1 % low");
            _history.Columns.Add("low01", "0,1 % low");
            _history.Columns.Add("gpu", "Carte graphique");
            _history.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex < 0) return;
                var path = _history.Rows[e.RowIndex].Tag as string;
                if (!string.IsNullOrEmpty(path) && File.Exists(path)) Runner.Open(path);
            };
            h.Controls.Add(_history);
            page.Add(h);
            return page;
        }

        void RefreshProcesses()
        {
            if (_procCombo == null) return;
            var previous = (_procCombo.SelectedItem as WindowedProcess)?.Name;
            _procCombo.Items.Clear();
            foreach (var p in Processes.Windowed()) _procCombo.Items.Add(p);
            for (int i = 0; i < _procCombo.Items.Count; i++)
                if (((WindowedProcess)_procCombo.Items[i]).Name == previous) { _procCombo.SelectedIndex = i; break; }
            if (_procCombo.SelectedIndex < 0 && _procCombo.Items.Count > 0) _procCombo.SelectedIndex = 0;
        }

        void LoadHistory()
        {
            _history.Rows.Clear();
            foreach (var e in BenchReport.History().Take(50))
            {
                var i = _history.Rows.Add(e.Date.ToString("dd/MM/yyyy HH:mm", Fr), e.Game, ((int)e.Duration) + " s", e.AvgFps.ToString("0", Fr), e.Low1.ToString("0", Fr), e.Low01.ToString("0", Fr), e.Gpu);
                _history.Rows[i].Tag = e.Report;
            }
            Ui.Fill(_history, 12);
        }

        int SelectedSeconds() => Durations[Math.Max(0, _durationCombo.SelectedIndex)].seconds;

        void ToggleBenchFromHotkey()
        {
            if (_capture != null) { StopBench(); return; }
            if (_countdown > 0) { _countdown = 0; _pendingTarget = null; _benchStatus.Text = "Départ annulé."; Flash("Départ annulé"); SetBenchButtons(false); return; }
            var fg = Processes.Foreground();
            if (fg == null)
            {
                SystemSounds.Exclamation.Play();
                _benchStatus.Text = "Aucun jeu au premier plan : appuie sur Ctrl+Maj+F9 depuis le jeu.";
                return;
            }
            var _ = StartBenchAsync(fg, 0);
        }

        async Task StartBenchAsync(WindowedProcess target, int delay)
        {
            if (_capture != null || _countdown > 0) return;
            if (target == null) { _benchStatus.Text = "Choisis d'abord le jeu à mesurer (lance-le puis clique sur Actualiser)."; return; }

            var pm = PresentMonTool.Find();
            if (pm != null && !await Task.Run(() => PresentMonTool.IsTrusted(pm)))
            {
                // Exe modifié ou d'origine inconnue : on ne le lance pas, on en retélécharge un propre
                try { File.Delete(pm); } catch { }
                pm = null;
            }
            if (pm == null)
            {
                _benchStart.Enabled = false;
                try
                {
                    pm = await Task.Run(() => PresentMonTool.Download(l => Safe(() => _benchStatus.Text = l)));
                }
                catch (Exception ex)
                {
                    _benchStatus.Text = "Téléchargement de PresentMon impossible : " + ex.Message + ". Vérifie la connexion internet, ou dépose l'exe officiel (signé par Intel) PresentMon-x.y.z-x64.exe dans le dossier Outils.";
                    _benchStart.Enabled = true;
                    return;
                }
                _benchStart.Enabled = true;
                _headerTicks = 0;
            }
            if (_pcLine == null) _pcLine = await Task.Run(() => PcLine());

            _pendingTarget = target;
            SetBenchButtons(true);
            if (delay > 0)
            {
                _countdown = delay;
                _benchStatus.Text = "Départ dans " + _countdown + " s : retourne dans « " + target.Title + " ».";
                return;
            }
            BeginCapture(pm);
        }

        void BeginCapture(string pm)
        {
            var target = _pendingTarget;
            _pendingTarget = null;
            _countdown = 0;
            if (target == null) { SetBenchButtons(false); return; }
            try
            {
                var csv = Path.Combine(BenchReport.Dir, "mesure_" + Env.SafeFileName(target.Name) + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".csv");
                _benchSensors = new List<KeyMetrics>();
                _captureTarget = target;
                _capture = BenchCapture.Start(pm, target.Pid, target.Name, SelectedSeconds(), csv);
                SystemSounds.Asterisk.Play();
                Flash("Mesure démarrée", 2);
                _benchStatus.Text = "Mesure en cours sur « " + target.Title + " »…";
            }
            catch (Exception ex)
            {
                _capture = null;
                SetBenchButtons(false);
                _benchStatus.Text = "Impossible de lancer PresentMon : " + ex.Message;
            }
        }

        void SetBenchButtons(bool running)
        {
            _benchStart.Enabled = !running;
            _benchStop.Enabled = running;
        }

        void BenchTick()
        {
            if (_countdown > 0)
            {
                _countdown--;
                if (_countdown > 0) { _benchStatus.Text = "Départ dans " + _countdown + " s…"; return; }
                var pm = PresentMonTool.Find();
                if (pm != null) BeginCapture(pm);
                return;
            }
            if (_capture == null) return;
            var el = DateTime.Now - _capture.Started;
            _benchStatus.Text = "Mesure en cours sur « " + _captureTarget?.Title + " » : " + ((int)el.TotalMinutes).ToString("00") + ":" + el.Seconds.ToString("00")
                                + (_capture.Seconds > 0 ? " / " + (_capture.Seconds / 60).ToString("00") + ":" + (_capture.Seconds % 60).ToString("00") : "  (Ctrl+Maj+F9 pour arrêter)");
            if (_capture.HasExited) { var _ = FinishBenchAsync(); }
        }

        void StopBench()
        {
            if (_countdown > 0) { _countdown = 0; _pendingTarget = null; SetBenchButtons(false); _benchStatus.Text = "Départ annulé."; return; }
            if (_capture == null) return;
            _benchStatus.Text = "Arrêt de la mesure…";
            var c = _capture;
            Task.Run(() => c.Stop());
        }

        bool _finishing;

        async Task FinishBenchAsync()
        {
            if (_finishing || _capture == null) return;
            _finishing = true;
            var capture = _capture;
            var target = _captureTarget;
            var sensors = _benchSensors;
            _capture = null;
            SystemSounds.Asterisk.Play();
            Flash("Mesure terminée", 3);
            _benchStatus.Text = "Analyse des images…";

            BenchResult result = null;
            string report = null;
            try
            {
                result = await Task.Run(() =>
                {
                    capture.WaitForExit(5000);
                    var r = BenchAnalyzer.Analyze(capture.CsvPath);
                    r.Date = capture.Started;
                    r.Sensors = sensors;
                    if (target != null && !string.IsNullOrWhiteSpace(target.Title)) r.Game = target.Title;
                    if (r.Error == null)
                    {
                        report = BenchReport.Write(r, _pcLine ?? "");
                        BenchReport.AddToHistory(r, report);
                    }
                    return r;
                });
            }
            catch (Exception ex)
            {
                _benchStatus.Text = "Analyse impossible : " + ex.Message;
            }
            _finishing = false;
            SetBenchButtons(false);
            if (result == null) return;

            if (result.Error != null)
            {
                var tail = string.Join(" ", capture.Output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Reverse().Take(3).Reverse());
                _benchStatus.Text = result.Error + (tail.Length > 0 ? "  PresentMon : " + tail : "");
                return;
            }
            _benchStatus.Text = "Mesure terminée : " + result.AvgFps.ToString("0", Fr) + " FPS de moyenne. Rapport enregistré dans Rapports\\Benchmarks.";
            InterventionLog.Add("Benchmark", Disks.HealthLevel.Good, result.Game + " : " + result.AvgFps.ToString("0", Fr) + " FPS de moyenne, 1 % low " + result.Low1.ToString("0", Fr)
                                                                  + " FPS, " + result.Stutters + " saccade(s) sur " + result.DurationSec.ToString("0", Fr) + " s.");
            ShowResult(result, report);
            LoadHistory();
            if (report != null) Runner.Open(report);
        }

        void ShowResult(BenchResult r, string report)
        {
            var card = _benchResultCard;
            card.SuspendLayout();
            card.Controls.Clear();
            card.Controls.Add(Ui.Label("Dernier résultat : " + r.Game, Theme.H2));
            card.Controls.Add(Ui.Muted(r.Date.ToString("dd/MM/yyyy HH:mm", Fr) + " · " + r.DurationSec.ToString("0", Fr) + " s · " + r.Frames.ToString("#,0", Fr) + " images" + (string.IsNullOrEmpty(r.Api) ? "" : " · " + r.Api)));

            var t1 = new MetricTile("FPS moyen"); t1.Set(r.AvgFps.ToString("0", Fr), Theme.Accent);
            var t2 = new MetricTile("1 % low"); t2.Set(r.Low1.ToString("0", Fr));
            var t3 = new MetricTile("0,1 % low"); t3.Set(r.Low01.ToString("0", Fr));
            var t4 = new MetricTile("Saccades"); t4.Set(r.Stutters.ToString(Fr), r.StutterPercentTime > 2 ? Theme.Warning : Theme.Text);
            card.Controls.Add(Ui.Row(t1, t2, t3, t4));

            // Comparaison avec le test précédent du même jeu
            var previous = BenchReport.History().Where(h => string.Equals(h.Game, r.Game, StringComparison.OrdinalIgnoreCase) && Math.Abs((h.Date - r.Date).TotalMinutes) > 1).FirstOrDefault();
            if (previous != null && previous.AvgFps > 0)
            {
                var delta = (r.AvgFps - previous.AvgFps) / previous.AvgFps * 100;
                card.Controls.Add(Ui.Label((delta >= 0 ? "+" : "") + delta.ToString("0.0", Fr) + " % de FPS moyen par rapport au test du " + previous.Date.ToString("dd/MM/yyyy", Fr)
                                           + " (" + previous.AvgFps.ToString("0", Fr) + " FPS).", Theme.Body, Math.Abs(delta) < 3 ? Theme.Muted : delta > 0 ? Theme.Success : Theme.Warning));
            }

            foreach (var (level, text) in BenchReport.Verdicts(r))
            {
                var color = level == "good" ? Theme.Success : level == "caution" ? Theme.Warning : Theme.Muted;
                var l = Ui.Label("• " + text, Theme.Body, color);
                card.Controls.Add(l);
            }
            if (report != null)
            {
                var open = new RButton("Ouvrir le rapport", true);
                open.Click += (s, e) => Runner.Open(report);
                var folder = new RButton("Ouvrir le dossier");
                folder.Click += (s, e) => Runner.Open(BenchReport.Dir);
                card.Controls.Add(Ui.Row(open, folder));
            }
            card.Visible = true;
            card.ResumeLayout();
        }

        static string PcLine()
        {
            var parts = new List<string>();
            try
            {
                var k = HardwareMonitor.Last?.Key;
                if (k != null && k.CpuName.Length > 0) parts.Add(k.CpuName);
                if (k != null && k.GpuName.Length > 0)
                {
                    var driver = "";
                    foreach (var vc in Wmi.Query("SELECT Name, DriverVersion FROM Win32_VideoController"))
                        if (Wmi.Str(vc, "Name").IndexOf(k.GpuName, StringComparison.OrdinalIgnoreCase) >= 0 || k.GpuName.IndexOf(Wmi.Str(vc, "Name"), StringComparison.OrdinalIgnoreCase) >= 0)
                            driver = Wmi.Str(vc, "DriverVersion");
                    parts.Add(k.GpuName + (driver.Length > 0 ? " (pilote " + driver + ")" : ""));
                }
                foreach (var cs in Wmi.Query("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem"))
                {
                    var b = Wmi.Long(cs, "TotalPhysicalMemory");
                    if (b.HasValue) parts.Add(Math.Round(b.Value / 1073741824.0).ToString("0", Fr) + " Go de RAM");
                }
                foreach (var os in Wmi.Query("SELECT Caption, BuildNumber FROM Win32_OperatingSystem"))
                    parts.Add(Wmi.Str(os, "Caption").Replace("Microsoft ", "") + " (build " + Wmi.Str(os, "BuildNumber") + ")");
            }
            catch { }
            return string.Join(" · ", parts);
        }

        // =====================================================================
        //  Test de chauffe du processeur
        // =====================================================================

        readonly CpuStress _stress = new CpuStress();
        ComboBox _stressDuration;
        RButton _stressButton;
        Label _stressStatus, _stressResult;
        LiveChart _stressTemp, _stressClock;
        List<KeyMetrics> _stressSamples = new List<KeyMetrics>();
        DateTime _stressStart, _stressLast;
        IDisposable _stressOp;
        int _stressSeconds;
        int _overheat;

        static readonly (string label, int seconds)[] StressDurations =
        {
            ("1 minute", 60), ("3 minutes", 180), ("5 minutes", 300), ("10 minutes", 600), ("15 minutes", 900),
        };

        Control BuildStress()
        {
            var page = new ScrollPage();
            var c = new Card("Test de chauffe du processeur",
                "Fait travailler tous les cœurs à 100 % et surveille la température et la fréquence. Utile après un dépoussiérage ou un changement de pâte thermique, " +
                "ou quand un PC chauffe, ralentit ou s'éteint tout seul. Arrêt automatique si le processeur dépasse 105 °C.");
            _stressDuration = new DarkCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180, BackColor = Theme.Surface2, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat, Font = Theme.Body };
            foreach (var d in StressDurations) _stressDuration.Items.Add(d.label);
            _stressDuration.SelectedIndex = 2;
            _stressButton = new RButton("Lancer le test", true);
            _stressButton.Click += (s, e) => ToggleStress();
            c.Controls.Add(Ui.Row(_stressDuration, _stressButton));
            _stressStatus = Ui.Muted("");
            c.Controls.Add(_stressStatus);
            page.Add(c);

            _stressTemp = new LiveChart { Title = "Processeur", Unit = "", Capacity = 300 };
            _stressTemp.AddSeries("Température (°C)", HotColor);
            _stressTemp.AddSeries("Consommation (W)", CpuColor);
            page.Add(_stressTemp);
            _stressClock = new LiveChart { Title = "Fréquence moyenne", Unit = "MHz", Capacity = 300 };
            _stressClock.AddSeries("Cœurs", GpuColor);
            page.Add(_stressClock);

            var r = new Card("Résultat");
            _stressResult = Ui.Label("Lance le test pour obtenir un avis sur le refroidissement.", Theme.Body, Theme.Muted);
            r.Controls.Add(_stressResult);
            page.Add(r);
            return page;
        }

        void ToggleStress()
        {
            if (_stress.Running) { EndStress("Test arrêté."); return; }
            var k = HardwareMonitor.Last?.Key;
            if (k == null || !k.CpuTemp.HasValue)
            {
                var msg = "La température du processeur n'est pas lisible" + (PawnIO.InstalledVersion() == null ? " (il faut le pilote PawnIO, bouton en haut)" : "") +
                          ".\nSans elle, le test ne peut pas surveiller la chauffe ni s'arrêter tout seul. Le lancer quand même ?";
                if (DarkMessageBox.Show(FindForm(), msg, "Rsolve", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            }
            if (SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline &&
                !Dialogs.Confirm(FindForm(), "Le PC est sur batterie : Windows bride le processeur et le test ne voudra rien dire.\n\nBranche le chargeur. Lancer quand même ?")) return;
            _stressSamples = new List<KeyMetrics>();
            _stressSeconds = StressDurations[Math.Max(0, _stressDuration.SelectedIndex)].seconds;
            _stressTemp.Clear();
            _stressClock.Clear();
            _overheat = 0;
            _stressStart = _stressLast = DateTime.Now;
            _stressOp = Operations.Begin("Test de chauffe");
            _stress.Start();
            _stressButton.Text = "Arrêter le test";
            _stressButton.Primary = false;
            _stressDuration.Enabled = false;
            _stressResult.Text = "Test en cours…";
            _stressResult.ForeColor = Theme.Muted;
        }

        void StressTick(KeyMetrics k)
        {
            _stressLast = DateTime.Now;
            _stressSamples.Add(k);
            _stressTemp.Push(k.CpuTemp, k.CpuPower);
            _stressClock.Push(k.CpuClock);
            var el = (int)(DateTime.Now - _stressStart).TotalSeconds;
            _stressStatus.Text = "En cours : " + (el / 60) + ":" + (el % 60).ToString("00") + " / " + (_stressSeconds / 60) + ":00   ·   " +
                                 V(k.CpuTemp, "°C") + "   ·   " + V(k.CpuClock, "MHz") + "   ·   " + V(k.CpuPower, "W");
            if (k.CpuTemp >= 105) _overheat++;
            else _overheat = 0;
            if (_overheat >= 2) { EndStress("Arrêt de sécurité : le processeur a dépassé 105 °C."); return; }
            if (el >= _stressSeconds) EndStress("Test terminé.");
        }

        void EndStress(string why)
        {
            _stress.Stop();
            _stressOp?.Dispose();
            _stressOp = null;
            _stressButton.Text = "Lancer le test";
            _stressButton.Primary = true;
            _stressDuration.Enabled = true;
            _stressStatus.Text = why;
            var (color, text) = StressVerdict(_stressSamples, why.StartsWith("Arrêt de sécurité"));
            _stressResult.Text = text;
            _stressResult.ForeColor = color;
            if (_stressSamples.Count >= 15)
            {
                var level = color == Theme.Danger ? Disks.HealthLevel.Bad : color == Theme.Warning ? Disks.HealthLevel.Caution : color == Theme.Muted ? Disks.HealthLevel.Unknown : Disks.HealthLevel.Good;
                InterventionLog.Add("Test de chauffe processeur", level, ((int)(DateTime.Now - _stressStart).TotalMinutes) + " min à 100 % : " + text.Replace(Environment.NewLine, " ").Trim());
            }
        }

        static (Color, string) StressVerdict(List<KeyMetrics> s, bool safetyStop)
        {
            if (s.Count < 15) return (Theme.Muted, "Test trop court pour donner un avis (15 secondes minimum).");
            var temps = s.Where(x => x.CpuTemp.HasValue).Select(x => x.CpuTemp.Value).ToList();
            var clocksStart = s.Skip(3).Take(15).Where(x => x.CpuClock.HasValue).Select(x => x.CpuClock.Value).ToList();
            var clocksEnd = s.Skip(Math.Max(0, s.Count - 30)).Where(x => x.CpuClock.HasValue).Select(x => x.CpuClock.Value).ToList();
            var powers = s.Where(x => x.CpuPower.HasValue).Select(x => x.CpuPower.Value).ToList();

            var sb = new StringBuilder();
            float maxT = temps.Count > 0 ? temps.Max() : float.NaN;
            float endT = temps.Count > 0 ? temps.Skip(Math.Max(0, temps.Count - 30)).Average() : float.NaN;
            double drop = clocksStart.Count > 0 && clocksEnd.Count > 0 && clocksStart.Average() > 0 ? (clocksStart.Average() - clocksEnd.Average()) / clocksStart.Average() * 100 : 0;

            if (temps.Count > 0) sb.Append("Température max ").Append(maxT.ToString("0", Fr)).Append(" °C, ").Append(endT.ToString("0", Fr)).Append(" °C en fin de test. ");
            if (clocksEnd.Count > 0) sb.Append("Fréquence ").Append(clocksStart.Count > 0 ? clocksStart.Average().ToString("0", Fr) + " MHz au début, " : "").Append(clocksEnd.Average().ToString("0", Fr)).Append(" MHz à la fin. ");
            if (powers.Count > 0) sb.Append("Consommation max ").Append(powers.Max().ToString("0", Fr)).Append(" W.");
            sb.AppendLine().AppendLine();

            Color color;
            if (safetyStop)
            {
                color = Theme.Danger;
                sb.Append("Surchauffe : le refroidissement ne suit pas. Dépoussiérer, vérifier que le ventilateur du processeur tourne, refaire la pâte thermique.");
            }
            else if (temps.Count == 0)
            {
                color = Theme.Muted;
                sb.Append("Sans température, impossible de juger le refroidissement. La stabilité, elle, est bonne si le PC n'a pas planté.");
            }
            else if (drop > 12 && maxT >= 90)
            {
                color = Theme.Warning;
                sb.Append("Le processeur baisse sa fréquence de ").Append(drop.ToString("0", Fr)).Append(" % à cause de la chaleur : le refroidissement est insuffisant (poussière, pâte thermique sèche, ventirad sous-dimensionné, flux d'air du boîtier).");
            }
            else if (maxT >= 95)
            {
                color = Theme.Warning;
                sb.Append("Le processeur est à sa limite de température mais garde sa fréquence. C'est voulu sur les Ryzen 7000/9000 et beaucoup de portables ; sur un autre processeur, un meilleur refroidissement lui ferait gagner en vitesse.");
            }
            else if (maxT >= 85)
            {
                color = Theme.Text;
                sb.Append("Refroidissement correct : chaud sous charge maximale, mais stable.");
            }
            else
            {
                color = Theme.Success;
                sb.Append("Très bon refroidissement : le processeur reste frais même à 100 %.");
            }
            return (color, sb.ToString());
        }

        // =====================================================================
        //  Tous les capteurs
        // =====================================================================

        Control _sensorsPage;
        DataGridView _grid;
        int _gridCount = -1;

        Control BuildSensors()
        {
            var page = new ScrollPage();
            _sensorsPage = page;
            var c = new Card("Tous les capteurs", "Valeur actuelle, minimum et maximum depuis l'ouverture de la boîte à outils. Les sondes de la carte mère demandent PawnIO.");
            _grid = Ui.Grid();
            _grid.Columns.Add("hw", "Matériel");
            _grid.Columns.Add("name", "Capteur");
            _grid.Columns.Add("type", "Type");
            _grid.Columns.Add("val", "Valeur");
            _grid.Columns.Add("min", "Min");
            _grid.Columns.Add("max", "Max");
            _grid.Columns[0].FillWeight = 160;
            _grid.Columns[1].FillWeight = 140;
            var copy = new RButton("Copier le tableau");
            copy.Click += (s, e) => CopyGrid();
            c.Controls.Add(Ui.Row(copy));
            c.Controls.Add(_grid);
            page.Add(c);
            return page;
        }

        void UpdateGrid(MonitorSnapshot snap, bool force)
        {
            if (snap == null || _grid == null) return;
            if (force || snap.All.Count != _gridCount)
            {
                _grid.SuspendLayout();
                _grid.Rows.Clear();
                string lastHw = null;
                foreach (var r in snap.All)
                {
                    _grid.Rows.Add(r.Hardware == lastHw ? "" : r.Hardware, r.Name, r.Kind, r.Format(r.Value), r.Format(r.Min), r.Format(r.Max));
                    lastHw = r.Hardware;
                }
                _gridCount = snap.All.Count;
                Ui.Fill(_grid, 2000);
                _grid.ResumeLayout();
                return;
            }
            for (int i = 0; i < snap.All.Count && i < _grid.Rows.Count; i++)
            {
                var r = snap.All[i];
                var row = _grid.Rows[i];
                SetCell(row.Cells[3], r.Format(r.Value));
                SetCell(row.Cells[4], r.Format(r.Min));
                SetCell(row.Cells[5], r.Format(r.Max));
            }
        }

        static void SetCell(DataGridViewCell cell, string v)
        {
            if (!Equals(cell.Value as string, v)) cell.Value = v;
        }

        void CopyGrid()
        {
            var snap = HardwareMonitor.Last;
            if (snap == null) return;
            var sb = new StringBuilder("Matériel\tCapteur\tType\tValeur\tMin\tMax\r\n");
            foreach (var r in snap.All)
                sb.Append(r.Hardware).Append('\t').Append(r.Name).Append('\t').Append(r.Kind).Append('\t').Append(r.Format(r.Value)).Append('\t').Append(r.Format(r.Min)).Append('\t').Append(r.Format(r.Max)).Append("\r\n");
            try { Clipboard.SetText(sb.ToString()); } catch { }
        }
    }
}

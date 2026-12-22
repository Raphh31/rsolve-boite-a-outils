using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.Disks;
using Rsolve.UI;
using RsolvePilotes.Services;

namespace Rsolve.Modules
{
    /// <summary>
    /// Scénarios en un clic : les situations qui reviennent tout le temps (« le PC rame », « PC neuf à préparer »,
    /// « avant de réinstaller »), enchaînées dans le bon ordre avec les outils des autres modules.
    /// Chaque étape peut être décochée ; le résultat de chacune s'affiche en vert / orange / rouge.
    /// </summary>
    public class ScenariosModule : ModuleView
    {
        class Ctx
        {
            public IWin32Window Owner;
            public Action<string> Log;
            public string Folder;               // Avant réinstallation : dossier où tout est rangé
            public List<DiskInfo> Disks;        // PC lent : disques lus une seule fois
            public bool Reboot;
        }

        class Step
        {
            public string Title;
            public string Hint;
            public bool On = true;
            public bool Action;                 // modifie le PC (sinon simple contrôle)
            public bool LogsItself;             // l'outil appelé écrit déjà dans le journal de séance
            public Func<Ctx, Task<Check>> Run;
            public CheckBox Box;
            public Pill State;
            public Label Result;
        }

        class Scenario
        {
            public string Name;
            public string Hint;
            public List<Step> Steps = new List<Step>();
            public Func<Ctx, bool> Prepare;     // questions avant de lancer ; faux = annulé
            public bool PicksSoftware;          // bouton « Choisir les logiciels »
            public Action<Ctx, List<Check>> Finish;
            public Card Card;
            public RButton Go, Stop;
            public RButton Choice;
            public Label Summary;
            public VStack Leads;
        }

        readonly ScrollPage _page = new ScrollPage();
        readonly LogBox _console = Ui.Console();
        readonly List<Scenario> _scenarios = new List<Scenario>();
        readonly ToolTip _tips = Ui.Tips();
        HashSet<string> _pack = new HashSet<string>(SoftwareModule.Pack.Where(p => p.on).Select(p => p.id), StringComparer.OrdinalIgnoreCase);
        bool _busy;

        public override string Title => "Scénarios";
        public override bool WorksInWinPE => false;

        public ScenariosModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Scénarios", Theme.H1));
            _page.Add(Ui.Muted("Les situations de tous les jours en un clic : les bons outils, dans le bon ordre. Décoche une étape pour la passer ; survole-la pour savoir ce qu'elle fait."));

            _scenarios.Add(SlowPc());
            _scenarios.Add(NewPc());
            _scenarios.Add(BeforeReinstall());

            var choices = Ui.Row();
            foreach (var sc in _scenarios)
            {
                var s = sc;
                s.Choice = new RButton(s.Name);
                s.Choice.Click += (o, e) => Show(s);
                choices.Controls.Add(s.Choice);
            }
            _page.Add(choices);

            foreach (var sc in _scenarios)
            {
                sc.Card = BuildCard(sc);
                sc.Card.Visible = false;
                _page.Add(sc.Card);
            }

            var log = new Card("Journal");
            log.Controls.Add(_console);
            _page.Add(log);
            Show(_scenarios[0]);
        }

        void Show(Scenario sc)
        {
            foreach (var s in _scenarios)
            {
                s.Card.Visible = s == sc;
                s.Choice.Primary = s == sc;
            }
        }

        Card BuildCard(Scenario sc)
        {
            var card = new Card(sc.Name, sc.Hint);
            foreach (var st in sc.Steps)
            {
                st.Box = Ui.Check(st.Title, st.On);
                st.Box.Font = st.Action ? Theme.Bold : Theme.Body;
                st.State = new Pill(st.Action ? "Action" : "Contrôle", Theme.Muted, Theme.Surface2);
                st.Result = Ui.Label("", Theme.Small, Theme.Muted, true);
                st.Result.Visible = false;
                st.Result.Margin = new Padding(26, 0, 0, 6);
                if (!string.IsNullOrEmpty(st.Hint)) { _tips.SetToolTip(st.Box, st.Hint); _tips.SetToolTip(st.State, st.Hint); }
                card.Controls.Add(Ui.Row(st.State, st.Box));
                card.Controls.Add(st.Result);
            }
            sc.Go = new RButton("Lancer « " + sc.Name + " »", true);
            sc.Go.Click += async (s, e) => await RunAsync(sc);
            sc.Stop = new RButton("Arrêter après cette étape") { Visible = false };
            sc.Stop.Click += (s, e) => { _stopAsked = true; sc.Stop.Enabled = false; sc.Stop.Text = "Arrêt après l'étape en cours…"; };
            var row = Ui.Row(sc.Go, sc.Stop);
            if (sc.PicksSoftware)
            {
                var pick = new RButton("Choisir les logiciels");
                pick.Click += (s, e) => PickSoftware();
                row.Controls.Add(pick);
            }
            card.Controls.Add(row);
            sc.Summary = Ui.Label("", Theme.H2);
            sc.Summary.Visible = false;
            card.Controls.Add(sc.Summary);
            sc.Leads = new VStack { BackColor = Theme.Surface };
            card.Controls.Add(sc.Leads);
            return card;
        }

        bool _stopAsked;

        void PickSoftware()
        {
            var items = SoftwareModule.Pack.Select(p => (p.name, _pack.Contains(p.id))).ToArray();
            var res = Dialogs.Checklist(FindForm(), "Logiciels à installer", "Installés en silence depuis le dépôt officiel winget (sites des éditeurs).", items);
            if (res == null) return;
            _pack = new HashSet<string>(SoftwareModule.Pack.Where((p, i) => res[i]).Select(p => p.id), StringComparer.OrdinalIgnoreCase);
        }

        void Log(string s) => _console.Line(s);

        static Task<Check> Bg(Func<Check> f) => Task.Run(f);

        /// <summary>Regroupe plusieurs constats en un seul résultat d'étape (le plus grave donne le niveau et le conseil).</summary>
        static Check Merge(string area, IEnumerable<Check> checks)
        {
            var list = checks.Where(c => c != null).ToList();
            if (list.Count == 0) return Check.Of(area, HealthLevel.Unknown, "Information non disponible sur ce PC.");
            var worst = list.OrderByDescending(c => Check.Severity(c.Level)).First();
            return Check.Of(area, worst.Level, string.Join(" ", list.Select(c => c.Text)),
                string.Join(" ", list.Where(c => c.Level == worst.Level && c.Advice.Length > 0).Select(c => c.Advice).Distinct()));
        }

        // =====================================================================
        //  Déroulé
        // =====================================================================

        async Task RunAsync(Scenario sc)
        {
            if (_busy) { DarkMessageBox.Show(FindForm(), "Un scénario est déjà en cours.", "Rsolve"); return; }
            if (!sc.Steps.Any(s => s.Box.Checked)) return;
            var ctx = new Ctx { Owner = FindForm(), Log = Log };
            if (sc.Prepare != null && !sc.Prepare(ctx)) return;

            _busy = true;
            _stopAsked = false;
            sc.Stop.Text = "Arrêter après cette étape";
            sc.Stop.Enabled = sc.Stop.Visible = true;
            foreach (var s in _scenarios) s.Go.Enabled = false;
            _console.Clear();
            sc.Summary.Visible = false;
            Ui.Empty(sc.Leads);
            foreach (var st in sc.Steps)
            {
                st.Result.Visible = false;
                st.State.Set(st.Box.Checked ? "En attente" : "Passée", Theme.Muted, Theme.Surface2);
                st.Box.Enabled = false;
            }

            var results = new List<Check>();
            try
            {
                using (Operations.Begin("Scénario " + sc.Name))
                {
                    foreach (var st in sc.Steps.Where(s => s.Box.Checked))
                    {
                        if (_stopAsked) { st.State.Set("Pas faite", Theme.Muted, Theme.Surface2); continue; }
                        st.State.Set("En cours", Theme.Accent, Pill.SoftOf(Theme.Accent));
                        Log("— " + st.Title);
                        Check c;
                        try { c = await st.Run(ctx); }
                        catch (Exception ex) { c = Check.Of(st.Title, HealthLevel.Caution, "Erreur : " + ex.Message); }
                        c = c ?? Check.Of(st.Title, HealthLevel.Unknown, "Rien à signaler.");
                        c.Area = st.Title;
                        results.Add(c);
                        ShowResult(st, c);
                        Log("  " + Check.LabelOf(c.Level) + " : " + c.Text);
                        if (st.Action && !st.LogsItself)
                            InterventionLog.Add(st.Title, c.Level, c.Text);
                    }
                }
                sc.Finish?.Invoke(ctx, results);
                ShowSummary(sc, results, ctx);
            }
            finally
            {
                _busy = false;
                sc.Stop.Visible = false;
                foreach (var s in _scenarios) s.Go.Enabled = true;
                foreach (var st in sc.Steps) st.Box.Enabled = true;
            }
        }

        void ShowResult(Step st, Check c)
        {
            var color = Ui.LevelColor(c.Level);
            st.State.Set(Check.LabelOf(c.Level), color, Pill.SoftOf(color));
            st.Result.Text = c.Text + (c.Advice.Length > 0 ? "  → " + c.Advice : "");
            st.Result.ForeColor = c.Level == HealthLevel.Good ? Theme.Muted : Theme.Text;
            st.Result.Visible = true;
        }

        void ShowSummary(Scenario sc, List<Check> results, Ctx ctx)
        {
            var todo = results.Where(c => c.Level == HealthLevel.Bad || c.Level == HealthLevel.Caution)
                .OrderByDescending(c => Check.Severity(c.Level)).ToList();
            sc.Summary.Text = _stopAsked ? "Arrêté avant la fin" + (todo.Count > 0 ? " : " + todo.Count + " point(s) à voir" : "") : todo.Count == 0 ? "Terminé : rien à signaler" : "Terminé : " + todo.Count + " point(s) à voir";
            sc.Summary.ForeColor = todo.Any(c => c.Level == HealthLevel.Bad) ? Theme.Danger : todo.Count > 0 ? Theme.Warning : Theme.Success;
            sc.Summary.Visible = true;
            int i = 1;
            foreach (var c in todo.Where(c => c.Advice.Length > 0))
                sc.Leads.Controls.Add(Ui.Label(i++ + ". " + c.Area + " : " + c.Advice, Theme.Body, Theme.Text, true));
            if (ctx.Reboot)
            {
                sc.Leads.Controls.Add(Ui.Label("Redémarre le PC pour finir les installations. Au retour, rouvre la boîte à outils : l'intervention reprend où elle en était.", Theme.Bold, Theme.Warning, true));
                var reboot = new RButton("Redémarrer maintenant");
                reboot.Click += (s, e) =>
                {
                    if (!Dialogs.Confirm(FindForm(), "Redémarrer le PC maintenant ? Enregistre d'abord ce qui est ouvert.", true)) return;
                    Session.SaveNow();
                    Runner.Tool(Runner.Sys("shutdown.exe"), "/r /t 3");
                };
                sc.Leads.Controls.Add(Ui.Row(reboot));
            }
            if (ctx.Folder != null && Directory.Exists(ctx.Folder))
            {
                var open = new RButton("Ouvrir le dossier");
                var folder = ctx.Folder;
                open.Click += (s, e) => Runner.Open(folder);
                sc.Leads.Controls.Add(Ui.Row(open));
            }
        }

        // =====================================================================
        //  PC lent
        // =====================================================================

        Scenario SlowPc()
        {
            var sc = new Scenario
            {
                Name = "PC lent",
                Hint = "Trouve pourquoi le PC rame, dans l'ordre des causes les plus fréquentes, puis fait un nettoyage sans risque. Ne désinstalle rien et ne change aucun réglage : les pistes sont listées à la fin.",
            };
            sc.Steps.Add(new Step
            {
                Title = "Disques : santé et type",
                Hint = "Un disque qui fatigue ou un Windows sur disque dur mécanique : les deux premières causes de lenteur.",
                Run = ctx => Bg(() =>
                {
                    ctx.Disks = DiskScanner.Scan(null);
                    var list = PcChecks.Disks(ctx.Disks);
                    list.Add(PcChecks.SystemDiskType(ctx.Disks));
                    return Merge("", list);
                }),
            });
            sc.Steps.Add(new Step { Title = "Espace libre", Hint = "Moins de 15 % de place libre ralentit Windows et bloque les mises à jour.", Run = ctx => Bg(() => Merge("", PcChecks.FreeSpace())) });
            sc.Steps.Add(new Step { Title = "Mémoire vive", Hint = "Quantité de RAM et part déjà occupée au repos, avec les programmes qui en prennent le plus.", Run = ctx => Bg(() => Merge("", new[] { PcChecks.Memory(), PcChecks.MemoryInUse() })) });
            sc.Steps.Add(new Step { Title = "Processeur au repos", Hint = "Mesure pendant 3 secondes ce qui fait travailler le processeur alors que personne ne s'en sert.", Run = ctx => Bg(PcChecks.ProcessorAtRest) });
            sc.Steps.Add(new Step
            {
                Title = "Températures",
                Hint = "Un PC qui chauffe baisse sa vitesse pour se protéger (poussière, pâte thermique sèche, ventilateur).",
                Run = ctx => Bg(() => PcChecks.Temperatures() ?? Check.Of("", HealthLevel.Unknown, "Températures non lisibles (la température du processeur demande PawnIO, module Performances)."))
            });
            sc.Steps.Add(new Step { Title = "Programmes au démarrage", Hint = "Tout ce qui se lance à l'ouverture de session et rallonge le démarrage.", Run = ctx => Bg(PcChecks.Startup) });
            sc.Steps.Add(new Step { Title = "Antivirus", Hint = "Aucun antivirus, ou deux en même temps (ils se gênent et ralentissent tout).", Run = ctx => Bg(() => Merge("", PcChecks.Antivirus())) });
            sc.Steps.Add(new Step
            {
                Title = "Redémarrage et mises à jour",
                Hint = "Un PC jamais redémarré ou des mises à jour en attente traînent souvent.",
                Run = ctx => Bg(() => Merge("", new[] { PcChecks.Uptime(), PcChecks.RebootPending(), PcChecks.LastUpdate() })),
            });
            sc.Steps.Add(new Step { Title = "Mode d'alimentation", Hint = "Le mode « Économie d'énergie » bride le processeur.", Run = ctx => Bg(PcChecks.PowerPlan) });
            sc.Steps.Add(new Step
            {
                Title = "Nettoyage sans risque",
                Hint = "Fichiers temporaires de plus de 24 h, cache de Windows Update, rapports d'erreurs, miniatures. Ni la corbeille, ni Windows.old.",
                Action = true,
                LogsItself = true,
                Run = ctx => Bg(() =>
                {
                    long freed;
                    using (Operations.Begin("Nettoyage"))
                        freed = CleanupModule.QuickClean(ctx.Log);
                    return Check.Of("", HealthLevel.Good, Fmt.Size(freed, false) + " libérés.");
                }),
            });
            sc.Finish = (ctx, results) =>
            {
                var leads = results.Where(c => c.Level == HealthLevel.Bad || c.Level == HealthLevel.Caution).ToList();
                var worst = leads.Any(c => c.Level == HealthLevel.Bad) ? HealthLevel.Bad : leads.Count > 0 ? HealthLevel.Caution : HealthLevel.Good;
                InterventionLog.Add("Scénario PC lent", worst, leads.Count == 0
                    ? "Diagnostic de lenteur : rien d'anormal trouvé."
                    : "Diagnostic de lenteur, " + leads.Count + " piste(s) : " + string.Join(" ; ", leads.Select(c => c.Area.ToLowerInvariant() + (c.Advice.Length > 0 ? " (" + c.Advice.TrimEnd('.') + ")" : ""))) + ".");
            };
            return sc;
        }

        // =====================================================================
        //  PC neuf à préparer
        // =====================================================================

        Scenario NewPc()
        {
            var sc = new Scenario
            {
                Name = "PC neuf à préparer",
                PicksSoftware = true,
                Hint = "Tout ce qu'on fait sur un PC neuf ou juste réinstallé : point de restauration, applis inutiles retirées, logiciels de base, pilotes, mises à jour, nettoyage. Demande internet ; compte 30 minutes à 1 heure.",
            };
            sc.Steps.Add(new Step
            {
                Title = "Point de restauration",
                Hint = "Pour pouvoir revenir en arrière. Active la protection du système si elle est coupée.",
                Action = true,
                Run = ctx => Bg(() =>
                {
                    var name = "Rsolve - préparation du PC du " + DateTime.Now.ToString("dd/MM/yyyy HH:mm");
                    var r = BackupService.CreateRestorePoint(name, 12);
                    if (!r.Ok && r.Message.IndexOf("désactivée", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        ctx.Log("Protection du système désactivée : activation.");
                        var en = BackupService.EnableSystemProtection();
                        ctx.Log(en.Message);
                        if (en.Ok) r = BackupService.CreateRestorePoint(name, 12);
                    }
                    return Check.Of("", r.Ok ? HealthLevel.Good : HealthLevel.Caution, r.Message + ".");
                }),
            });
            sc.Steps.Add(new Step
            {
                Title = "Applis préinstallées inutiles",
                Hint = "Jeux, réseaux sociaux et applis publicitaires du Microsoft Store (liste du module Logiciels), retirés pour tous les comptes.",
                Action = true,
                Run = async ctx =>
                {
                    int removed = 0;
                    await SoftwareModule.RemoveAppxAsync(SoftwareModule.Bloat.Select(b => b.pattern), l =>
                    {
                        if (l.StartsWith("Retrait : ", StringComparison.Ordinal)) removed++;
                        ctx.Log(l);
                    });
                    return Check.Of("", HealthLevel.Good, removed == 0 ? "Aucune appli inutile trouvée." : removed + " appli(s) retirée(s).");
                },
            });
            sc.Steps.Add(new Step
            {
                Title = "Logiciels de base (winget)",
                Hint = "Navigateur, 7-Zip, VLC, lecteur PDF, Visual C++… depuis les sites des éditeurs. Bouton « Choisir les logiciels » pour changer la liste.",
                Action = true,
                Run = async ctx =>
                {
                    var ids = SoftwareModule.Pack.Where(p => _pack.Contains(p.id)).ToList();
                    if (ids.Count == 0) return Check.Of("", HealthLevel.Unknown, "Aucun logiciel choisi.");
                    var ok = new List<string>();
                    var failed = new List<string>();
                    foreach (var p in ids)
                    {
                        ctx.Log("Installation de " + p.name + "…");
                        var code = await SoftwareModule.WingetInstall(p.id, ctx.Log);
                        if (code == 9009)
                            return Check.Of("", HealthLevel.Caution, "winget n'est pas encore prêt sur ce PC.",
                                "Ouvrir le Microsoft Store, mettre à jour « Programme d'installation d'application », puis relancer cette étape.");
                        // 0x8A150061 : déjà installé ; 0x8A15002B : rien de plus récent
                        if (code == 0 || code == -1978335135 || code == -1978335189) ok.Add(p.name); else failed.Add(p.name);
                    }
                    return failed.Count == 0
                        ? Check.Of("", HealthLevel.Good, "Installés : " + string.Join(", ", ok) + ".")
                        : Check.Of("", HealthLevel.Caution, "Installés : " + (ok.Count > 0 ? string.Join(", ", ok) : "aucun") + ". Échec : " + string.Join(", ", failed) + ".",
                            "Réessayer depuis le module Logiciels (connexion internet, ou installeur occupé par une autre installation).");
                },
            });
            sc.Steps.Add(new Step
            {
                Title = "Pilotes",
                Hint = "Pilotes manquants et mises à jour sûres (Windows Update et Catalogue Microsoft, signés). Sauvegarde des pilotes remplacés avant.",
                Action = true,
                Run = ctx => Bg(() =>
                {
                    var engine = new Engine();
                    var a = engine.Analyse((title, detail) => ctx.Log(title), ctx.Log);
                    var todo = a.Updates.Where(u => u.IsSelected && u.IsSafeForAuto).ToList();
                    if (todo.Count == 0)
                        return a.WuError != null
                            ? Check.Of("", HealthLevel.Caution, "Windows Update ne répond pas : " + a.WuError, "Réparations > Réinitialiser Windows Update, puis module Pilotes.")
                            : Check.Of("", HealthLevel.Good, "Aucun pilote à installer : tout est à jour.");
                    engine.PrepareSafety(todo, (t, d) => ctx.Log(t), ctx.Log, out _);
                    int ok = 0;
                    var failed = new List<string>();
                    foreach (var u in todo)
                    {
                        ctx.Log("Installation : " + u.DisplayName + " " + u.NewVersion);
                        var r = engine.Install(u, st => { });
                        ctx.Log("  " + r.Message);
                        if (r.Success) ok++; else failed.Add(u.DisplayName);
                        if (r.RebootRequired) ctx.Reboot = true;
                    }
                    return failed.Count == 0
                        ? Check.Of("", HealthLevel.Good, ok + " pilote(s) installé(s) ou mis à jour.")
                        : Check.Of("", HealthLevel.Caution, ok + " pilote(s) installé(s), " + failed.Count + " en échec : " + string.Join(", ", failed.Take(3)) + ".", "Module Pilotes pour réessayer ou choisir une autre version.");
                }),
            });
            sc.Steps.Add(new Step
            {
                Title = "Mises à jour Windows",
                Hint = "Mises à jour de sécurité et cumulatives (pas les nouvelles versions de Windows, à faire à part). Le plus long.",
                Action = true,
                Run = ctx => Bg(() =>
                {
                    var r = WindowsUpdates.InstallAll(ctx.Log);
                    if (r.Reboot) ctx.Reboot = true;
                    if (r.Error != null) return Check.Of("", HealthLevel.Caution, "Windows Update : " + r.Error, "Réparations > Réinitialiser Windows Update, puis relancer.");
                    if (r.Found == 0) return Check.Of("", HealthLevel.Good, "Windows est à jour.");
                    return r.Failed == 0
                        ? Check.Of("", HealthLevel.Good, r.Installed + " mise(s) à jour installée(s)" + (r.Reboot ? " (redémarrage nécessaire)." : "."))
                        : Check.Of("", HealthLevel.Caution, r.Installed + " installée(s), " + r.Failed + " en échec.", "Redémarrer puis relancer Windows Update.");
                }),
            });
            sc.Steps.Add(new Step
            {
                Title = "Mise à jour des logiciels (winget)",
                Hint = "Met à jour tous les logiciels connus de winget (navigateurs, lecteurs, outils).",
                Action = true,
                Run = async ctx =>
                {
                    var code = await SoftwareModule.WingetUpgradeAll(ctx.Log);
                    if (code == 9009) return Check.Of("", HealthLevel.Caution, "winget n'est pas encore prêt sur ce PC.", "Mettre à jour « Programme d'installation d'application » dans le Microsoft Store.");
                    return code == 0 || code == -1978335189
                        ? Check.Of("", HealthLevel.Good, "Logiciels à jour.")
                        : Check.Of("", HealthLevel.Caution, "Certaines mises à jour n'ont pas abouti (code " + code + ").", "Module Logiciels > Voir les mises à jour disponibles.");
                },
            });
            sc.Steps.Add(new Step
            {
                Title = "Nettoyage final",
                Hint = "Fichiers d'installation et temporaires laissés par les étapes précédentes.",
                Action = true,
                LogsItself = true,
                Run = ctx => Bg(() =>
                {
                    long freed;
                    using (Operations.Begin("Nettoyage"))
                        freed = CleanupModule.QuickClean(ctx.Log);
                    return Check.Of("", HealthLevel.Good, Fmt.Size(freed, false) + " libérés.");
                }),
            });
            return sc;
        }

        // =====================================================================
        //  Avant réinstallation
        // =====================================================================

        Scenario BeforeReinstall()
        {
            var sc = new Scenario
            {
                Name = "Avant réinstallation",
                Hint = "Tout ce qu'il faut mettre de côté avant d'effacer Windows : données, pilotes, licence, liste des logiciels, imprimantes, BitLocker. Rangé dans un seul dossier sur ton disque de sauvegarde.",
                Prepare = ctx =>
                {
                    var dest = PathPicker.Folder(ctx.Owner, "Disque ou dossier où ranger la sauvegarde (pas le disque qui va être effacé)");
                    if (string.IsNullOrWhiteSpace(dest) || !Directory.Exists(dest)) return false;
                    var sys = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
                    if (string.Equals(Path.GetPathRoot(dest), sys, StringComparison.OrdinalIgnoreCase)
                        && !Dialogs.Confirm(ctx.Owner, "Ce dossier est sur le disque de Windows (" + sys.TrimEnd('\\') + "). Si ce disque est effacé pendant la réinstallation, la sauvegarde sera perdue.\n\nContinuer quand même ?", true))
                        return false;
                    ctx.Folder = Path.Combine(dest, "Avant-reinstallation_" + Env.SafeFileName(Environment.MachineName) + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm"));
                    Directory.CreateDirectory(ctx.Folder);
                    return true;
                },
            };
            sc.Steps.Add(new Step
            {
                Title = "Données des utilisateurs",
                Hint = "Bureau, Documents, Images, Musique, Vidéos, Téléchargements (et OneDrive s'il contient le Bureau), navigateurs, Outlook et Thunderbird, pour tous les comptes. Ferme les navigateurs et Outlook avant.",
                Action = true,
                LogsItself = true,
                Run = async ctx =>
                {
                    var root = BackupJob.FindWindows().FirstOrDefault();
                    if (root == null) return Check.Of("", HealthLevel.Bad, "Aucun Windows trouvé.");
                    var profiles = BackupJob.ProfilesOf(root);
                    var rel = BackupJob.StandardFolders.Where(f => f.On).Select(f => f.RelPath).ToList();
                    var od = BackupJob.RedirectedOneDrives(root, profiles);
                    if (od.Count > 0) { rel.Add(BackupJob.OneDriveRel); ctx.Log("OneDrive contient le Bureau ou les Documents (" + string.Join(", ", od) + ") : copié aussi."); }
                    var job = new BackupJob { Root = root, Profiles = profiles, RelPaths = rel, Browsers = true, Mail = true, Apps = false, Wifi = false, Others = false, Dest = ctx.Folder };
                    using (Operations.Begin("Sauvegarde des données"))
                        if (!await job.RunAsync(ctx.Log)) return Check.Of("", HealthLevel.Bad, "Sauvegarde impossible ou incomplète (voir le journal). NE RIEN EFFACER.");
                    if (job.Missing.Count > 0)
                        return Check.Of("", HealthLevel.Bad, job.Missing.Count + " fichier(s) non copié(s), liste dans « Fichiers NON copiés.txt ».", "Les copier à la main avant d'effacer quoi que ce soit.");
                    if (job.NotCopied.Count > 0)
                        return Check.Of("", HealthLevel.Caution, "Données de " + string.Join(", ", profiles) + " copiées" + (job.Errors > 0 ? " (" + job.Errors + " avertissement(s))" : "") + ".",
                            "Demander au client pour ces dossiers hors des emplacements habituels, non copiés : " + string.Join(", ", job.NotCopied) + " (module Sauvegarde, case « Autres dossiers »).");
                    return Check.Of("", job.Errors == 0 ? HealthLevel.Good : HealthLevel.Caution, "Données de " + string.Join(", ", profiles) + " copiées" + (job.Errors > 0 ? " (" + job.Errors + " avertissement(s) : fichiers ouverts non copiés)." : "."));
                },
            });
            sc.Steps.Add(new Step
            {
                Title = "Pilotes",
                Hint = "Copie de tous les pilotes installés (pnputil) : utile si un pilote ne se retrouve plus après la réinstallation (Wi-Fi, carte réseau).",
                Action = true,
                Run = ctx => Bg(() =>
                {
                    var r = BackupService.ExportAllTo(Path.Combine(ctx.Folder, "Pilotes"));
                    return Check.Of("", r.Ok ? HealthLevel.Good : HealthLevel.Caution, r.Message + ".",
                        r.Ok ? "" : "Après réinstallation : module Pilotes pour les retrouver chez Microsoft.");
                }),
            });
            sc.Steps.Add(new Step { Title = "Licence Windows", Hint = "Clé d'origine gravée dans le BIOS, édition et activation : pour réinstaller la bonne édition.", Action = true, Run = ctx => Bg(() => License(ctx)) });
            sc.Steps.Add(new Step { Title = "Logiciels à réinstaller", Hint = "Liste des logiciels, fichier de réinstallation winget, et logiciels payants dont il faut la clé ou le compte.", Action = true, Run = ctx => Bg(() => Software(ctx)) });
            sc.Steps.Add(new Step { Title = "Imprimantes", Hint = "Nom, pilote et adresse de chaque imprimante, pour les réinstaller à l'identique.", Action = true, Run = ctx => Bg(() => Printers(ctx)) });
            sc.Steps.Add(new Step
            {
                Title = "Réseaux Wi-Fi (mots de passe en clair)",
                Hint = "Décoché par défaut : les mots de passe Wi-Fi sont écrits en clair. Seulement avec l'accord du client.",
                Action = true,
                On = false,
                Run = async ctx =>
                {
                    var dir = Path.Combine(ctx.Folder, "Wi-Fi");
                    Directory.CreateDirectory(dir);
                    await Runner.RunAsync(Runner.Sys("netsh.exe"), "wlan export profile key=clear folder=\"" + dir + "\"", ctx.Log);
                    var n = Directory.GetFiles(dir, "*.xml").Length;
                    return Check.Of("", HealthLevel.Good, n + " réseau(x) Wi-Fi enregistré(s) (à réimporter avec « netsh wlan add profile filename=… »).");
                },
            });
            sc.Steps.Add(new Step
            {
                Title = "BitLocker",
                Hint = "Si le disque de Windows est chiffré, sa clé de récupération est mise de côté dans le dossier (indispensable pour relire l'ancien disque si la réinstallation tourne mal). À supprimer après l'intervention.",
                Action = true,
                Run = ctx => Bg(() => BitLockerKey(ctx)),
            });
            sc.Finish = (ctx, results) =>
            {
                try
                {
                    File.WriteAllText(Path.Combine(ctx.Folder, "LISEZMOI.txt"),
                        "Préparation à la réinstallation, Rsolve, " + DateTime.Now.ToString("dd/MM/yyyy HH:mm") + "\r\n" + PcChecks.PcLine() + "\r\n\r\n"
                        + string.Join("\r\n", results.Select(c => "[" + Check.LabelOf(c.Level) + "] " + c.Area + " : " + c.Text + (c.Advice.Length > 0 ? " → " + c.Advice : "")))
                        + "\r\n\r\nAprès la réinstallation :\r\n"
                        + "- Données : Rsolve Boîte à outils > Sauvegarde > Restaurer (dossier Sauvegarde_…).\r\n"
                        + "- Logiciels : « winget import -i \"Logiciels (winget).json\" » réinstalle ceux qui sont connus de winget.\r\n"
                        + "- Pilotes manquants : Gestionnaire de périphériques > Mettre à jour > Parcourir, dossier Pilotes (ou « pnputil /add-driver Pilotes\\*.inf /subdirs /install »).\r\n"
                        + "- Wi-Fi : « netsh wlan add profile filename=\"fichier.xml\" ».\r\n", new UTF8Encoding(true));
                }
                catch { }
                // On écrit seulement ce qui a vraiment été fait : une étape décochée ou ratée ne doit pas passer pour sauvegardée
                var done = results.Where(c => c.Level == HealthLevel.Good || c.Level == HealthLevel.Caution).Select(c => c.Area.ToLowerInvariant()).Distinct().ToList();
                var failed = results.Where(c => c.Level == HealthLevel.Bad).Select(c => c.Area.ToLowerInvariant()).Distinct().ToList();
                InterventionLog.Add("Avant réinstallation", failed.Count > 0 ? HealthLevel.Bad : HealthLevel.Good,
                    (done.Count > 0 ? "Mis de côté dans " + ctx.Folder + " : " + string.Join(", ", done) + "." : "Rien n'a été mis de côté.")
                    + (failed.Count > 0 ? " À refaire : " + string.Join(", ", failed) + "." : ""));
            };
            return sc;
        }

        /// <summary>Clé d'origine du BIOS (OEM), édition et état d'activation, écrits dans « Licence Windows.txt ».</summary>
        static Check License(Ctx ctx)
        {
            string key = "", edition = "", product = "";
            try { key = Wmi.Str(Wmi.Query("SELECT OA3xOriginalProductKey FROM SoftwareLicensingService").FirstOrDefault(), "OA3xOriginalProductKey"); } catch { }
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    edition = k?.GetValue("EditionID") as string ?? "";
                    product = k?.GetValue("ProductName") as string ?? "";
                }
                // Le registre dit encore « Windows 10 » sur un Windows 11 : WMI donne le vrai nom
                var caption = Wmi.Str(Wmi.Query("SELECT Caption FROM Win32_OperatingSystem").FirstOrDefault(), "Caption").Replace("Microsoft ", "");
                if (caption.Length > 0) product = caption;
            }
            catch { }
            var activated = PcChecks.Activation()?.Level == HealthLevel.Good;
            var text = new StringBuilder();
            text.AppendLine("Licence Windows de " + Environment.MachineName + ", relevée le " + DateTime.Now.ToString("dd/MM/yyyy"));
            text.AppendLine("Édition installée : " + product + " (" + edition + ")");
            text.AppendLine("Activé : " + (activated ? "oui" : "non"));
            text.AppendLine(key.Length > 0 ? "Clé d'origine dans le BIOS : " + key : "Pas de clé dans le BIOS (licence numérique liée au compte Microsoft, ou clé sur une étiquette / dans un mail).");
            text.AppendLine();
            text.AppendLine("Réinstaller la MÊME édition : l'activation revient toute seule une fois connecté à internet.");
            File.WriteAllText(Path.Combine(ctx.Folder, "Licence Windows.txt"), text.ToString(), new UTF8Encoding(true));
            // La clé complète reste dans le fichier ; le journal n'en montre que la fin
            var shown = key.Length >= 5 ? "…-" + key.Substring(key.Length - 5) : "";
            return key.Length > 0
                ? Check.Of("", HealthLevel.Good, "Clé d'origine trouvée dans le BIOS (" + shown + "), édition " + edition + (activated ? ", activé." : ", NON activé."))
                : Check.Of("", activated ? HealthLevel.Good : HealthLevel.Caution, "Pas de clé dans le BIOS. Édition " + edition + (activated ? ", activé (licence numérique probable)." : ", NON activé."),
                    activated ? "Vérifier que le client connaît son compte Microsoft : la licence numérique y est souvent liée." : "Retrouver la clé du client avant d'effacer (étiquette, mail d'achat, compte Microsoft).");
        }

        /// <summary>Logiciels payants ou à compte : il faudra la clé, le mot de passe ou l'installeur du client.</summary>
        static readonly string[] NeedsLicense =
        {
            "office", "microsoft 365", "visio", "project professional", "adobe acrobat pro", "acrobat standard", "photoshop", "illustrator", "premiere", "lightroom", "creative cloud",
            "autocad", "solidworks", "sketchup", "norton", "mcafee", "kaspersky", "bitdefender", "eset", "avast premium", "avg internet security", "malwarebytes premium",
            "ebp", "ciel", "sage", "quickbooks", "antidote", "dragon", "parallels", "vmware workstation", "winrar", "teamviewer", "camtasia", "nero", "cyberlink", "abbyy",
        };

        static Check Software(Ctx ctx)
        {
            var apps = BackupJob.InstalledApps();
            File.WriteAllText(Path.Combine(ctx.Folder, "Logiciels installés.txt"), BackupJob.InstalledAppsText(), new UTF8Encoding(true));
            var paid = apps.Where(a => NeedsLicense.Any(w => a.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)
                                       && a.IndexOf("Reader", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            var check = new StringBuilder();
            check.AppendLine("À voir avec le client AVANT d'effacer :");
            check.AppendLine("- Mot de passe du compte Microsoft (et code PIN) ; comptes Google, Apple, banque si besoin.");
            check.AppendLine("- Mots de passe enregistrés dans le navigateur : synchronisés avec un compte, ou à exporter.");
            check.AppendLine("- Licences des logiciels payants (clé, compte ou facture) :");
            foreach (var p in paid) check.AppendLine("    • " + p);
            if (paid.Count == 0) check.AppendLine("    (aucun logiciel payant connu repéré)");
            check.AppendLine("- Imprimantes, scanners et périphériques particuliers (voir Imprimantes.txt).");
            File.WriteAllText(Path.Combine(ctx.Folder, "À vérifier avec le client.txt"), check.ToString(), new UTF8Encoding(true));

            // Fichier de réinstallation winget (s'il est présent) : « winget import -i fichier.json » après la réinstallation
            var json = Path.Combine(ctx.Folder, "Logiciels (winget).json");
            Runner.Capture(Runner.Sys("cmd.exe"), "/c winget export -o \"" + json + "\" --accept-source-agreements --disable-interactivity", 300000);
            var withWinget = File.Exists(json);
            return Check.Of("", paid.Count > 0 ? HealthLevel.Caution : HealthLevel.Good,
                apps.Count + " logiciel(s) listé(s)" + (withWinget ? ", fichier de réinstallation winget créé." : " (winget absent : pas de fichier de réinstallation)."),
                paid.Count > 0 ? "Demander au client les licences de : " + string.Join(", ", paid.Take(6).Select(p => Regex.Replace(p, @"\s+\(.*\)$", ""))) + (paid.Count > 6 ? "…" : "") + "." : "");
        }

        static Check Printers(Ctx ctx)
        {
            var skip = new[] { "Microsoft Print to PDF", "Microsoft XPS Document Writer", "OneNote", "Fax", "Send To OneNote" };
            var list = new List<string>();
            foreach (var p in Wmi.Query("SELECT Name, DriverName, PortName, Default, Network FROM Win32_Printer"))
            {
                var name = Wmi.Str(p, "Name");
                if (skip.Any(s => name.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                list.Add(name + (Wmi.Str(p, "Default") == "True" ? " (par défaut)" : "") + "\r\n    Pilote : " + Wmi.Str(p, "DriverName") + "\r\n    Port : " + Wmi.Str(p, "PortName"));
            }
            if (list.Count == 0) return Check.Of("", HealthLevel.Good, "Aucune imprimante installée.");
            File.WriteAllText(Path.Combine(ctx.Folder, "Imprimantes.txt"), "Imprimantes de " + Environment.MachineName + "\r\n\r\n" + string.Join("\r\n\r\n", list) + "\r\n", new UTF8Encoding(true));
            return Check.Of("", HealthLevel.Good, list.Count + " imprimante(s) notée(s) dans Imprimantes.txt.");
        }

        /// <summary>Si le disque de Windows est chiffré : sa clé de récupération (48 chiffres) dans « BitLocker.txt ».</summary>
        static Check BitLockerKey(Ctx ctx)
        {
            var sys = (Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\").Substring(0, 2);
            var v = Wmi.Query("SELECT ProtectionStatus, ConversionStatus FROM Win32_EncryptableVolume WHERE DriveLetter='" + sys + "'", @"root\CIMV2\Security\MicrosoftVolumeEncryption").FirstOrDefault();
            var encrypted = v != null && ((Wmi.Long(v, "ConversionStatus") ?? 0) != 0 || (Wmi.Long(v, "ProtectionStatus") ?? 0) != 0);
            if (!encrypted) return Check.Of("", HealthLevel.Good, sys + " n'est pas chiffré avec BitLocker.");
            var output = Runner.Capture(Runner.Sys("manage-bde.exe"), "-protectors -get " + sys + " -Type RecoveryPassword", 30000);
            var keys = Regex.Matches(output, @"\b\d{6}(?:-\d{6}){7}\b").Cast<Match>().Select(m => m.Value).Distinct().ToList();
            if (keys.Count == 0)
                return Check.Of("", HealthLevel.Caution, sys + " est chiffré mais sans clé de récupération lisible ici.",
                    "Retrouver la clé sur le compte Microsoft du client (aka.ms/myrecoverykey) AVANT d'effacer ou de toucher au BIOS.");
            File.WriteAllText(Path.Combine(ctx.Folder, "BitLocker.txt"),
                "Clé(s) de récupération BitLocker de " + sys + " (" + Environment.MachineName + "), relevée(s) le " + DateTime.Now.ToString("dd/MM/yyyy") + " :\r\n\r\n"
                + string.Join("\r\n", keys) + "\r\n\r\nÀ garder en lieu sûr, puis à supprimer une fois la réinstallation finie.\r\n", new UTF8Encoding(true));
            return Check.Of("", HealthLevel.Good, sys + " est chiffré : clé de récupération enregistrée dans BitLocker.txt (à supprimer après l'intervention).");
        }
    }
}

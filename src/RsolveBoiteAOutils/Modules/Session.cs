using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Rsolve.Core;

namespace Rsolve.Modules
{
    /// <summary>
    /// Ce qui est partagé entre les modules pendant la séance : nom du client, notes, premier et dernier bilan.
    /// Le Bilan, les scénarios et la Fin d'intervention lisent et écrivent ici, pour un seul rapport cohérent.
    /// La séance est enregistrée au fil de l'eau : après un redémarrage du PC (mises à jour, pilotes, réparation) ou
    /// une coupure, on reprend où on en était. La Fin d'intervention la referme.
    /// </summary>
    public static class Session
    {
        static readonly object Lock = new object();
        static string _client;
        static string _notes = "";
        static DateTime _started = DateTime.Now;
        static Timer _save;
        static bool _restoring;

        /// <summary>Une séance plus vieille que ça ne se reprend pas : c'est un nouveau passage.</summary>
        static readonly TimeSpan MaxAge = TimeSpan.FromDays(3);

        /// <summary>Heure de la séance reprise au lancement (null si c'est une nouvelle séance).</summary>
        public static DateTime? ResumedFrom { get; private set; }

        /// <summary>Nom du client (repris de la fiche du PC s'il est déjà venu).</summary>
        public static string Client
        {
            get
            {
                if (_client == null)
                {
                    try { _client = ClientFiles.ClientName(ClientFiles.Current); } catch { _client = ""; }
                }
                return _client;
            }
            set { if (value != _client) { _client = value ?? ""; Notify(); } }
        }

        /// <summary>Ce qui a été fait et les conseils, une ligne par point (saisis dans le Bilan ou la Fin d'intervention).</summary>
        public static string Notes
        {
            get => _notes;
            set { if (value != _notes) { _notes = value ?? ""; Notify(); } }
        }

        /// <summary>Premier bilan de la séance : l'état du PC à l'arrivée.</summary>
        public static List<Check> FirstChecks { get; private set; }

        /// <summary>Dernier bilan : l'état du PC au moment du rapport.</summary>
        public static List<Check> LastChecks { get; private set; }

        public static DateTime? LastCheckTime { get; private set; }

        public static DateTime Started => _started;

        public static string PcLine = "";

        public static void SetChecks(List<Check> checks, string pcLine)
        {
            if (FirstChecks == null) FirstChecks = checks;
            LastChecks = checks;
            LastCheckTime = DateTime.Now;
            if (!string.IsNullOrEmpty(pcLine)) PcLine = pcLine;
            Notify();
        }

        /// <summary>Prévient les écrans ouverts (Bilan, Fin d'intervention) qu'un champ a changé.</summary>
        public static event Action Changed;

        static void Notify()
        {
            Changed?.Invoke();
            SaveSoon();
        }

        // ---------- Reprise après un redémarrage ----------

        static string FilePath => Path.Combine(Env.DataDir("Config"), "seance_" + ClientFiles.Current.Id + ".txt");

        /// <summary>Au lancement (hors du fil de l'interface) : reprend la séance de ce PC si elle est récente.</summary>
        public static bool TryResume()
        {
            lock (Lock)
            {
                try
                {
                    var file = FilePath;
                    if (File.Exists(file))
                    {
                        var d = SessionData.Read(File.ReadAllText(file, Encoding.UTF8));
                        if (d == null || DateTime.Now - d.Saved > MaxAge || d.Saved > DateTime.Now.AddDays(1)) File.Delete(file);
                        else if (!d.IsEmpty)
                        {
                            _restoring = true;
                            _started = d.Started;
                            if (d.Client != null) _client = d.Client;
                            _notes = d.Notes ?? "";
                            PcLine = d.PcLine ?? "";
                            FirstChecks = d.First;
                            LastChecks = d.Last;
                            LastCheckTime = d.CheckTime;
                            InterventionLog.Restore(d.Log.Select(l => new InterventionLog.Entry { Time = l.Time, Area = l.Area, Level = l.Level, Text = l.Text }));
                            ClientFiles.ResumeReport(d.Report, d.ReportLine);
                            ResumedFrom = d.Saved;
                        }
                    }
                }
                catch { }
                finally { _restoring = false; }
            }
            InterventionLog.Changed += SaveSoon;
            if (ResumedFrom.HasValue) Changed?.Invoke();
            return ResumedFrom.HasValue;
        }

        /// <summary>Oublie tout et repart de zéro (autre client, ou intervention terminée).</summary>
        public static void Reset(bool keepClient)
        {
            lock (Lock)
            {
                _save?.Dispose();
                _save = null;
                try { File.Delete(FilePath); } catch { }
            }
            _restoring = true;
            _started = DateTime.Now;
            ResumedFrom = null;
            if (!keepClient) _client = null;
            _notes = "";
            FirstChecks = null;
            LastChecks = null;
            LastCheckTime = null;
            InterventionLog.Clear();
            ClientFiles.ResumeReport(null, null);
            _restoring = false;
            Changed?.Invoke();
        }

        /// <summary>L'intervention est finie : la prochaine ouverture sera une nouvelle séance (celle-ci reste à l'écran).</summary>
        public static void Close()
        {
            lock (Lock)
            {
                _save?.Dispose();
                _save = null;
                try { File.Delete(FilePath); } catch { }
            }
        }

        /// <summary>Enregistre deux secondes après le dernier changement (pas à chaque lettre tapée).</summary>
        static void SaveSoon()
        {
            if (_restoring) return;
            lock (Lock)
            {
                if (_save == null) _save = new Timer(_ => SaveNow(), null, 2000, Timeout.Infinite);
                else _save.Change(2000, Timeout.Infinite);
            }
        }

        public static void SaveNow()
        {
            lock (Lock)
            {
                try
                {
                    var d = new SessionData
                    {
                        Started = _started, Saved = DateTime.Now, Client = _client, Notes = _notes, PcLine = PcLine, CheckTime = LastCheckTime,
                        First = FirstChecks, Last = LastChecks, Report = ClientFiles.SessionReport, ReportLine = ClientFiles.SessionReportLine,
                        Log = InterventionLog.All().Select(e => new SessionData.LogLine { Time = e.Time, Area = e.Area, Level = e.Level, Text = e.Text }).ToList(),
                    };
                    if (d.IsEmpty) return;
                    // Écrit à côté puis remplace : une coupure de courant ne laisse pas un fichier à moitié écrit
                    var file = FilePath;
                    File.WriteAllText(file + ".tmp", d.Write(), new UTF8Encoding(false));
                    if (File.Exists(file)) File.Replace(file + ".tmp", file, null); else File.Move(file + ".tmp", file);
                }
                catch { }
            }
        }
    }
}

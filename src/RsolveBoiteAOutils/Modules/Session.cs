using System;
using System.Collections.Generic;
using Rsolve.Core;

namespace Rsolve.Modules
{
    /// <summary>
    /// Ce qui est partagé entre les modules pendant la séance : nom du client, notes, premier et dernier bilan.
    /// Le Bilan, les scénarios et la Fin d'intervention lisent et écrivent ici, pour un seul rapport cohérent.
    /// </summary>
    public static class Session
    {
        static string _client;
        static string _notes = "";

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
            set { if (value != _client) { _client = value ?? ""; Changed?.Invoke(); } }
        }

        /// <summary>Ce qui a été fait et les conseils, une ligne par point (saisis dans le Bilan ou la Fin d'intervention).</summary>
        public static string Notes
        {
            get => _notes;
            set { if (value != _notes) { _notes = value ?? ""; Changed?.Invoke(); } }
        }

        /// <summary>Premier bilan de la séance : l'état du PC à l'arrivée.</summary>
        public static List<Check> FirstChecks { get; private set; }

        /// <summary>Dernier bilan : l'état du PC au moment du rapport.</summary>
        public static List<Check> LastChecks { get; private set; }

        public static DateTime? LastCheckTime { get; private set; }

        public static string PcLine = "";

        public static void SetChecks(List<Check> checks, string pcLine)
        {
            if (FirstChecks == null) FirstChecks = checks;
            LastChecks = checks;
            LastCheckTime = DateTime.Now;
            if (!string.IsNullOrEmpty(pcLine)) PcLine = pcLine;
            Changed?.Invoke();
        }

        /// <summary>Prévient les écrans ouverts (Bilan, Fin d'intervention) qu'un champ a changé.</summary>
        public static event Action Changed;
    }
}

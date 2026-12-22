using System;
using System.Collections.Generic;
using Rsolve.Disks;

namespace Rsolve.Core
{
    /// <summary>
    /// Ce qui a été testé et fait pendant la séance (tests de surface, de vitesse, de chauffe, benchmark,
    /// pilotes installés, nettoyage, réparations…). Repris automatiquement dans le rapport d'intervention.
    /// </summary>
    public static class InterventionLog
    {
        public class Entry
        {
            public DateTime Time;
            public string Area = "";
            public string Text = "";
            public HealthLevel Level = HealthLevel.Unknown;
        }

        static readonly List<Entry> Items = new List<Entry>();

        public static event Action Changed;

        public static void Add(string area, HealthLevel level, string text)
        {
            lock (Items) Items.Add(new Entry { Time = DateTime.Now, Area = area, Level = level, Text = text });
            try { Changed?.Invoke(); } catch { }
        }

        public static List<Entry> All()
        {
            lock (Items) return new List<Entry>(Items);
        }

        /// <summary>Remet les lignes d'une séance reprise après un redémarrage.</summary>
        public static void Restore(IEnumerable<Entry> entries)
        {
            lock (Items) Items.InsertRange(0, entries);
            try { Changed?.Invoke(); } catch { }
        }

        public static void Clear()
        {
            lock (Items) Items.Clear();
            try { Changed?.Invoke(); } catch { }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Rsolve.Disks;

namespace Rsolve.Core
{
    /// <summary>
    /// Contenu d'une séance (client, notes, bilans, journal) et sa forme écrite, une information par ligne.
    /// Sans accès à Windows ni au disque : testé dans tests/Logique.
    /// </summary>
    public class SessionData
    {
        public class LogLine
        {
            public DateTime Time;
            public HealthLevel Level;
            public string Area = "", Text = "";
        }

        public DateTime Started, Saved;
        public string Client;
        public string Notes = "";
        public string PcLine = "";
        public DateTime? CheckTime;
        public List<Check> First, Last;
        public List<LogLine> Log = new List<LogLine>();
        /// <summary>Rapport déjà créé pendant la séance : le suivant le remplace (un seul passage dans l'historique).</summary>
        public string Report, ReportLine;

        const string Stamp = "yyyy-MM-dd HH:mm:ss";

        /// <summary>Rien d'utile à reprendre (ni notes, ni opération, ni client).</summary>
        public bool IsEmpty => string.IsNullOrWhiteSpace(Notes) && Log.Count == 0;

        public string Write()
        {
            var sb = new StringBuilder();
            void Line(string key, params string[] v) => sb.Append(key).Append('\t').Append(string.Join("\t", v.Select(Escape))).Append('\n');
            Line("version", "1");
            Line("debut", Started.ToString(Stamp, CultureInfo.InvariantCulture));
            Line("enregistre", Saved.ToString(Stamp, CultureInfo.InvariantCulture));
            if (Client != null) Line("client", Client);
            Line("notes", Notes ?? "");
            Line("pc", PcLine ?? "");
            if (CheckTime.HasValue) Line("bilan", CheckTime.Value.ToString(Stamp, CultureInfo.InvariantCulture));
            if (Report != null) Line("rapport", Report, ReportLine ?? "");
            foreach (var c in First ?? new List<Check>()) Line("avant", c.Level.ToString(), c.Area, c.Text, c.Advice);
            foreach (var c in Last ?? new List<Check>()) Line("apres", c.Level.ToString(), c.Area, c.Text, c.Advice);
            foreach (var l in Log) Line("fait", l.Time.ToString(Stamp, CultureInfo.InvariantCulture), l.Level.ToString(), l.Area, l.Text);
            return sb.ToString();
        }

        /// <summary>Relit une séance ; null si le fichier n'en est pas une. Une ligne abîmée est ignorée.</summary>
        public static SessionData Read(string text)
        {
            var d = new SessionData();
            var ok = false;
            foreach (var raw in (text ?? "").Split('\n'))
            {
                var p = raw.TrimEnd('\r').Split('\t').Select(Unescape).ToArray();
                try
                {
                    switch (p[0])
                    {
                        case "version": ok = p[1] == "1"; break;
                        case "debut": d.Started = Date(p[1]); break;
                        case "enregistre": d.Saved = Date(p[1]); break;
                        case "client": d.Client = p[1]; break;
                        case "notes": d.Notes = p[1]; break;
                        case "pc": d.PcLine = p[1]; break;
                        case "bilan": d.CheckTime = Date(p[1]); break;
                        case "rapport": d.Report = p[1]; d.ReportLine = p[2]; break;
                        case "avant": (d.First = d.First ?? new List<Check>()).Add(Check.Of(p[2], Level(p[1]), p[3], p[4])); break;
                        case "apres": (d.Last = d.Last ?? new List<Check>()).Add(Check.Of(p[2], Level(p[1]), p[3], p[4])); break;
                        case "fait": d.Log.Add(new LogLine { Time = Date(p[1]), Level = Level(p[2]), Area = p[3], Text = p[4] }); break;
                    }
                }
                catch (Exception ex) when (ex is IndexOutOfRangeException || ex is FormatException || ex is ArgumentException) { }
            }
            return ok ? d : null;
        }

        static DateTime Date(string s) => DateTime.ParseExact(s, Stamp, CultureInfo.InvariantCulture);
        static HealthLevel Level(string s) => (HealthLevel)Enum.Parse(typeof(HealthLevel), s);

        static string Escape(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "").Replace("\n", "\\n");

        static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var b = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] != '\\' || i + 1 >= s.Length) { b.Append(s[i]); continue; }
                i++;
                b.Append(s[i] == 't' ? '\t' : s[i] == 'n' ? '\n' : s[i]);
            }
            return b.ToString();
        }
    }
}

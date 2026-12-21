using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using Rsolve.Core;
using Rsolve.Disks;

namespace Rsolve.Modules
{
    /// <summary>
    /// Rapport d'intervention à donner au client : état du PC, ce qui a été fait, ce qui s'est amélioré,
    /// conseils. Rangé dans la fiche du PC sur la clé (un dossier par numéro de série).
    /// </summary>
    public static class InterventionReport
    {
        static string E(string s) => WebUtility.HtmlEncode(s ?? "");

        static string Css(HealthLevel l)
            => l == HealthLevel.Good ? "good" : l == HealthLevel.Caution ? "caution" : l == HealthLevel.Bad ? "bad" : "info";

        /// <summary>Résumé d'une ligne pour l'historique du PC.</summary>
        public static string Summary()
        {
            var parts = new List<string>();
            if (Session.LastChecks != null) parts.Add(Check.Headline(Session.LastChecks));
            var done = InterventionLog.All();
            if (done.Count > 0) parts.Add(done.Count + " opération(s) : " + string.Join(", ", done.Select(e => e.Area).Distinct().Take(5)));
            var notes = NoteLines();
            if (notes.Count > 0) parts.Add(notes[0]);
            return parts.Count > 0 ? string.Join(" · ", parts) : "Passage sans bilan ni opération";
        }

        static List<string> NoteLines()
            => (Session.Notes ?? "").Split('\n').Select(l => l.Trim().TrimStart('-', '•', '*').Trim()).Where(l => l.Length > 0).ToList();

        /// <summary>« · de 14:05 à 15:40 » si la séance tient dans la journée (sinon, une durée n'a pas de sens).</summary>
        static string Duration()
        {
            var start = Session.Started;
            return start.Date == DateTime.Today && (DateTime.Now - start).TotalMinutes >= 5 ? ", de " + start.ToString("HH:mm") + " à " + DateTime.Now.ToString("HH:mm") : "";
        }

        public static string Build()
        {
            var pc = ClientFiles.Current;
            var client = (Session.Client ?? "").Trim();
            var logo = ReportStyle.LogoTags();

            var sb = new StringBuilder();
            sb.Append(@"<!DOCTYPE html><html lang=""fr""><head><meta charset=""utf-8""><title>Rapport d'intervention</title><style>
body{font-family:'Segoe UI',Inter,Arial,sans-serif;color:#0F2A44;background:#fff;margin:0;padding:40px}
.wrap{max-width:860px;margin:0 auto} header{display:flex;justify-content:space-between;align-items:flex-end;border-bottom:2px solid #14B8A6;padding-bottom:14px;margin-bottom:22px}
header img{height:44px} h1{font-size:22px;margin:0 0 4px} .sub{color:#5B7189;font-size:13px}
h2{font-size:16px;margin:26px 0 10px} table{width:100%;border-collapse:collapse;font-size:13.5px}
td{padding:8px 10px;border-bottom:1px solid #E8EEF3;vertical-align:top} td.s{width:110px}
.b{display:inline-block;padding:2px 10px;border-radius:10px;font-size:12px;font-weight:600}
.good{background:#D5F5EF;color:#085041}.caution{background:#FFF3D6;color:#7A5200}.bad{background:#FDE2E2;color:#8A1F1F}.info{background:#E8EEF3;color:#0F2A44}
ul{margin:0;padding-left:20px;font-size:14px;line-height:1.7} footer{margin-top:40px;color:#8CA3BA;font-size:12px;text-align:center}
.arrow{color:#14B8A6;font-weight:600;padding:0 6px}
@media print{body{padding:0}}
").Append(ReportStyle.DarkScreenCss).Append(@"</style></head><body><div class=""wrap"">");
            sb.Append("<header><div><h1>Rapport d'intervention</h1><div class=\"sub\">")
              .Append(client.Length > 0 ? "Client : " + E(client) + " · " : "")
              .Append(DateTime.Now.ToString("dd/MM/yyyy")).Append(Duration()).Append("</div></div>");
            if (logo.Length > 0) sb.Append(logo);
            sb.Append("</header>");
            sb.Append("<div class=\"sub\">").Append(E(Session.PcLine.Length > 0 ? Session.PcLine : PcChecks.PcLine())).Append("</div>");
            if (pc.Serial.Length > 0) sb.Append("<div class=\"sub\">Numéro de série : ").Append(E(pc.Serial)).Append("</div>");

            var notes = NoteLines();
            if (notes.Count > 0)
            {
                sb.Append("<h2>Ce qui a été fait</h2><ul>");
                foreach (var n in notes) sb.Append("<li>").Append(E(n)).Append("</li>");
                sb.Append("</ul>");
            }

            var better = Check.Improvements(Session.FirstChecks, Session.LastChecks);
            if (better.Count > 0 && !ReferenceEquals(Session.FirstChecks, Session.LastChecks))
            {
                sb.Append("<h2>Ce qui s'est amélioré</h2><table>");
                foreach (var (area, before, after) in better)
                    sb.Append("<tr><td class=\"s\"><span class=\"b good\">Mieux</span></td><td><b>").Append(E(area)).Append("</b><br><span class=\"sub\">Avant : ")
                      .Append(E(before)).Append("</span><br>Après : ").Append(E(after)).Append("</td></tr>");
                sb.Append("</table>");
            }

            var done = InterventionLog.All();
            if (done.Count > 0)
            {
                sb.Append("<h2>Tests et opérations réalisés</h2><table>");
                foreach (var e in done)
                {
                    var lbl = e.Level == HealthLevel.Good ? "OK" : e.Level == HealthLevel.Caution ? "À noter" : e.Level == HealthLevel.Bad ? "Problème" : "Info";
                    sb.Append("<tr><td class=\"s\"><span class=\"b ").Append(Css(e.Level)).Append("\">").Append(lbl).Append("</span></td><td><b>").Append(E(e.Area))
                      .Append("</b> <span class=\"sub\">").Append(e.Time.ToString("HH:mm")).Append("</span><br>").Append(E(e.Text)).Append("</td></tr>");
                }
                sb.Append("</table>");
            }

            var checks = Session.LastChecks;
            if (checks != null && checks.Count > 0)
            {
                sb.Append("<h2>État du PC").Append(Session.LastCheckTime.HasValue ? " (" + Session.LastCheckTime.Value.ToString("HH:mm") + ")" : "").Append("</h2><table>");
                foreach (var c in checks.OrderByDescending(x => Check.Severity(x.Level)))
                {
                    sb.Append("<tr><td class=\"s\"><span class=\"b ").Append(Css(c.Level)).Append("\">").Append(Check.LabelOf(c.Level)).Append("</span></td><td><b>").Append(E(c.Area))
                      .Append("</b><br>").Append(E(c.Text)).Append(Check.ClientAdvice(c).Length == 0 ? "" : "<br><span class=\"sub\">" + E(Check.ClientAdvice(c)) + "</span>").Append("</td></tr>");
                }
                sb.Append("</table>");
            }

            var past = ClientFiles.History(pc).Where(v => v.Report != ClientFiles.SessionReport).ToList();
            if (past.Count > 0)
            {
                sb.Append("<h2>Passages précédents</h2><table>");
                foreach (var v in past.Take(5))
                    sb.Append("<tr><td class=\"s\">").Append(v.When.ToString("dd/MM/yyyy")).Append("</td><td>").Append(E(v.Summary)).Append("</td></tr>");
                sb.Append("</table>");
            }
            var contact = ReportSettings.ContactLine();
            sb.Append("<footer>").Append(contact.Length > 0 ? E(contact) + "<br>" : "").Append("Rsolve · Votre informatique, résolue</footer></div></body></html>");
            return sb.ToString();
        }

        /// <summary>Crée le rapport, le range dans la fiche du PC et retourne son chemin.</summary>
        public static string Save()
        {
            var html = Build();
            var path = ClientFiles.SaveReport(ClientFiles.Current, Session.Client, html, Summary());
            if (DiskScanner.Last != null) ClientFiles.SaveDisks(ClientFiles.Current, DiskScanner.Last);
            return path;
        }
    }
}

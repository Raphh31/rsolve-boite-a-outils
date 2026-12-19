using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using Rsolve.Core;

namespace Rsolve.Disks
{
    /// <summary>Rapport HTML de l'état des disques, à garder ou à montrer au client.</summary>
    public static class DiskReport
    {
        static string E(string s) => WebUtility.HtmlEncode(s ?? "");

        public static string Export(List<DiskInfo> disks)
        {
            var dir = Env.DataDir("Rapports");
            var file = Path.Combine(dir, "Disques_" + Env.SafeFileName(Environment.MachineName) + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + ".html");
            var sb = new StringBuilder();
            sb.Append(@"<!DOCTYPE html><html lang=""fr""><head><meta charset=""utf-8""><title>Santé des disques - ")
              .Append(E(Environment.MachineName)).Append(@"</title><style>
body{font-family:'Segoe UI',Inter,Arial,sans-serif;background:#F4F7FA;color:#0F2A44;margin:0;padding:32px}
.wrap{max-width:980px;margin:0 auto} h1{font-size:22px;margin:0} .sub{color:#5B7189;font-size:13px}
h2{font-size:17px;margin:0 0 4px} .card{background:#fff;border:1px solid #DCE4EC;border-radius:10px;padding:16px 18px;margin:16px 0}
.top{display:flex;justify-content:space-between;align-items:center;gap:16px}
.score{font-size:34px;font-weight:600} .b{display:inline-block;padding:2px 10px;border-radius:10px;font-size:12px;font-weight:600}
.good{background:#D5F5EF;color:#085041}.caution{background:#FFF3D6;color:#7A5200}.bad{background:#FDE2E2;color:#8A1F1F}.unk{background:#E8EEF3;color:#0F2A44}
.grid{display:grid;grid-template-columns:repeat(4,1fr);gap:10px;margin:12px 0}
.m{background:#F4F7FA;border-radius:8px;padding:8px 10px}.m span{display:block;color:#5B7189;font-size:12px}.m b{font-size:15px}
ul{margin:6px 0 0 18px;padding:0;font-size:13.5px} table{width:100%;border-collapse:collapse;font-size:12px;margin-top:10px}
th{background:#0F2A44;color:#fff;text-align:left;padding:6px} td{padding:5px 6px;border-bottom:1px solid #EEF2F6}
tr.alert td{background:#FFF3D6} footer{color:#8CA3BA;font-size:12px;text-align:center;margin-top:28px}
").Append(ReportStyle.DarkScreenCss).Append(@"</style></head><body><div class=""wrap"">");
            sb.Append("<h1>Santé des disques : ").Append(E(Environment.MachineName)).Append("</h1>")
              .Append("<div class=\"sub\">Rapport Rsolve Boîte à outils du ").Append(DateTime.Now.ToString("dd/MM/yyyy à HH:mm")).Append("</div>");

            foreach (var d in disks)
            {
                var cls = d.Level == HealthLevel.Good ? "good" : d.Level == HealthLevel.Caution ? "caution" : d.Level == HealthLevel.Bad ? "bad" : "unk";
                sb.Append("<div class=\"card\"><div class=\"top\"><div><h2>").Append(E(d.Title)).Append("</h2><div class=\"sub\">")
                  .Append(E(d.SubTitle)).Append(" · n° de série ").Append(E(d.Serial)).Append(" · firmware ").Append(E(d.Firmware))
                  .Append("</div></div><div style=\"text-align:right\"><div class=\"score\">")
                  .Append(d.Level == HealthLevel.Unknown ? "?" : d.Health + " %").Append("</div><span class=\"b ").Append(cls).Append("\">")
                  .Append(E(d.LevelText)).Append("</span></div></div>");

                sb.Append("<div class=\"grid\">");
                Metric(sb, "Température", d.TemperatureC.HasValue ? d.TemperatureC + " °C" : "?");
                Metric(sb, "Utilisation", d.PowerOnHours.HasValue ? Fmt.Hours(d.PowerOnHours.Value) : "?");
                Metric(sb, "Données écrites", d.BytesWritten.HasValue ? Fmt.Size(d.BytesWritten.Value) : "?");
                Metric(sb, d.IsSsd ? "Durée de vie restante" : "Secteurs réalloués",
                    d.IsSsd ? (d.LifeLeft.HasValue ? d.LifeLeft + " %" : "?") : (d.Reallocated.HasValue ? Fmt.Num(d.Reallocated.Value) : "?"));
                sb.Append("</div>");

                if (d.Problems.Count > 0)
                {
                    sb.Append("<b>Points relevés</b><ul>");
                    foreach (var p in d.Problems) sb.Append("<li>").Append(E(p)).Append("</li>");
                    sb.Append("</ul>");
                }
                sb.Append("<b>Conseil</b><ul>");
                foreach (var a in d.Advice) sb.Append("<li>").Append(E(a)).Append("</li>");
                sb.Append("</ul>");

                if (d.Attributes != null)
                {
                    sb.Append("<table><tr><th>ID</th><th>Attribut</th><th>Actuel</th><th>Pire</th><th>Seuil</th><th>Valeur brute</th></tr>");
                    foreach (var a in d.Attributes)
                    {
                        var alert = a.BelowThreshold || (a.IsCritical && a.Raw > 0);
                        sb.Append(alert ? "<tr class=\"alert\">" : "<tr>")
                          .Append("<td>").Append(a.IdHex).Append("</td><td>").Append(E(a.Name)).Append("</td><td>").Append(a.Current)
                          .Append("</td><td>").Append(a.Worst).Append("</td><td>").Append(a.Threshold).Append("</td><td>").Append(Fmt.Num(a.Raw)).Append("</td></tr>");
                    }
                    sb.Append("</table>");
                }
                sb.Append("</div>");
            }
            sb.Append("<footer>Rsolve · Votre informatique, résolue</footer></div></body></html>");
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
            return file;
        }

        static void Metric(StringBuilder sb, string label, string value)
            => sb.Append("<div class=\"m\"><span>").Append(E(label)).Append("</span><b>").Append(E(value)).Append("</b></div>");
    }
}

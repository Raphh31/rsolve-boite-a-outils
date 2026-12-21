using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;

namespace Rsolve.Core
{
    /// <summary>Accès simple à WMI.</summary>
    public static class Wmi
    {
        public static List<ManagementBaseObject> Query(string query, string scope = @"root\cimv2")
        {
            // Délai maximum : sur un PC dont le service WMI est abîmé (le genre de PC qu'on dépanne), une question peut rester sans réponse
            using (var searcher = new ManagementObjectSearcher(scope, query, new EnumerationOptions { Timeout = TimeSpan.FromSeconds(90) }))
                return searcher.Get().Cast<ManagementBaseObject>().ToList();
        }

        public static string Str(ManagementBaseObject o, string prop)
        {
            try { return o[prop]?.ToString()?.Trim() ?? ""; } catch { return ""; }
        }

        public static object Raw(ManagementBaseObject o, string prop)
        {
            try { return o[prop]; } catch { return null; }
        }

        public static long? Long(ManagementBaseObject o, string prop)
        {
            var v = Raw(o, prop);
            if (v == null) return null;
            try { return Convert.ToInt64(v); } catch { return null; }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Rsolve.Core
{
    /// <summary>
    /// Règles « pures » de la fiche client (sans accès au disque ni à Windows), testées dans tests/Logique :
    /// reconnaître un vrai numéro de série, nommer le dossier du PC, lire et écrire l'historique des passages.
    /// </summary>
    public static class ClientRules
    {
        // ---------- Identification du PC ----------

        /// <summary>
        /// Valeurs de remplissage laissées par les fabricants à la place du numéro de série (cartes mères
        /// vendues seules, PC montés) : elles sont identiques sur des milliers de PC, donc inutilisables.
        /// Comparées sans espaces, points ni tirets, en minuscules.
        /// </summary>
        static readonly HashSet<string> JunkSerials = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "tobefilledbyoem", "defaultstring", "systemserialnumber", "chassisserialnumber", "baseboardserialnumber",
            "serialnumber", "serial", "none", "na", "notapplicable", "notavailable", "notspecified", "notsettable",
            "invalid", "oem", "oemserial", "unknown", "empty", "null", "default", "standard",
            "0123456789", "123456789", "1234567890", "12345678", "abcdefghij", "xxxxxxxxxx",
        };

        /// <summary>Vrai si le numéro de série du BIOS ou de la carte mère identifie vraiment ce PC.</summary>
        public static bool IsUsableSerial(string serial)
        {
            var s = Regex.Replace(serial ?? "", @"[\s\.\-_/]", "");
            if (s.Length < 4) return false;
            if (JunkSerials.Contains(s)) return false;
            if (s.Distinct().Count() == 1) return false;              // 00000000, FFFFFFFF…
            return true;
        }

        /// <summary>Vrai si l'UUID SMBIOS est un vrai identifiant (pas tout à zéro ni tout à F).</summary>
        public static bool IsUsableUuid(string uuid)
        {
            var hex = Regex.Replace(uuid ?? "", "[^0-9A-Fa-f]", "");
            return hex.Length == 32 && hex.Distinct().Count() > 1;
        }

        /// <summary>Nom de dossier sûr : lettres, chiffres, tiret et souligné seulement, 48 caractères au plus.</summary>
        public static string SafeId(string s)
        {
            var sb = new StringBuilder();
            foreach (var c in (s ?? "").Trim())
                sb.Append(c < 128 && (char.IsLetterOrDigit(c) || c == '-' || c == '_') ? c : '_');
            var id = Regex.Replace(sb.ToString(), "_{2,}", "_").Trim('_');
            if (id.Length > 48) id = id.Substring(0, 48);
            return id.Length == 0 ? "PC_inconnu" : id;
        }

        /// <summary>
        /// Identifiant du dossier du PC : numéro de série du BIOS, sinon celui de la carte mère, sinon l'UUID,
        /// sinon le nom du PC (« MINWINPC » dans WinPE ne compte pas : il est identique partout).
        /// </summary>
        public static string PcId(string biosSerial, string boardSerial, string uuid, string machineName)
        {
            if (IsUsableSerial(biosSerial)) return SafeId(biosSerial);
            if (IsUsableSerial(boardSerial)) return "CM_" + SafeId(boardSerial);
            if (IsUsableUuid(uuid)) return "UUID_" + SafeId(uuid);
            var name = (machineName ?? "").Trim();
            if (name.Length > 0 && !name.Equals("MINWINPC", StringComparison.OrdinalIgnoreCase)) return "NOM_" + SafeId(name);
            return "PC_inconnu";
        }

        // ---------- Historique des passages ----------

        public class Visit
        {
            public DateTime When;
            public string Client = "";
            public string Summary = "";
            public string Report = "";   // nom du fichier du rapport, dans le dossier du PC
        }

        static string Clean(string s) => Regex.Replace(s ?? "", @"[\t\r\n]+", " ").Trim();

        /// <summary>Une ligne d'historique : date, client, résumé et rapport séparés par des tabulations.</summary>
        public static string HistoryLine(Visit v)
            => v.When.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "\t" + Clean(v.Client) + "\t" + Clean(v.Summary) + "\t" + Clean(v.Report);

        /// <summary>Lit une ligne d'historique ; null si elle est abîmée.</summary>
        public static Visit ParseHistory(string line)
        {
            var parts = (line ?? "").Split('\t');
            if (parts.Length < 3) return null;
            if (!DateTime.TryParseExact(parts[0].Trim(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)) return null;
            return new Visit { When = when, Client = parts[1].Trim(), Summary = parts[2].Trim(), Report = parts.Length > 3 ? parts[3].Trim() : "" };
        }

        /// <summary>Passages du plus récent au plus ancien, lignes abîmées ignorées.</summary>
        public static List<Visit> ParseHistory(IEnumerable<string> lines)
            => (lines ?? new string[0]).Select(ParseHistory).Where(v => v != null).OrderByDescending(v => v.When).ToList();

        /// <summary>Lit des lignes « clé=valeur » (fiche du PC, réglages).</summary>
        public static Dictionary<string, string> ParseKeyValues(IEnumerable<string> lines)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines ?? new string[0])
            {
                var i = line.IndexOf('=');
                if (i > 0) d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
            return d;
        }

        public static string KeyValue(string key, string value) => key + "=" + Clean(value);

        // ---------- Désinstallation ----------

        /// <summary>
        /// Programme d'une commande de désinstallation du registre (« "C:\…\setup.exe" -uninstall » ou
        /// « C:\…\Uninstall.exe /S ») : le chemin de l'exe seul, ou null si la commande ne lance pas un .exe.
        /// </summary>
        public static string ExeOfCommand(string command)
        {
            var c = (command ?? "").Trim();
            if (c.Length == 0) return null;
            string exe;
            if (c[0] == '"')
            {
                var end = c.IndexOf('"', 1);
                if (end < 0) return null;
                exe = c.Substring(1, end - 1);
            }
            else
            {
                var i = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (i < 0) return null;
                exe = c.Substring(0, i + 4);
            }
            exe = exe.Trim();
            return exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && exe.Length > 4 ? exe : null;
        }
    }
}

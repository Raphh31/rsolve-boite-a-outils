using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Rsolve.Core
{
    /// <summary>
    /// Règles de sécurité « pures » (sans accès au disque ni à Windows), regroupées ici pour être
    /// vérifiées par les tests automatiques (tests/Logique).
    /// </summary>
    public static class SafetyRules
    {
        // ---------- Signatures et empreintes (règles partagées avec Rsolve Pilotes) ----------

        public static bool SignerMatches(string subject, string publisher) => RsolvePilotes.Infra.SignatureRules.SignerMatches(subject, publisher);
        public static string ParseSha256(string text) => RsolvePilotes.Infra.SignatureRules.ParseSha256(text);

        // ---------- Nettoyage ----------

        /// <summary>
        /// Les fichiers temporaires récents peuvent appartenir à une installation en cours ou en attente de
        /// redémarrage : comme le Nettoyage de disque de Windows, on ne touche qu'aux fichiers plus anciens.
        /// </summary>
        public static readonly TimeSpan TempMinAge = TimeSpan.FromHours(24);

        public static bool IsOldEnough(DateTime lastWriteUtc, DateTime nowUtc) => nowUtc - lastWriteUtc >= TempMinAge;

        /// <summary>Dossiers de travail de la boîte à outils elle-même (diskpart, pilotes…) : jamais nettoyés pendant qu'elle tourne.</summary>
        public static bool IsOwnWorkFolder(string name) => (name ?? "").StartsWith("rsolve-", StringComparison.OrdinalIgnoreCase);

        // ---------- Partitions ----------

        /// <summary>
        /// Décalage à donner à « create partition … offset= » (en Ko) pour créer la partition au début de
        /// l'espace libre choisi, et pas dans le premier trou venu. Arrondi au Mo supérieur (alignement).
        /// </summary>
        public static long CreateOffsetKb(long offsetBytes)
        {
            const long Mb = 1024 * 1024;
            var aligned = (Math.Max(offsetBytes, Mb) + Mb - 1) / Mb * Mb;
            return aligned / 1024;
        }

        // ---------- Démarrage ----------

        /// <summary>Programme lancé au démarrage depuis un dossier où un logiciel normal ne s'installe pas (temporaire, racine des données).</summary>
        public static bool IsOddStartupFolder(string path)
        {
            var p = (path ?? "").Replace('/', '\\').ToLowerInvariant();
            if (p.Contains("\\temp\\") || p.Contains("\\tmp\\") || p.Contains("\\users\\public\\") || p.Contains("\\$recycle.bin\\")) return true;
            // Directement dans AppData\Roaming, AppData\Local ou ProgramData, sans dossier à son nom
            return System.Text.RegularExpressions.Regex.IsMatch(p, @"\\appdata\\(roaming|local)\\[^\\]+$") || System.Text.RegularExpressions.Regex.IsMatch(p, @"\\programdata\\[^\\]+$");
        }

        /// <summary>Un des mots (ou groupes de mots) est-il présent en entier dans le texte ?</summary>
        public static bool HasWord(string text, IEnumerable<string> words)
            => words.Any(w => Regex.IsMatch(text ?? "", @"(?<![\p{L}\d])" + Regex.Escape(w.Trim()) + @"(?![\p{L}\d])", RegexOptions.IgnoreCase));

        /// <summary>Script lancé au démarrage : rare chez un particulier, à regarder.</summary>
        public static bool IsScript(string path)
        {
            var p = (path ?? "").ToLowerInvariant();
            return new[] { ".vbs", ".js", ".jse", ".vbe", ".wsf", ".ps1", ".bat", ".cmd", ".hta" }.Any(p.EndsWith);
        }

        // ---------- Sauvegarde ----------

        /// <summary>Dossiers d'un profil déjà sauvegardés, ou qui ne contiennent pas de données personnelles.</summary>
        static readonly HashSet<string> ProfileKnown = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Desktop", "Documents", "Pictures", "Music", "Videos", "Downloads", "AppData", "Application Data",
            "Contacts", "Favorites", "Links", "Searches", "3D Objects", "Cookies", "Local Settings", "My Documents",
            "NetHood", "PrintHood", "Recent", "SendTo", "Start Menu", "Templates", "IntelGraphicsProfiles",
            "MicrosoftEdgeBackups", "ansel", "Tracing",
        };

        /// <summary>Dossier d'un profil qui peut contenir des données NON couvertes par la sauvegarde standard.</summary>
        public static bool IsUnusualProfileFolder(string name)
        {
            if (string.IsNullOrEmpty(name) || name.StartsWith(".")) return false;   // .vscode, .android… (réglages d'outils)
            if (name.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase)) return false;
            return !ProfileKnown.Contains(name);
        }

        /// <summary>Dossiers à la racine du disque de Windows qui ne sont pas des données du client.</summary>
        static readonly HashSet<string> RootKnown = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Windows", "Windows.old", "Program Files", "Program Files (x86)", "ProgramData", "Users", "Documents and Settings",
            "PerfLogs", "Recovery", "System Volume Information", "$Recycle.Bin", "$WinREAgent", "$SysReset", "$Windows.~BT",
            "$Windows.~WS", "$GetCurrent", "$AV_ASW", "Config.Msi", "MSOCache", "OneDriveTemp", "Intel", "AMD", "NVIDIA",
            "Drivers", "ESD", "inetpub", "XboxGames", "Boot", "Temp", "tmp", "SWSetup", "Dell", "HP", "Lenovo", "Asus",
            "Acer", "Images Rsolve", "Rsolve", "Sauvegardes", "Rapports", "Config", "Outils",
        };

        /// <summary>Dossier à la racine du disque qui peut contenir des données du client (C:\Photos, C:\Compta…).</summary>
        public static bool IsUnusualRootFolder(string name)
        {
            if (string.IsNullOrEmpty(name) || name.StartsWith("$") || name.StartsWith(".")) return false;
            return !RootKnown.Contains(name);
        }

        /// <summary>
        /// Vrai si un dossier OneDrive contient des dossiers personnels redirigés (Bureau, Documents, Images) :
        /// dans ce cas, les fichiers du client sont là et pas dans Users\nom\Desktop.
        /// </summary>
        public static bool HoldsRedirectedFolders(IEnumerable<string> subfolderNames)
        {
            var redirected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Desktop", "Bureau", "Documents", "Pictures", "Images" };
            return (subfolderNames ?? Enumerable.Empty<string>()).Select(LastName).Any(redirected.Contains);
        }

        /// <summary>
        /// Dossier entre guillemets pour une ligne de commande (robocopy). Sans barre finale : « "D:\Dossier\" »
        /// échapperait le guillemet. Une racine garde sa barre, doublée (« "F:\\" ») : « F: » tout court
        /// voudrait dire « le dossier courant de F: », pas forcément la racine.
        /// </summary>
        public static string QuoteFolder(string path)
        {
            var p = (path ?? "").Replace("\"", "").Trim().TrimEnd('\\', '/');
            if (p.Length == 2 && p[1] == ':') return "\"" + p + "\\\\\"";
            return "\"" + p + "\"";
        }

        /// <summary>Dernier élément d'un chemin, quel que soit le séparateur.</summary>
        static string LastName(string path)
        {
            var p = (path ?? "").TrimEnd('\\', '/');
            var i = p.LastIndexOfAny(new[] { '\\', '/' });
            return i >= 0 ? p.Substring(i + 1) : p;
        }
    }
}

using System;
using System.Linq;
using Microsoft.Win32;

namespace Rsolve.Core
{
    /// <summary>
    /// Ce que la boîte à outils installe sur le PC du client (PawnIO, RTSS), noté dans le registre au moment
    /// de l'installation. La Fin d'intervention s'en sert pour ne désinstaller QUE ce qu'on a ajouté :
    /// un RTSS ou un PawnIO déjà présent avant ton passage (MSI Afterburner, FanControl…) n'est pas touché.
    /// </summary>
    public static class Footprint
    {
        /// <summary>Tout ce que l'appli écrit dans le registre est sous cette clé (empreintes des outils, suivi).</summary>
        public const string RootKey = @"SOFTWARE\Rsolve";
        const string InstalledKey = @"SOFTWARE\Rsolve\BoiteAOutils\Installe";

        public const string PawnIO = "PawnIO";
        public const string Rtss = "RTSS";

        public static void Remember(string name)
        {
            try
            {
                using (var k = Registry.LocalMachine.CreateSubKey(InstalledKey))
                    k?.SetValue(name, DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            }
            catch { }
        }

        public static bool InstalledByUs(string name)
        {
            try { using (var k = Registry.LocalMachine.OpenSubKey(InstalledKey)) return k?.GetValue(name) != null; }
            catch { return false; }
        }

        public static void Forget(string name)
        {
            try { using (var k = Registry.LocalMachine.OpenSubKey(InstalledKey, true)) k?.DeleteValue(name, false); }
            catch { }
        }

        /// <summary>
        /// Sous-clés écrites par la boîte à outils : suivi des installations et empreintes des outils vérifiés.
        /// Une autre appli Rsolve peut avoir les siennes sous SOFTWARE\Rsolve : elles ne sont pas touchées.
        /// </summary>
        static readonly string[] OwnSubKeys = { "BoiteAOutils", "OutilsVerifies" };

        public static bool RegistryPresent()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(RootKey))
                    return k != null && k.GetSubKeyNames().Any(n => OwnSubKeys.Contains(n, StringComparer.OrdinalIgnoreCase));
            }
            catch { return false; }
        }

        /// <summary>
        /// Retire du registre ce que la boîte à outils y a écrit, puis la clé Rsolve si elle est vide.
        /// Retourne un message d'erreur, ou null si c'est fait.
        /// </summary>
        public static string RemoveRegistry()
        {
            try
            {
                using (var root = Registry.LocalMachine.OpenSubKey(RootKey, true))
                {
                    if (root == null) return null;
                    foreach (var name in OwnSubKeys) root.DeleteSubKeyTree(name, false);
                    if (root.SubKeyCount > 0 || root.ValueCount > 0) return null;
                }
                Registry.LocalMachine.DeleteSubKey(RootKey, false);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }
    }
}

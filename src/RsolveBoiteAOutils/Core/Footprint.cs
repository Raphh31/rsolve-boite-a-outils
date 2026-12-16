using System;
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

        public static bool RegistryPresent()
        {
            try { using (var k = Registry.LocalMachine.OpenSubKey(RootKey)) return k != null; }
            catch { return false; }
        }

        /// <summary>Retire toute la clé Rsolve du registre. Retourne un message d'erreur, ou null si c'est fait.</summary>
        public static string RemoveRegistry()
        {
            try
            {
                Registry.LocalMachine.DeleteSubKeyTree(RootKey, false);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }
    }
}

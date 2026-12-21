using System;
using System.IO;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.UI;

namespace Rsolve
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            // En premier : les DLL intégrées (capteurs) doivent pouvoir être trouvées avant tout le reste
            EmbeddedLibs.Register();
            // Auto-test sans fenêtre (GitHub, PC de test) : lectures seulement, résultat dans un fichier
            var auto = Array.FindIndex(args ?? new string[0], a => string.Equals(a, "--autotest", StringComparison.OrdinalIgnoreCase));
            if (auto >= 0)
            {
                if (!Env.IsWinPE) Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var file = auto + 1 < args.Length ? args[auto + 1] : Path.Combine(Env.DataDir("Config"), "autotest.txt");
                var failed = SelfTest.Run(file);
                // Des lectures peuvent encore tourner (délai dépassé) : on ne les attend pas
                Environment.Exit(failed);
                return failed;
            }
            // Images de chaque écran (relecture de l'interface, README) : lectures seulement
            var shots = Array.FindIndex(args ?? new string[0], a => string.Equals(a, "--captures", StringComparison.OrdinalIgnoreCase));
            if (shots >= 0)
            {
                if (!Env.IsWinPE) Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                DarkWindows.EnableForApp();
                var code = Captures.Run(shots + 1 < args.Length ? args[shots + 1] : Path.Combine(Env.DataDir("Config"), "captures"));
                Environment.Exit(code);
                return code;
            }
            // Après une mise à jour : supprime l'ancienne version renommée
            if (!Env.IsWinPE) RsolvePilotes.Services.UpdateService.CleanupAfterUpdate();
            // Dans WinPE, les styles visuels font planter certaines applis WinForms : on les garde pour Windows
            if (!Env.IsWinPE) Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // Barre de titre, barres de défilement et menus en sombre, comme le reste de l'appli
            DarkWindows.EnableForApp();
            Application.ThreadException += (s, e) => Report(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Report(e.ExceptionObject as Exception);
            Application.Run(new MainForm());
            return 0;
        }

        static void Report(Exception ex)
        {
            try
            {
                File.AppendAllText(Path.Combine(Env.DataDir("Config"), "erreurs.log"), DateTime.Now + "  " + ex + Environment.NewLine + Environment.NewLine);
            }
            catch { }
            MessageBox.Show("Une erreur inattendue s'est produite :\n\n" + ex?.Message + "\n\nLe détail est dans Config\\erreurs.log.",
                "Rsolve Boîte à outils", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

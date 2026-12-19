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
        static void Main()
        {
            // En premier : les DLL intégrées (capteurs) doivent pouvoir être trouvées avant tout le reste
            EmbeddedLibs.Register();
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

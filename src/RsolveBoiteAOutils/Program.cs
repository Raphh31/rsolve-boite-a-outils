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
            RsolvePilotes.Infra.AppPaths.DataDirOverride = Env.DataDir;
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
            // Essais de clonage et de partitions sur des disques virtuels créés exprès (GitHub)
            var vhd = Array.FindIndex(args ?? new string[0], a => string.Equals(a, "--autotest-disques", StringComparison.OrdinalIgnoreCase));
            if (vhd >= 0 && vhd + 1 < args.Length)
            {
                var failed = SelfTest.RunDisks(args[vhd + 1]);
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
            // Une seule fenêtre à la fois : deux boîtes à outils se marcheraient dessus (partitions, séance, capteurs)
            if (!Env.IsWinPE && !FirstInstance()) return 0;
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

        static System.Threading.Mutex _one;

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int command);

        /// <summary>Faux si l'appli est déjà ouverte : elle est alors ramenée devant.</summary>
        static bool FirstInstance()
        {
            try
            {
                _one = new System.Threading.Mutex(false, @"Global\RsolveBoiteAOutils");
                // Après une mise à jour, l'ancienne version met un instant à se fermer
                try { if (_one.WaitOne(4000)) return true; }
                catch (System.Threading.AbandonedMutexException) { return true; }
                using (var me = System.Diagnostics.Process.GetCurrentProcess())
                    foreach (var p in System.Diagnostics.Process.GetProcessesByName(me.ProcessName))
                        using (p)
                            if (p.Id != me.Id && p.MainWindowHandle != IntPtr.Zero)
                            {
                                ShowWindow(p.MainWindowHandle, 9);   // SW_RESTORE
                                SetForegroundWindow(p.MainWindowHandle);
                            }
                return false;
            }
            catch { return true; }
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

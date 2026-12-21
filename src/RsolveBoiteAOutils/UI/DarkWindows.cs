using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using Rsolve.Core;
using UiTheme = Rsolve.UI.Theme;

namespace Rsolve.UI
{
    /// <summary>
    /// Mode sombre pour ce que Windows dessine lui-même : barre de titre, barres de défilement, listes
    /// déroulantes, barres de progression, menus. Sans ça, ces éléments restent blancs même si le PC
    /// est réglé en mode clair.
    /// Tout est facultatif : sur un Windows trop ancien, dans WinPE (pas de DWM) ou si un appel échoue,
    /// la fenêtre garde simplement l'aspect standard de Windows.
    /// </summary>
    public static class DarkWindows
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        // Fonctions sans nom de uxtheme, utilisées par l'Explorateur, le Bloc-notes et Windows Terminal
        // pour le mode sombre des contrôles classiques (Windows 10 1809 et plus)
        [DllImport("uxtheme.dll", EntryPoint = "#133")]
        static extern bool AllowDarkModeForWindow(IntPtr hwnd, bool allow);

        [DllImport("uxtheme.dll", EntryPoint = "#135")]
        static extern int SetPreferredAppMode(int mode);

        [DllImport("uxtheme.dll", EntryPoint = "#136")]
        static extern void FlushMenuThemes();

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;   // Windows 10 1809 à 1909
        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;       // Windows 10 2004 et plus, Windows 11
        const int DWMWA_BORDER_COLOR = 34;                  // Windows 11
        const int DWMWA_CAPTION_COLOR = 35;
        const int DWMWA_TEXT_COLOR = 36;
        const int PBM_SETBARCOLOR = 0x0409;
        const int PBM_SETBKCOLOR = 0x2001;

        static readonly int Build = ReadBuild();
        static bool _uxthemeOk = true;

        /// <summary>Numéro de build de Windows (lu dans le registre : Environment.OSVersion peut mentir).</summary>
        static int ReadBuild()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    return int.TryParse(k?.GetValue("CurrentBuildNumber") as string, out var b) ? b : 0;
            }
            catch { return 0; }
        }

        static bool Supported => !Env.IsWinPE && Build >= 17763;

        /// <summary>À appeler une fois au lancement, avant la première fenêtre : menus et contrôles en sombre.</summary>
        public static void EnableForApp()
        {
            ToolStripManager.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors()) { RoundedEdges = false };
            if (!Supported) return;
            try
            {
                // 1809 : AllowDarkModeForApp(true) ; 1903 et plus : SetPreferredAppMode(ForceDark = 2)
                SetPreferredAppMode(Build >= 18362 ? 2 : 1);
                FlushMenuThemes();
            }
            catch { _uxthemeOk = false; }
        }

        /// <summary>Barre de titre sombre et contrôles sombres pour une fenêtre et tout ce qu'elle contient (y compris ajouté plus tard).</summary>
        public static void Apply(Form form)
        {
            if (form == null) return;
            if (form.IsHandleCreated) TitleBar(form.Handle);
            else form.HandleCreated += (s, e) => TitleBar(form.Handle);
            Hook(form);
        }

        static void TitleBar(IntPtr hwnd)
        {
            if (!Supported) return;
            try
            {
                int on = 1;
                DwmSetWindowAttribute(hwnd, Build >= 18985 ? DWMWA_USE_IMMERSIVE_DARK_MODE : DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref on, sizeof(int));
                if (Build >= 22000)
                {
                    // Windows 11 : barre de titre exactement aux couleurs de l'appli
                    int caption = ColorRef(UiTheme.Surface), text = ColorRef(UiTheme.Text), border = ColorRef(UiTheme.Line);
                    DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
                    DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref text, sizeof(int));
                    DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
                }
            }
            catch { }
        }

        static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

        /// <summary>Applique le thème et l'échelle de l'écran au contrôle et à ses enfants, et à ceux qui seront ajoutés ensuite.</summary>
        static void Hook(Control c)
        {
            // Une seule fois par contrôle, même retiré puis remis ailleurs ; agrandi au passage si l'écran est à 125 ou 150 %
            if (!Scaling.Once(c)) return;
            if (c.IsHandleCreated) Style(c);
            else c.HandleCreated += (s, e) => Style((Control)s);
            c.ControlAdded += (s, e) => Hook(e.Control);
            foreach (Control child in c.Controls) Hook(child);
        }

        static void Style(Control c)
        {
            try
            {
                if (c is ProgressBar pb) { ProgressBar(pb); return; }
                if (!Supported || !_uxthemeOk) return;
                // Seuls les contrôles qui ont des barres de défilement ou une liste déroulante changent d'aspect
                string theme = c is ComboBox ? "DarkMode_CFD"
                    : c is ScrollableControl || c is TextBoxBase || c is DataGridView || c is ScrollBar || c is ListBox || c is ListView || c is TreeView ? "DarkMode_Explorer"
                    : null;
                if (theme == null) return;
                AllowDarkModeForWindow(c.Handle, true);
                SetWindowTheme(c.Handle, theme, null);
            }
            catch (EntryPointNotFoundException) { _uxthemeOk = false; }
            catch (DllNotFoundException) { _uxthemeOk = false; }
            catch { }
        }

        /// <summary>
        /// Barre de progression aux couleurs Rsolve : sans le style de Windows (vert sur fond blanc),
        /// Windows prend les couleurs qu'on lui donne.
        /// </summary>
        static void ProgressBar(ProgressBar pb)
        {
            try
            {
                if (!Env.IsWinPE) SetWindowTheme(pb.Handle, "", "");
                SendMessage(pb.Handle, PBM_SETBARCOLOR, IntPtr.Zero, (IntPtr)ColorRef(UiTheme.Accent));
                SendMessage(pb.Handle, PBM_SETBKCOLOR, IntPtr.Zero, (IntPtr)ColorRef(UiTheme.Surface2));
            }
            catch { }
        }

        /// <summary>Couleurs des menus (clic droit) assorties au thème.</summary>
        class DarkMenuColors : ProfessionalColorTable
        {
            public DarkMenuColors() { UseSystemColors = false; }
            public override Color ToolStripDropDownBackground => UiTheme.Surface;
            public override Color MenuBorder => UiTheme.Line;
            public override Color MenuItemBorder => UiTheme.Hover;
            public override Color MenuItemSelected => UiTheme.Hover;
            public override Color MenuItemSelectedGradientBegin => UiTheme.Hover;
            public override Color MenuItemSelectedGradientEnd => UiTheme.Hover;
            public override Color MenuItemPressedGradientBegin => UiTheme.Surface2;
            public override Color MenuItemPressedGradientEnd => UiTheme.Surface2;
            public override Color ImageMarginGradientBegin => UiTheme.Surface;
            public override Color ImageMarginGradientMiddle => UiTheme.Surface;
            public override Color ImageMarginGradientEnd => UiTheme.Surface;
            public override Color SeparatorDark => UiTheme.Line;
            public override Color SeparatorLight => UiTheme.Line;
            public override Color CheckBackground => UiTheme.Surface2;
            public override Color CheckSelectedBackground => UiTheme.Hover;
        }
    }
}

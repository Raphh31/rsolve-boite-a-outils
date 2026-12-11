using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Rsolve.Perf
{
    /// <summary>Raccourcis clavier globaux (marchent même quand on est dans le jeu).</summary>
    public sealed class GlobalHotkeys : NativeWindow, IDisposable
    {
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

        [DllImport("user32.dll")]
        static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        const int WM_HOTKEY = 0x0312;
        const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_NOREPEAT = 0x4000;
        readonly List<int> _ids = new List<int>();

        public event Action<int> Pressed;

        public GlobalHotkeys()
        {
            // Fenêtre invisible réservée aux messages
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
        }

        public bool Register(int id, Keys key, bool ctrl, bool shift, bool alt = false)
        {
            uint mod = MOD_NOREPEAT | (ctrl ? MOD_CONTROL : 0) | (shift ? MOD_SHIFT : 0) | (alt ? MOD_ALT : 0);
            if (!RegisterHotKey(Handle, id, mod, (uint)key)) return false;
            _ids.Add(id);
            return true;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                try { Pressed?.Invoke(m.WParam.ToInt32()); } catch { }
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            foreach (var id in _ids) UnregisterHotKey(Handle, id);
            _ids.Clear();
            DestroyHandle();
        }
    }

    /// <summary>Une appli ouverte à l'écran (candidate pour un benchmark).</summary>
    public class WindowedProcess
    {
        public int Pid;
        public string Name = "";
        public string Title = "";
        public override string ToString() => Title + "  (" + Name + ".exe)";
    }

    public static class Processes
    {
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        static readonly HashSet<string> Ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "ApplicationFrameHost", "TextInputHost", "SystemSettings", "ShellExperienceHost", "StartMenuExperienceHost",
            "SearchHost", "LockApp", "RTSS", "RTSSHooksLoader64", "PresentMon", "Taskmgr", "devenv", "conhost", "cmd", "powershell",
        };

        public static List<WindowedProcess> Windowed()
        {
            var me = Process.GetCurrentProcess().Id;
            var list = new List<WindowedProcess>();
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == me || Ignored.Contains(p.ProcessName)) continue;
                    if (p.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(p.MainWindowTitle)) continue;
                    list.Add(new WindowedProcess { Pid = p.Id, Name = p.ProcessName, Title = p.MainWindowTitle.Trim() });
                }
                catch { }
                finally { p.Dispose(); }
            }
            return list.OrderBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>L'appli au premier plan (le jeu quand on appuie sur le raccourci depuis le jeu).</summary>
        public static WindowedProcess Foreground()
        {
            try
            {
                var h = GetForegroundWindow();
                if (h == IntPtr.Zero) return null;
                GetWindowThreadProcessId(h, out var pid);
                if (pid == 0 || pid == Process.GetCurrentProcess().Id) return null;
                using (var p = Process.GetProcessById((int)pid))
                {
                    if (Ignored.Contains(p.ProcessName)) return null;
                    return new WindowedProcess { Pid = p.Id, Name = p.ProcessName, Title = string.IsNullOrWhiteSpace(p.MainWindowTitle) ? p.ProcessName : p.MainWindowTitle.Trim() };
                }
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Charge 100 % sur tous les cœurs (calculs en virgule flottante) pour vérifier le refroidissement.
    /// Priorité basse : la boîte à outils et la lecture des capteurs restent réactives.
    /// </summary>
    public sealed class CpuStress
    {
        volatile bool _stop = true;
        Thread[] _threads;
        static double _sink;

        public bool Running => !_stop;

        public void Start(int threads = 0)
        {
            if (Running) return;
            _stop = false;
            int n = threads > 0 ? threads : Environment.ProcessorCount;
            _threads = new Thread[n];
            for (int i = 0; i < n; i++)
            {
                _threads[i] = new Thread(Burn) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "Rsolve chauffe " + i };
                _threads[i].Start();
            }
        }

        public void Stop()
        {
            _stop = true;
            if (_threads == null) return;
            foreach (var t in _threads) { try { t.Join(2000); } catch { } }
            _threads = null;
        }

        void Burn()
        {
            // 8 chaînes de calcul indépendantes pour remplir les unités de calcul du cœur
            double a = 1.1, b = 1.2, c = 1.3, d = 1.4, e = 1.5, f = 1.6, g = 1.7, h = 1.8;
            const double m = 0.9999999, k = 1e-7;
            while (!_stop)
            {
                for (int i = 0; i < 2000000; i++)
                {
                    a = a * m + k; b = b * m + k; c = c * m + k; d = d * m + k;
                    e = e * m + k; f = f * m + k; g = g * m + k; h = h * m + k;
                    a = Math.Sqrt(a * b + 1e-3); c = Math.Sqrt(c * d + 1e-3); e = Math.Sqrt(e * f + 1e-3); g = Math.Sqrt(g * h + 1e-3);
                }
                _sink = a + b + c + d + e + f + g + h;
            }
        }
    }
}

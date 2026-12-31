using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DeskNotes
{
    // Keep real WPF top-level windows so that focus, Chinese IME and per-monitor
    // scaling work normally. Only change our own windows, never Explorer's.
    internal sealed class DesktopHost : IDisposable
    {
        private readonly Window window;
        private readonly HwndSource source;
        private readonly IntPtr hwnd;
        private bool disposed, aboveShell, covered;

        // All note windows share one WPF dispatcher and one position check.
        private static readonly List<DesktopHost> notes = new List<DesktopHost>();
        private static readonly HashSet<IntPtr> placed = new HashSet<IntPtr>();
        private static DispatcherTimer timer;
        private static bool moving;
        private static IntPtr lastShell, iconHost;

        private const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        private const int WS_MINIMIZEBOX = 0x20000, WS_MAXIMIZEBOX = 0x10000;
        private const int WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_TOPMOST = 8;
        private const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10;
        private const uint SWP_NOOWNERZORDER = 0x0200;
        private const uint Flags = SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        private const int GW_HWNDPREV = 3, SW_SHOWNOACTIVATE = 4;
        private const int WM_SYSCOMMAND = 0x0112, SC_MINIMIZE = 0xF020;
        private const string Marker = "DeskNotes.DesktopWindow.3685484e-225c-4b3f-b537-328e67d048cd";

        public DesktopHost(Window window)
        {
            this.window = window;
            hwnd = new WindowInteropHelper(window).Handle;
            source = HwndSource.FromHwnd(hwnd);
            source.AddHook(Hook);
            SetWindowLong(hwnd, GWL_EXSTYLE,
                (GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW);
            SetWindowLong(hwnd, GWL_STYLE,
                GetWindowLong(hwnd, GWL_STYLE) & ~(WS_MINIMIZEBOX | WS_MAXIMIZEBOX));
            SetProp(hwnd, Marker, new IntPtr(1));
            notes.Add(this);
            window.Deactivated += Deactivated;
            if (timer == null)
            {
                timer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher);
                timer.Interval = TimeSpan.FromMilliseconds(160);
                timer.Tick += Tick;
                timer.Start();
            }
        }

        private IntPtr Hook(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_SYSCOMMAND && (wParam.ToInt64() & 0xfff0) == SC_MINIMIZE)
                handled = true;
            return IntPtr.Zero;
        }

        private void Deactivated(object sender, EventArgs args)
        {
            if (!disposed && !moving && window.IsVisible)
                window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Place));
        }

        public void Place()
        {
            if (disposed || !window.IsVisible) return;
            if (!Arrange() && !moving && IsWindowVisible(hwnd))
                SetWindowPos(hwnd, new IntPtr(1), 0, 0, 0, 0, Flags); // Explorer not ready yet.
        }

        private static void Tick(object sender, EventArgs args)
        {
            Arrange();
        }

        // On recent Windows 11 builds Progman hosts the icon view directly.
        // On other builds the view may be on a separate top-level WorkerW.
        // Recheck the actual hierarchy in case Explorer restarted or changed it.
        private static IntPtr Desktop()
        {
            var shell = GetShellWindow();
            if (shell == IntPtr.Zero) return IntPtr.Zero;
            if (HasIcons(shell)) return shell;
            if (shell == lastShell && iconHost != IntPtr.Zero && HasIcons(iconHost))
                return iconHost;
            lastShell = shell;
            iconHost = IntPtr.Zero;
            var w = IntPtr.Zero;
            for (int i = 0; i < 128; ++i)
            {
                w = FindWindowEx(IntPtr.Zero, w, "WorkerW", null);
                if (w == IntPtr.Zero) break;
                if (HasIcons(w)) return iconHost = w;
            }
            return shell;
        }

        private static bool HasIcons(IntPtr h)
        {
            return IsWindowVisible(h) &&
                FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero;
        }

        private bool CoveredByDesktop(IntPtr desktop, IntPtr shell)
        {
            NativeRect r;
            if (!Visible || !GetWindowRect(hwnd, out r)) return false;
            // A floating tool or another note may cover the centre. Sample
            // inside the paper, away from its transparent border and shadow.
            int dx = (r.Right - r.Left) / 4, dy = (r.Bottom - r.Top) / 4;
            return DesktopAt((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2, desktop, shell) ||
                DesktopAt(r.Left + dx, r.Top + dy, desktop, shell) ||
                DesktopAt(r.Right - dx, r.Bottom - dy, desktop, shell);
        }

        private static bool DesktopAt(int x, int y, IntPtr desktop, IntPtr shell)
        {
            var root = GetAncestor(WindowFromPoint(new Pixel { X = x, Y = y }), 2);
            return root == desktop || (shell != IntPtr.Zero && root == shell);
        }

        private void SetAboveShell(bool raise)
        {
            // The style alone does not tell us which window receives a click.
            // Reorder an already topmost note only if Explorer still covers it.
            if (!raise && !aboveShell) return;
            bool topmost = (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
            if (raise && topmost && !covered) return;
            IntPtr after = !raise ? new IntPtr(-2) : topmost ? IntPtr.Zero : new IntPtr(-1);
            if (SetWindowPos(hwnd, after, 0, 0, 0, 0, Flags))
                aboveShell = raise;
        }

        private static bool Arrange()
        {
            if (moving) return true;
            moving = true;
            try
            {
                int count = 0;
                foreach (var note in notes)
                {
                    // The privacy mode deliberately hides these windows. Never
                    // call ShowWindow on a hidden note, including during startup.
                    if (!note.Visible)
                    {
                        note.SetAboveShell(false);
                        continue;
                    }
                    if (IsIconic(note.hwnd)) ShowWindow(note.hwnd, SW_SHOWNOACTIVATE);
                    count++;
                }
                if (count == 0) return true;
                IntPtr desktop = Desktop();
                if (desktop == IntPtr.Zero)
                {
                    foreach (var note in notes) note.SetAboveShell(false);
                    return false;
                }
                // During Show Desktop, the foreground desktop can occlude even
                // a non-minimized HWND_TOP window. Only bridge this interval
                // when the icon host really is covering one of our controls.
                IntPtr foreground = GetForegroundWindow();
                IntPtr shell = GetShellWindow();
                bool inFront = GetWindow(desktop, 2) != IntPtr.Zero;
                bool desktopActive = foreground == desktop || (shell != IntPtr.Zero && foreground == shell) ||
                    (inFront && (GetProp(foreground,Marker) != IntPtr.Zero ||
                        (GetWindowLong(foreground, GWL_EXSTYLE) & (WS_EX_TOOLWINDOW | WS_EX_TOPMOST)) ==
                        (WS_EX_TOOLWINDOW | WS_EX_TOPMOST)));
                // Decide before moving any windows. Once Show Desktop covers
                // one note, the whole visible group must clear the shell,
                // including notes created while the desktop is already shown.
                bool raise = false;
                foreach (var note in notes)
                {
                    note.covered = desktopActive && note.CoveredByDesktop(desktop, shell);
                    if (note.covered || (desktopActive && note.aboveShell && note.Visible)) raise = true;
                }
                foreach (var note in notes) note.SetAboveShell(raise && note.Visible);
                if (raise) return true;

                // Win+D can move the desktop itself above a non-minimized note.
                // Discover the entire existing band of notes once. Preserve its
                // ordering, including overlapping notes and other portable copies.
                placed.Clear();
                IntPtr anchor = desktop;
                for (int step = 0; step < count + 256; ++step)
                {
                    IntPtr w = GetWindow(anchor, GW_HWNDPREV);
                    if (w == IntPtr.Zero) break;
                    if (IsWindowVisible(w) && !IsIconic(w))
                    {
                        if (GetProp(w, Marker) == IntPtr.Zero || !placed.Add(w)) break;
                    }
                    anchor = w;
                }

                // Insert missing notes just above the band. A topmost predecessor
                // must not promote the notes into the always-on-top group.
                foreach (var note in notes)
                {
                    if (!note.Visible || placed.Contains(note.hwnd)) continue;
                    var prev = GetWindow(anchor, GW_HWNDPREV);
                    if (prev == note.hwnd) continue;
                    if (prev != IntPtr.Zero && (GetWindowLong(prev, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0)
                        prev = IntPtr.Zero; // HWND_TOP in the ordinary window band
                    if (SetWindowPos(note.hwnd, prev, 0, 0, 0, 0, Flags))
                        anchor = note.hwnd;
                }
                return true;
            }
            finally { moving = false; }
        }

        private bool Visible
        {
            get { return !disposed && window.IsVisible && IsWindowVisible(hwnd); }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            window.Deactivated -= Deactivated;
            if (!source.IsDisposed)
            {
                source.RemoveHook(Hook);
                RemoveProp(hwnd, Marker);
            }
            notes.Remove(this);
            if (notes.Count == 0)
            {
                timer.Stop();
                timer.Tick -= Tick;
                timer = null;
                placed.Clear();
            }
        }

        [StructLayout(LayoutKind.Sequential)] struct NativeRect { internal int Left,Top,Right,Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct Pixel { internal int X,Y; }
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out NativeRect rect);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Pixel p);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h,int flag);
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr hwnd, string name, IntPtr value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr hwnd, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr hwnd, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}

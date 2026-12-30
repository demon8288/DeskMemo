using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace DeskNotes
{
    // Interactive test only. Kept out of the product by build.ps1.
    // Requires an idle, unlocked Windows desktop. No screenshots or pointer clicks.
    internal static class DesktopTests
    {
        [STAThread]
        public static int Main(string[] args)
        {
            var cases = new[] { "d", "m", "shell" };
            if (args.Length < 1 || args[0] != "--exercise-desktop" || args.Length > 2 ||
                (args.Length == 2 && !cases.Contains(args[1])))
            {
                Console.Error.WriteLine("Usage: DesktopTests.exe --exercise-desktop [d|m|shell]");
                return 2;
            }
            if (args.Length == 2) cases = new[] { args[1] };

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                Require(GetShellWindow() != IntPtr.Zero && KeysUp(), "Desktop unavailable or keys held.");
                var folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "DesktopRun-" + Guid.NewGuid().ToString("N"), "Data");
                Console.WriteLine("Isolated test data: " + folder);
                using (var board = new Board(new Store(folder)))
                {
                    var area = Forms.Screen.PrimaryScreen.WorkingArea;
                    var mid = area.Left + area.Width / 2;
                    board.Data.AddNote();
                    for (int i = 0; i < 2; i++)
                    {
                        var n = board.Data.Notes[i];
                        n.Width = 278;
                        n.X = mid + (i == 0 ? -area.Width * .31 : area.Width * .04);
                        n.Y = area.Top + area.Height * .31;
                        n.Title = "桌面显示测试 " + (i + 1);
                        n.Items.Add(new Todo { Text = "检查完成按钮" });
                    }
                    board.Start(false);
                    Wait(450);
                    var targets = board.Windows.Values.SelectMany(Targets).ToArray();
                    Require(targets.Length == 4, "Expected two controls per note.");
                    var cover = new Window {
                        Title = "桌面便签 · 临时测试窗口", ResizeMode = ResizeMode.CanMinimize,
                        Content = new TextBlock { Text = "正在验证显示桌面，测试结束后此窗口会自动关闭。",
                            Margin = new Thickness(20), TextWrapping = TextWrapping.Wrap },
                        WindowStartupLocation = WindowStartupLocation.CenterScreen,
                        Width = 540, Height = 260
                    };
                    try
                    {
                        cover.Show();
                        var h = new WindowInteropHelper(cover).Handle;
                        var left = targets.Min(t => t.P.X) - 60;
                        var top = targets.Min(t => t.P.Y) - 95;
                        Require(SetWindowPos(h, IntPtr.Zero, left, top,
                            targets.Max(t => t.P.X) - left + 60, targets.Max(t => t.P.Y) - top + 60,
                            0x14), "Cannot position test window.");
                        Wait(420);
                        if (GetForegroundWindow()!=h && KeysUp()) {
                            cover.Activate();
                            Wait(200);
                        }
                        foreach (var mode in cases) Exercise(mode, h, targets);
                    }
                    finally { cover.Close(); }
                }
                Console.WriteLine("PASS");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("STOP: " + ex.GetBaseException().Message);
                return 1;
            }
            finally { app.Shutdown(); }
        }

        private static void Exercise(string mode, IntPtr cover, Target[] targets)
        {
            var label = mode == "d" ? "Win+D" : mode == "m" ? "Win+M" : "Taskbar ShowDesktopButton";
            Console.WriteLine(label + ": starting");
            var before = GetForegroundWindow();
            var idle = LastInput();
            if (before != cover)
            {
                // Windows can keep the previous (ordinary) app active. Allow a
                // global shortcut only on a stable idle desktop, without clicks.
                Require(before!=IntPtr.Zero && (before!=GetShellWindow() ||
                        (mode=="shell" && GetWindow(before,2)==IntPtr.Zero)) && IsWindowVisible(before)
                        && !IsIconic(before), "No ordinary foreground window.");
                for(int i=0;i<5;i++)
                {
                    idle=LastInput();
                    Wait(1700);
                    if(idle!=0 && idle==LastInput()) break;
                }
                Require(idle!=0 && LastInput()==idle, "Desktop busy.");
            }
            Require(GetForegroundWindow() == before && KeysUp(), "Foreground or key state changed.");
            Require(targets.All(t => t.Root != t.Note && t.Root!=GetShellWindow()), "Controls unexpectedly exposed.");
            object shell = null;
            bool requested = false;
            uint stamp = 0;
            try
            {
                if (mode == "shell") {
                    var bar = AutomationElement.RootElement.FindFirst(TreeScope.Children,
                        new PropertyCondition(AutomationElement.ClassNameProperty,"Shell_TrayWnd"));
                    var btn = bar?.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ClassNameProperty,"SystemTray.ShowDesktopButton"));
                    Require(btn!=null && btn.Current.IsEnabled && !btn.Current.IsOffscreen, "Taskbar Show Desktop unavailable");
                    shell = btn.GetCurrentPattern(InvokePattern.Pattern);
                }
                Require(GetForegroundWindow() == before && KeysUp() && idle==LastInput(), "Foreground or input changed.");
                requested = true;
                Toggle(mode, shell, false);
                Wait(120);
                stamp = LastInput();
                Wait(700);
                Require(IsIconic(cover), label + " did not minimize the test window.");
                bool allHit = true;
                Probe("cover", cover);
                Probe("desktop", GetShellWindow());
                Probe("desktopPrev", GetWindow(GetShellWindow(),3));
                Probe("desktopNext", GetWindow(GetShellWindow(),2));
                Probe("foreground", GetForegroundWindow());
                foreach (var t in targets)
                {
                    bool hit = t.Root == t.Note && IsWindowVisible(t.Note) && !IsIconic(t.Note);
                    Console.WriteLine("  " + t.Name + " at " + t.P.X + "," + t.P.Y + " note hit=" + hit);
                    if(!hit) {
                        allHit = false;
                        Probe("expected",t.Note);
                        Probe("actual",t.Root);
                        var h = t.Note;
                        for (int k=0;k<32;k++) {
                            h=GetWindow(h,3);
                            if(h==IntPtr.Zero) break;
                            if(IsWindowVisible(h) && !IsIconic(h)) Probe("preceding",h);
                        }
                    }
                }
                Require(allHit, label + ": note control is obscured.");
            }
            finally
            {
                try
                {
                    // Never toggle a second time if the original action had no
                    // effect, the user already restored, or switched to another app.
                    if (requested && IsIconic(cover))
                    {
                        var fg = GetForegroundWindow();
                        var neutral = fg == GetShellWindow() || fg == IntPtr.Zero ||
                            fg == FindWindow("Shell_TrayWnd", null) ||
                            (fg != IntPtr.Zero && FindWindowEx(fg, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero);
                        // An existing floating desktop tool can briefly take focus.
                        // Wait for it to settle before assessing whether to restore.
                        if (!neutral && stamp != 0 && stamp == LastInput())
                        {
                            Wait(430);
                            fg=GetForegroundWindow();
                            neutral=fg==GetShellWindow() || fg==IntPtr.Zero || fg==FindWindow("Shell_TrayWnd",null);
                        }
                        bool shellTool = (GetWindowLong(fg,-20)&0x88)==0x88 &&
                            GetWindow(GetShellWindow(),2)!=IntPtr.Zero;
                        if (KeysUp() && (neutral || (stamp != 0 && stamp == LastInput() && (fg == cover || shellTool))))
                        {
                            Toggle(mode, shell, true);
                            Wait(820);
                        }
                        else Console.Error.WriteLine("User or another app took focus. No more shortcuts sent.");
                    }
                }
                finally { GC.KeepAlive(shell); }
            }
            Require(!IsIconic(cover) && targets.All(t => t.Root != t.Note && t.Root != GetShellWindow()), label + ": normal window not restored above notes.");
            Console.WriteLine(label + ": ordinary window restored above both notes.");
        }

        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,System.Text.StringBuilder b,int n);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h,int cmd);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h,int cmd);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h,int attr,out int state,int len);
        static void Probe(string name, IntPtr h)
        {
            var b=new System.Text.StringBuilder(180);
            GetClassName(h,b,180);
            int state; DwmGetWindowAttribute(h,14,out state,4);
            Console.WriteLine("    "+name+" 0x"+h.ToString("x")+" / "+b+" visible="+IsWindowVisible(h)+" minimized="+IsIconic(h)+" cloak="+state+" next=0x"+GetWindow(h,2).ToString("x")+" topmost="+((GetWindowLong(h,-20)&8)!=0)+" owner="+GetWindow(h,4).ToString("x"));
        }
        private sealed class Target
        {
            public string Name;
            public IntPtr Note;
            public Pixel P;
            public IntPtr Root => GetAncestor(WindowFromPoint(P), 2); // GA_ROOT
        }

        private static IEnumerable<Target> Targets(NoteWindow note)
        {
            foreach (var label in new[] { "标记为已完成", "添加事项" })
            {
                var control = Children(note).OfType<FrameworkElement>().Single(x =>
                    AutomationProperties.GetName(x) == label && (label == "添加事项" ? x is TextBox : x is Button));
                Require(control.IsVisible && control.IsEnabled && control.IsHitTestVisible, label + " unavailable.");
                var p = control.PointToScreen(new Point(control.ActualWidth / 2, control.ActualHeight / 2));
                var hit = note.InputHitTest(note.PointFromScreen(p)) as DependencyObject;
                Require(hit != null && (hit == control || control.IsAncestorOf(hit)), label + " failed WPF hit test.");
                yield return new Target { Name = note.Title + "/" + label,
                    Note = new WindowInteropHelper(note).Handle,
                    P = new Pixel { X = (int)Math.Round(p.X), Y = (int)Math.Round(p.Y) } };
            }
        }

        private static IEnumerable<DependencyObject> Children(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                yield return child;
                foreach (var c in Children(child)) yield return c;
            }
        }

        private static void Wait(int ms)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (s,e) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
        private static void Require(bool condition, string text)
        {
            if (!condition) throw new InvalidOperationException(text);
        }
        private static uint LastInput()
        {
            var data = new InputTime { Size = (uint)Marshal.SizeOf(typeof(InputTime)) };
            return GetLastInputInfo(ref data) ? data.Tick : 0;
        }
        private static bool KeysUp()
        {
            return new[] { 0x01, 0x02, 0x10, 0x11, 0x12, 0x5B, 0x5C, 0x44, 0x4D }
                .All(k => (GetAsyncKeyState(k) & 0x8000) == 0);
        }
        private static void Toggle(string mode, object shell, bool restore)
        {
            if (mode == "shell")
            {
                ((InvokePattern)shell).Invoke();
                return;
            }
            // Only Win+D, Win+M and its matching restore Win+Shift+M.
            var keys = mode == "d" ? new ushort[] { 0x5B, 0x44 } :
                restore ? new ushort[] { 0x5B, 0x10, 0x4D } : new ushort[] { 0x5B, 0x4D };
            var input = new Input[keys.Length * 2];
            for (int i = 0; i < keys.Length; i++)
            {
                input[i] = KeyEvent(keys[i], false);
                input[input.Length - 1 - i] = KeyEvent(keys[i], true);
            }
            int size = Marshal.SizeOf(typeof(Input));
            int sent = (int)SendInput((uint)input.Length, input, size);
            if (sent == input.Length) return;
            if (sent > 0)
            {
                int held = Math.Min(sent, input.Length - sent);
                SendInput((uint)held, input.Skip(input.Length - held).ToArray(), size);
            }
            throw new InvalidOperationException("Windows rejected shortcut input.");
        }
        private static Input KeyEvent(ushort key, bool up)
        {
            var e = new Input { Kind = 1 };
            e.Payload.Keyboard.VK = key;
            e.Payload.Keyboard.Flags = (up ? 2u : 0u) | (key == 0x5B ? 1u : 0u);
            return e;
        }
        [StructLayout(LayoutKind.Sequential)] private struct Pixel { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct InputTime { public uint Size, Tick; }
        [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Kind; public Union Payload; }
        [StructLayout(LayoutKind.Explicit)] private struct Union
        {
            [FieldOffset(0)] public KeyboardInput Keyboard;
            [FieldOffset(0)] public MouseInput Padding;
        }
        [StructLayout(LayoutKind.Sequential)] private struct KeyboardInput
        {
            public ushort VK, Scan;
            public uint Flags, Time;
            public UIntPtr Extra;
        }
        [StructLayout(LayoutKind.Sequential)] private struct MouseInput
        {
            public int X, Y;
            public uint Data, Flags, Time;
            public UIntPtr Extra;
        }
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref InputTime time);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] events, int size);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Pixel p);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flag);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}

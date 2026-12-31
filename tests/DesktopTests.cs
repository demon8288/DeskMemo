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
    // Requires an idle, unlocked Windows desktop. Only the explicit "click"
    // case clicks once on a verified blank area of the desktop.
    internal static class DesktopTests
    {
        [STAThread]
        public static int Main(string[] args)
        {
            var cases = new[] { "d", "m", "shell" };
            if (args.Length < 1 || args[0] != "--exercise-desktop" || args.Length > 2 ||
                (args.Length == 2 && !cases.Contains(args[1]) && args[1] != "click"))
            {
                Console.Error.WriteLine("Usage: DesktopTests.exe --exercise-desktop [d|m|shell|click]");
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
                        n.Y = area.Top + area.Height * .22;
                        n.Title = "桌面显示测试 " + (i + 1);
                        n.Items.Add(new Todo { Text = "检查完成按钮" });
                    }
                    board.Start(false);
                    Wait(450);
                    // A note created from the menu or Ctrl+N joins the existing
                    // desktop windows after startup, before another app opens.
                    board.Add(board.Data.Notes[0]);
                    var added = board.Data.Notes.Last();
                    added.Items.Add(new Todo { Text = "新建后检查完成按钮" });
                    var addedWindow = board.Windows[added];
                    addedWindow.Rebuild();
                    Wait(250);
                    var rect = addedWindow.Bounds();
                    Require(SetWindowPos(new WindowInteropHelper(addedWindow).Handle, IntPtr.Zero,
                        mid - rect.Width / 2, area.Top + (int)(area.Height * .57), 0, 0, 0x15),
                        "Cannot position the newly added note.");
                    Wait(250);
                    var targets = board.Windows.Values.SelectMany(Targets).ToArray();
                    Require(targets.Length == 6, "Expected two controls per note.");
                    foreach (var handle in targets.Select(t => t.Note).Distinct())
                    {
                        Require(GetWindow(handle, 4) == IntPtr.Zero, "Note has a hidden owner.");
                        Require((GetWindowLong(handle, -20) & 0x40080) == 0x80,
                            "Note is not a taskbar-excluded tool window.");
                    }
                    // A small floating window can cover the new note's centre
                    // without covering either of its interactive targets.
                    var floating = new Window {
                        WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                        ShowActivated = false, ShowInTaskbar = false, Topmost = true,
                        Width = 20, Height = 20, Background = Brushes.SteelBlue
                    };
                    var cover = new Window {
                        Title = "桌面便签 · 临时测试窗口", ResizeMode = ResizeMode.CanMinimize,
                        Content = new TextBlock { Text = "正在验证显示桌面，测试结束后此窗口会自动关闭。",
                            Margin = new Thickness(20), TextWrapping = TextWrapping.Wrap },
                        WindowStartupLocation = WindowStartupLocation.CenterScreen,
                        Width = 540, Height = 260
                    };
                    try
                    {
                        floating.Show();
                        rect = addedWindow.Bounds();
                        var marker = new WindowInteropHelper(floating).Handle;
                        Require(SetWindowPos(marker, IntPtr.Zero, rect.Left + rect.Width / 2 - 10,
                            rect.Top + rect.Height / 2 - 10, 20, 20, 0x14), "Cannot position floating test window.");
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
                        var centre = new Pixel { X = rect.Left + rect.Width / 2, Y = rect.Top + rect.Height / 2 };
                        Require(GetAncestor(WindowFromPoint(centre), 2) == marker,
                            "The test window did not cover the new note's centre.");
                        foreach (var mode in cases) Exercise(mode, h, targets, board, addedWindow);
                    }
                    finally { cover.Close(); floating.Close(); }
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

        private static void Exercise(string mode, IntPtr cover, Target[] targets, Board board, NoteWindow added)
        {
            bool click = mode == "click";
            if (click) mode = "d";
            var label = click ? "Win+D and desktop click" :
                mode == "d" ? "Win+D" : mode == "m" ? "Win+M" : "Taskbar ShowDesktopButton";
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
                if (click)
                {
                    ClickBlankDesktop(ref stamp);
                    for (int i = 0; i < 15; i++)
                    {
                        Wait(160);
                        foreach (var t in targets)
                        {
                            if (t.Root == t.Note && IsWindowVisible(t.Note) && !IsIconic(t.Note)) continue;
                            Probe("expected", t.Note);
                            Probe("hit", t.Root);
                            Probe("foreground", GetForegroundWindow());
                            throw new InvalidOperationException(t.Name + " obscured after desktop click.");
                        }
                    }
                    Console.WriteLine("PASS desktop click: all controls remained usable for 2.4 seconds.");
                }
                if (mode == "d")
                {
                    var addedHandle = new WindowInteropHelper(added).Handle;
                    if (IsTopmost(addedHandle))
                    {
                        // Simulate a lost topmost style without changing focus.
                        Require(SetWindowPos(addedHandle, new IntPtr(-2), 0, 0, 0, 0, 0x13),
                            "Cannot simulate a change in the new note's Z order.");
                        Wait(420);
                        Require(targets.All(t => t.Root == t.Note), "New note did not recover its desktop position.");
                        Console.WriteLine("Win+D: new note recovered after a Z order change.");
                    }
                    board.TogglePrivacy();
                    Wait(360);
                    Require(targets.All(t => !IsWindowVisible(t.Note) && !IsTopmost(t.Note)),
                        "Privacy mode left visible or topmost windows.");
                    board.TogglePrivacy();
                    Wait(420);
                    Require(targets.All(t => t.Root == t.Note), "Notes not restored after privacy mode.");
                    Console.WriteLine("Win+D: all notes hidden and restored by privacy mode.");
                }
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
            Require(targets.All(t => !IsTopmost(t.Note)),
                label + ": a note stayed topmost after restore.");
            Console.WriteLine(label + ": ordinary window restored above all notes.");
        }

        private static bool IsTopmost(IntPtr hwnd)
        {
            return (GetWindowLong(hwnd, -20) & 8) != 0;
        }

        private static bool EmptyDesktopAt(Pixel p)
        {
            var w = WindowFromPoint(p);
            var name = new System.Text.StringBuilder(64);
            GetClassName(w, name, name.Capacity);
            if (name.ToString() != "SysListView32" ||
                FindWindowEx(GetAncestor(w, 2), IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero)
                return false;
            var element = AutomationElement.FromPoint(new Point(p.X, p.Y));
            return element != null && element.Current.ControlType == ControlType.List &&
                element.Current.NativeWindowHandle == w.ToInt32();
        }

        private static void ClickBlankDesktop(ref uint stamp)
        {
            Pixel original;
            Require(GetCursorPos(out original), "Cannot locate pointer.");
            var area = Forms.Screen.PrimaryScreen.WorkingArea;
            for (int i = 0; i < 12; i++)
            {
                var p = new Pixel { X = area.Left + area.Width / 2 + 20 * i,
                    Y = area.Top + area.Height / 2 };
                if (!EmptyDesktopAt(p)) continue;
                Require(KeysUp() && stamp != 0 && stamp == LastInput(), "Input changed before desktop click.");
                Require(SetCursorPos(p.X, p.Y), "Cannot position pointer.");
                try
                {
                    stamp = LastInput();
                    Pixel current;
                    Require(EmptyDesktopAt(p) && KeysUp() && stamp == LastInput() &&
                        GetCursorPos(out current) && current.Equals(p), "Desktop click cancelled.");
                    var events = new Input[2];
                    events[0].Payload.Padding.Flags = 2;
                    events[1].Payload.Padding.Flags = 4;
                    int size = Marshal.SizeOf(typeof(Input));
                    uint sent = SendInput(2, events, size);
                    if (sent == 1) SendInput(1, new[] { events[1] }, size);
                    Require(sent == 2, "Windows rejected the desktop click.");
                    Wait(80);
                }
                finally
                {
                    Pixel current;
                    if (GetCursorPos(out current) && current.Equals(p)) SetCursorPos(original.X, original.Y);
                    stamp = LastInput();
                }
                return;
            }
            throw new InvalidOperationException("No confirmed blank desktop point. No click sent.");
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
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Pixel point);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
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

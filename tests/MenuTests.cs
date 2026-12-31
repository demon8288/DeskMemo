using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace DeskNotes
{
    internal static class MenuTests
    {
        const string Hide = "演示模式 · 隐藏全部便签";
        const string Update = "检查更新";
        static readonly string run = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "Run-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        static int passed;

        static void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("FAIL " + name);
            Console.WriteLine("PASS " + ++passed + " " + name);
        }

        static void Pump(int milliseconds = 0)
        {
            var frame = new DispatcherFrame();
            if (milliseconds == 0)
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                    new Action(() => frame.Continue = false));
            else
            {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
                timer.Tick += (s, e) => { timer.Stop(); frame.Continue = false; };
                timer.Start();
            }
            Dispatcher.PushFrame(frame);
        }

        static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T) yield return (T)child;
                foreach (var nested in Visuals<T>(child)) yield return nested;
            }
        }

        static Button ButtonNamed(DependencyObject root, string name)
        {
            return Visuals<Button>(root).Single(b => AutomationProperties.GetName(b) == name);
        }

        static Rect Bounds(FrameworkElement child, FrameworkElement parent)
        {
            return new Rect(child.TranslatePoint(new Point(), parent), child.RenderSize);
        }

        static void Capture(FrameworkElement view, string name)
        {
            view.UpdateLayout();
            var dpi = VisualTreeHelper.GetDpi(view);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth * dpi.DpiScaleX),
                (int)Math.Ceiling(view.ActualHeight * dpi.DpiScaleY),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(view);
            var pixels = new int[bitmap.PixelWidth * bitmap.PixelHeight];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
            if (pixels.Count(p => (p >> 24) != 0) < pixels.Length / 3)
                throw new InvalidOperationException("Empty screenshot: " + name);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var output = File.Open(Path.Combine(run, name + ".png"), FileMode.CreateNew))
                png.Save(output);
        }

        static void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            Pump();
        }

        static ContextMenu OpenMenu(NoteWindow window)
        {
            Click(ButtonNamed(window, "便签菜单"));
            var menu = (ContextMenu)typeof(NoteWindow).GetField("popup",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
            Check(menu.IsOpen && menu.IsVisible, "ellipsis opens note menu");
            return menu;
        }

        static void Choose(ContextMenu menu, string name)
        {
            var item = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == name);
            menu.IsOpen = false;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            Pump();
        }

        static bool HasBrand(string text)
        {
            return text != null && text.Contains(AppInfo.Name) && text.Contains(AppInfo.DisplayVersion);
        }

        static void NoteMenu(Board board, NoteWindow window)
        {
            var menu = OpenMenu(window);
            var commands = menu.Items.OfType<MenuItem>().Select(item => item.Header as string).ToList();
            Check(new[] { "新建便签", "修改标题", "便签颜色", "便签透明度", "字号（所有便签）", "按内容调整高度",
                "已完成记录", "演示模式 · 隐藏全部", "删除此便签" }.All(commands.Contains),
                "shared size menu and all prior note actions are available");
            var label = Visuals<TextBlock>(menu).Single(t => HasBrand(t.Text));
            var update = ButtonNamed(menu, Update);
            Pump(280); // Let the system menu opening animation finish before capturing the popup.
            var text = Bounds(label, menu);
            var button = Bounds(update, menu);
            var first = Visuals<TextBlock>(menu).First(t => t.Text == "新建便签");
            Check(Math.Abs(Bounds(first, menu).Left - text.Left) <= 1 &&
                Visuals<Image>(menu).Any(i => i.IsVisible && i.Source != null &&
                    Bounds(i, menu).Right < text.Left && Bounds(i, menu).IntersectsWith(
                        new Rect(0, text.Top, text.Left, text.Height))),
                "footer logo present and text left-aligned with menu commands");
            Check(label.IsVisible && update.IsVisible && update.IsEnabled && text.Width > 0 &&
                text.Right <= button.Left && button.Right <= menu.ActualWidth + 1 &&
                button.Top <= text.Top && text.Bottom <= button.Bottom + 1,
                "note footer has a visible product, version and separate update button");
            Capture((FrameworkElement)PresentationSource.FromVisual(menu).RootVisual, "note-menu");
            Choose(menu, "新建便签");
            Check(board.Windows.Count == 2, "create note from existing menu command");

            // Exercise the footer with a local callback only. Never invoke the live update command.
            int requests = 0;
            var test = new ContextMenu { PlacementTarget = ButtonNamed(window, "便签菜单") };
            MenuBrand.AddNote(test, () => requests++);
            test.IsOpen = true;
            Pump();
            Click(ButtonNamed(test, Update));
            Check(requests == 1 && !test.IsOpen, "note update invokes stub once and closes popup");
        }

        static void Notes()
        {
            var folder = Path.Combine(run, "Data");
            using (var board = new Board(new Store(folder)))
            {
                var note = board.Data.Notes.Single();
                note.Items.Add(new Todo { Text = "制作 Excel 课件", Pinned = true });
                note.Items.Add(new Todo { Text = "准备课堂练习" });
                note.Items.Add(new Todo { Text = "核对参考答案" });
                board.Start(false);
                Pump();
                var window = board.Windows[note];
                var hide = ButtonNamed(window, Hide);
                var more = ButtonNamed(window, "便签菜单");
                var left = Bounds(hide, window);
                var right = Bounds(more, window);
                var dash = hide.Content as Border;
                Check(dash != null && dash.ActualWidth >= 10 && dash.ActualHeight > 0 &&
                    dash.ActualHeight <= 3 && dash.Background != null, "hide control renders a short horizontal line");
                Check(hide.IsVisible && hide.IsEnabled && (string)hide.ToolTip == Hide &&
                    left.Right <= right.Left + 1 && Math.Abs(left.Top - right.Top) <= 1 &&
                    Math.Abs(left.Width - right.Width) <= 1 && Math.Abs(left.Height - right.Height) <= 1,
                    "hide button to left of menu with matching hit area and unambiguous tooltip");
                Capture(window, "note");
                NoteMenu(board, window);

                window.Width = window.MinWidth;
                Pump();
                Choose(OpenMenu(window), "修改标题");
                var editor = Visuals<TextBox>(window).Single(t => t.IsVisible && t.MaxLength == 64);
                editor.Text = "这是用来检验标题栏在最窄宽度下能否留出拖动区域的便签";
                Check(Bounds(editor, window).Right <= Bounds(hide, window).Left &&
                    editor.ActualWidth > 100, "narrow rename field stays clear of both buttons");
                window.CommitEditors();
                Pump();
                var title = Visuals<TextBlock>(window).Single(t => t.Text == note.Title);
                Check(title.IsVisible && title.IsHitTestVisible && title.ActualWidth > 100 &&
                    title.TextTrimming == TextTrimming.CharacterEllipsis &&
                    Bounds(title, window).Right <= Bounds(hide, window).Left,
                    "long title retains a draggable area and truncates before controls");
                Capture(window, "narrow");

                var draft = Visuals<TextBox>(window).Single(t => AutomationProperties.GetName(t) == "添加事项");
                const string draftText = "整理课堂反馈";
                draft.Text = draftText;
                Click(hide);
                var saved = new Store(folder).Load();
                Check(board.IsHidden && board.Windows.Values.All(w => !w.IsVisible) && saved.PrivateMode &&
                    saved.Notes[0].Items.Last().Text == draftText && saved.Notes[0].Title == note.Title,
                    "one click hides all notes and persists title, unfinished input and presentation state");
                Click(hide);
                Check(board.IsHidden && board.Windows.Values.All(w => !w.IsVisible),
                    "a duplicate hide command never reopens notes during a presentation");
                board.TogglePrivacy();
                Pump();
                Check(board.Windows.Values.All(w => w.IsVisible), "tray action restores both notes");
                var other = board.Windows.Values.Single(w => w != window);
                using (var locked = new FileStream(Path.Combine(folder, "notes.json"),
                    FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Click(ButtonNamed(other, Hide));
                    Check(board.Failure != null && board.IsHidden && board.Windows.Values.All(w => !w.IsVisible),
                        "save failure does not expose content when hiding from the second note");
                }
                Check(board.Flush() && board.Failure == null && new Store(folder).Load().PrivateMode,
                    "presentation state can be saved after the file lock is released");
                board.TogglePrivacy();
                Pump();
                Choose(OpenMenu(other), "演示模式 · 隐藏全部");
                Check(board.IsHidden && board.Windows.Values.All(w => !w.IsVisible),
                    "original presentation command still hides every note");
            }
        }

        static void Tray()
        {
            int requests = 0;
            using (var menu = new Forms.ContextMenuStrip())
            using (var icon = Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location))
            using (var font = new Drawing.Font("Microsoft YaHei UI", 10f))
            {
                menu.Font = font;
                menu.ShowImageMargin = true;
                // A single regular item supplies the native tray menu's text column.
                var first = menu.Items.Add("新建便签");
                int firstLeft = -1;
                var renderer = new Forms.ToolStripProfessionalRenderer();
                renderer.RenderItemText += (s, e) => {
                    if (e.Item == first) firstLeft = first.Bounds.Left + e.TextRectangle.Left;
                };
                menu.Renderer = renderer;
                MenuBrand.AddTray(menu, icon, () => requests++);
                var host = menu.Items.OfType<Forms.ToolStripControlHost>().Single();
                var label = host.Control.Controls.OfType<Forms.Label>().Single(l => HasBrand(l.Text));
                var button = host.Control.Controls.OfType<Forms.Button>().Single(b => b.AccessibleName == Update);
                menu.Show(new Drawing.Point(20, 20));
                Pump();
                Check(label.Visible && button.Visible && button.Enabled && label.Right <= button.Left &&
                    button.Right <= host.Control.Width && button.Text == Update,
                    "tray footer shows product name, version and separate update action");
                using (var bitmap = new Drawing.Bitmap(menu.Width, menu.Height))
                {
                    menu.DrawToBitmap(bitmap, menu.ClientRectangle);
                    bitmap.Save(Path.Combine(run, "tray-footer.png"), Drawing.Imaging.ImageFormat.Png);
                }
                Check(firstLeft >= 0 && Math.Abs(firstLeft - (host.Bounds.Left + label.Left)) <= 4 * menu.DeviceDpi / 96.0,
                    "tray product name follows the menu text column");
                button.PerformClick();
                Pump();
                Check(requests == 1 && !menu.Visible, "tray update invokes stub once and closes popup");
            }
        }

        [STAThread]
        public static int Main()
        {
            Directory.CreateDirectory(run);
            Console.WriteLine(run);
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                var assembly = Assembly.GetExecutingAssembly();
                Check(AppInfo.Name == "查哥便签贴" &&
                    assembly.GetCustomAttribute<AssemblyProductAttribute>().Product == AppInfo.Name &&
                    AppInfo.DisplayVersion == "v" + assembly.GetName().Version.ToString(3),
                    "brand uses current assembly version");
                Notes();
                Tray();
                return 0;
            }
            catch (Exception ex) { Console.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
    }
}

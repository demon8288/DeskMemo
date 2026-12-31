using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DeskNotes
{
    internal static class FeatureTests
    {
        static readonly string run = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "Run-" + Guid.NewGuid().ToString("N").Substring(0,8));
        static int passed;

        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception("FAIL " + message);
            Console.WriteLine("PASS " + ++passed + " " + message);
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
                timer.Tick += (s,e) => { timer.Stop(); frame.Continue = false; };
                timer.Start();
            }
            Dispatcher.PushFrame(frame);
        }

        static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent,i);
                if (child is T) yield return (T)child;
                foreach (var nested in Children<T>(child)) yield return nested;
            }
        }

        static Button ActionButton(Window win, string name, int index = 0)
        {
            return Children<Button>(win).Where(b => AutomationProperties.GetName(b) == name).ElementAt(index);
        }

        static void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            Pump();
        }

        static ContextMenu OpenNoteMenu(NoteWindow win)
        {
            Click(ActionButton(win,"便签菜单"));
            return (ContextMenu)typeof(NoteWindow).GetField("popup",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(win);
        }

        static Slider TransparencySlider(ContextMenu menu, out MenuItem reset)
        {
            var option = menu.Items.OfType<MenuItem>().Single(m => (string)m.Header == "便签透明度");
            option.IsSubmenuOpen = true;
            Pump(200);
            reset = (MenuItem)option.Items[1];
            var panel = (StackPanel)((MenuItem)option.Items[0]).Header;
            return panel.Children.OfType<Slider>().Single();
        }

        static T OpenWindow<T>() where T : Window
        {
            return Application.Current.Windows.OfType<T>().SingleOrDefault(w => w.IsVisible);
        }

        static void Press(Window window, string name)
        {
            Click((Button)((FrameworkElement)window.Content).FindName(name));
        }

        static void Capture(Window window, string name)
        {
            Pump();
            window.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * 1.5),
                (int)Math.Ceiling(window.ActualHeight * 1.5),144,144,PixelFormats.Pbgra32);
            bmp.Render(window);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using (var file = File.Create(Path.Combine(run, name + ".png"))) png.Save(file);
        }

        static void CheckRows(NoteWindow win, params string[] order)
        {
            Check(Children<Border>(win).Where(r => r.Tag is Todo).Select(r => ((Todo)r.Tag).Text)
                .SequenceEqual(order), "display order " + string.Join(", ", order));
        }

        static void CheckAutoHeight(NoteWindow window)
        {
            Pump(160);
            var scroll = Children<ScrollViewer>(window).Single(v => v.Content is StackPanel);
            var rows = (StackPanel)scroll.Content;
            var last = (Border)rows.Children[rows.Children.Count - 1];
            var bottom = last.TranslatePoint(new Point(0,last.ActualHeight),scroll).Y;
            Console.WriteLine("layout {0}, height {1}, extent {2}, viewport {3}, last row bottom {4}",
                window.SizeToContent,window.ActualHeight,scroll.ExtentHeight,scroll.ViewportHeight,bottom);
            Check(scroll.ExtentHeight > 0 && scroll.ScrollableHeight <= 1 &&
                bottom <= scroll.ActualHeight + 1 && last.ActualHeight > 0, "automatic height displays full last row");
        }

        static Rect Bounds(FrameworkElement element, Border row)
        {
            return element.TransformToAncestor(row).TransformBounds(new Rect(element.RenderSize));
        }

        static void CheckOrderLayout(NoteWindow window, double size)
        {
            CheckAutoHeight(window);
            foreach (var row in Children<Border>(window).Where(r => r.Tag is Todo))
            {
                var item = (Todo)row.Tag;
                var grip = Children<Thumb>(row).Single(t => AutomationProperties.GetName(t) == "拖动排序");
                var text = Children<TextBox>(row).Single();
                var buttons = Children<Button>(row).ToArray();
                var star = buttons.Single(b => AutomationProperties.GetName(b) ==
                    (item.Pinned ? "取消置顶" : "重要事项置顶"));
                var clock = buttons.Single(b => AutomationProperties.GetName(b) ==
                    (item.DueUtc.HasValue ? "修改到期提醒" : "设置到期提醒"));
                var done = buttons.Single(b => AutomationProperties.GetName(b) == "标记为已完成");
                var parts = new FrameworkElement[] { grip, star, text, clock, done };
                var rects = parts.Select(p => Bounds(p, row)).ToArray();
                Check(grip.IsEnabled && grip.IsHitTestVisible && text.FontSize == size &&
                    parts.All(p => p.IsVisible) && rects.All(r => r.Width > 0 && r.Height > 0 &&
                        r.Left >= -1 && r.Right <= row.ActualWidth + 1 &&
                        r.Top >= -1 && r.Bottom <= row.ActualHeight + 1) &&
                    rects.Zip(rects.Skip(1), (a,b) => a.Right <= b.Left + 1).All(ok => ok),
                    "grip, star, text, clock and checkbox fit in order: " + item.Text);
                if (!item.DueUtc.HasValue) continue;
                var when = item.DueUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                var due = buttons.Single(b => b.Content as string == when);
                var date = Bounds(due, row);
                var label = Children<TextBlock>(due).Single(t => t.Text == when);
                var natural = new TextBlock { Text = when, FontSize = label.FontSize,
                    FontFamily = label.FontFamily, FontWeight = label.FontWeight };
                TextOptions.SetTextFormattingMode(natural, TextOptions.GetTextFormattingMode(label));
                natural.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Check(text.LineCount > 1 && due.IsVisible && label.ActualWidth + 1 >= natural.DesiredSize.Width &&
                    date.Width + 1 >= natural.DesiredSize.Width && date.Left >= -1 &&
                    date.Right <= row.ActualWidth + 1 && date.Bottom <= row.ActualHeight + 1 &&
                    rects.All(r => Rect.Intersect(date, r).Width <= 1 || Rect.Intersect(date, r).Height <= 1),
                    "wrapped large text and complete reminder date fit without overlap");
            }
        }

        static void OrderView(string folder)
        {
            using (var board = new Board(new Store(folder)))
            {
                var note = board.Data.Notes.Single();
                note.Title = "课程备课";
                var items = new[] { "制作 Excel 课件", "准备课堂练习", "确认培训时间",
                    "整理学员反馈", "校对参考答案", "录制演示视频" }.Select(s => new Todo { Text = s }).ToArray();
                note.Items.AddRange(items);
                board.Start(false);
                Pump();
                var window = board.Windows[note];
                Click(ActionButton(window, "重要事项置顶", 4));
                Click(ActionButton(window, "重要事项置顶", 2));
                Click(ActionButton(window, "重要事项置顶", 0));
                CheckRows(window, items[4].Text, items[2].Text, items[0].Text, items[1].Text, items[3].Text, items[5].Text);
                CheckOrderLayout(window, 17);
                Capture(window, "order-note");
                Click(ActionButton(window, "取消置顶", 1));
                CheckRows(window, items[4].Text, items[0].Text, items[1].Text, items[2].Text, items[3].Text, items[5].Text);
                Click(ActionButton(window, "重要事项置顶", 1));
                CheckRows(window, items[4].Text, items[0].Text, items[2].Text, items[1].Text, items[3].Text, items[5].Text);
                window.Width = window.MinWidth;
                board.SetTextSize(NoteTextSize.Large);
                var editor = Children<TextBox>(window).Single(t => t.Text == items[4].Text);
                editor.Text = "校对 Excel 课堂练习参考答案";
                Check(board.SetReminder(note, items[4], DateTime.Today.AddDays(1).AddHours(9).ToUniversalTime()),
                    "set due time on first starred row");
                CheckOrderLayout(window, 20);
                Capture(window, "order-narrow");
            }
        }

        static void NoteActions(string folder)
        {
            using (var board = new Board(new Store(folder)))
            {
                board.Start(false);
                var note = board.Data.Notes.Single();
                var win = board.Windows[note];
                var input = Children<TextBox>(win).Single(t => AutomationProperties.GetName(t) == "添加事项");
                foreach (string s in new[] { "制作 Excel 课件", "准备课堂练习", "核对参考答案", "录制演示视频" })
                {
                    input.Text = s;
                    win.FinishDraft();
                    Pump();
                }
                var original = note.Items.ToArray();
                Click(ActionButton(win,"重要事项置顶",2));
                Click(ActionButton(win,"重要事项置顶",0));
                CheckRows(win,original[2].Text,original[0].Text,original[1].Text,original[3].Text);
                Click(ActionButton(win,"取消置顶",1));
                CheckRows(win,original[2].Text,original[0].Text,original[1].Text,original[3].Text);
                Check(note.Items.SequenceEqual(original) && original[2].Pinned && !original[0].Pinned,
                    "unpinning the second star preserves the first and the stored task order");
                Click(ActionButton(win,"设置到期提醒"));
                var editor = OpenWindow<ReminderEditor>();
                Check(editor != null, "open reminder editor from clock");
                Press(editor,"Tomorrow");
                Press(editor,"Save");
                var task = original[2];
                Check(task.DueUtc == DateTime.Today.AddDays(1).AddHours(9).ToUniversalTime() &&
                    OpenWindow<ReminderEditor>() == null, "persist local date from editor");
                CheckAutoHeight(win);
                Capture(win,"desktop-note");
                var menu = OpenNoteMenu(win);
                var slider = TransparencySlider(menu,out var reset);
                Check(slider.IsVisible && slider.Value == 0, "visible transparency slider, opaque default");
                slider.Value = 45;
                Pump();
                Check(note.Transparency == 45 && Children<Grid>(win).Any(g => Math.Abs(g.Opacity - .55) < .001)
                    && win.Opacity == 1 && board.Flush(), "only paper fades");
                reset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, reset));
                Check(note.Transparency == 0 && slider.Value == 0, "reset transparency");
                slider.Value = Note.MaxTransparency;
                menu.IsOpen = false;
                board.Add();
                Pump();
                var other = board.Data.Notes[1];
                Check(other.Transparency == Note.MaxTransparency && Children<Grid>(board.Windows[other])
                    .Any(g => Math.Abs(g.Opacity - .4) < .001), "tray note inherits current paper transparency");
                menu = OpenNoteMenu(board.Windows[other]);
                slider = TransparencySlider(menu,out _);
                slider.Value = 25;
                menu.IsOpen = false;
                Check(note.Transparency == Note.MaxTransparency && other.Transparency == 25,
                    "changing a new note leaves the source unchanged");
                menu = OpenNoteMenu(win);
                var create = menu.Items.OfType<MenuItem>().Single(m => (string)m.Header == "新建便签");
                create.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,create));
                menu.IsOpen = false;
                Pump();
                Check(board.Data.Notes.Count == 3 && board.Data.Notes[2].Transparency == note.Transparency &&
                    board.Data.Notes[2].Items.Count == 0 && board.Flush(),
                    "note menu copies source transparency instead of latest adjustment");
                Check(!board.SetReminder(note,task,DateTime.UtcNow.AddMinutes(-1)) &&
                    !board.SetReminder(note,task,DateTime.Now.AddHours(2)), "reject past and non-UTC dates");
                using (var locked = new FileStream(Path.Combine(folder,"notes.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Check(!board.SetReminder(note,task,null) && task.DueUtc.HasValue, "failed cancel preserves reminder");
                }
                Check(board.Flush(), "recover from write failure");
                var longTask = new Todo { Text = "演示：使用 Excel 进行跨工作表数据分析，核对汇总表中的应收金额" };
                other.Items.Add(longTask);
                board.Windows[other].Rebuild();
                CheckAutoHeight(board.Windows[other]);
                Capture(board.Windows[other],"long-plain");
                board.SetReminder(other,longTask,DateTime.UtcNow.AddDays(2));
                CheckAutoHeight(board.Windows[other]);
                Capture(board.Windows[other],"long");
            }

            using (var board = new Board(new Store(folder)))
            {
                board.Start(false);
                Pump();
                var note = board.Data.Notes[0];
                var win = board.Windows[note];
                Check(note.Transparency == Note.MaxTransparency && note.Items[2].Pinned &&
                    note.Items[2].DueUtc.HasValue && board.Data.Notes[1].Transparency == 25, "restart retains all settings");
                board.Add();
                Check(board.Data.Notes.Last().Transparency == 25, "tray remembers last manual adjustment after restart");
                var menu = OpenNoteMenu(board.Windows[board.Data.Notes.Last()]);
                TransparencySlider(menu,out var reset);
                reset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,reset));
                menu.IsOpen = false;
                board.Add();
                Check(board.Data.Notes.Last().Transparency == 0 && note.Transparency == Note.MaxTransparency &&
                    board.Data.Notes[1].Transparency == 25, "reset makes future tray notes opaque without changing existing notes");
                Click(ActionButton(win,"修改到期提醒"));
                Press(OpenWindow<ReminderEditor>(),"Remove");
                Check(!note.Items[2].DueUtc.HasValue && OpenWindow<ReminderEditor>() == null, "editor clears reminder");
                var other = board.Data.Notes[1];
                var second = board.Windows[other];
                Click(ActionButton(second,"修改到期提醒"));
                var field = Children<TextBox>(second).Single(t => t.Text == other.Items[0].Text);
                var cancel = field.ContextMenu.Items.OfType<MenuItem>().Single(i => (string)i.Header == "取消提醒");
                cancel.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, cancel));
                Pump();
                Check(!other.Items[0].DueUtc.HasValue && OpenWindow<ReminderEditor>() == null,
                    "context cancellation closes stale editor");
                Click(ActionButton(win,"取消置顶"));
                CheckRows(win,note.Items.Select(t => t.Text).ToArray());
                Click(ActionButton(win,"设置到期提醒"));
                board.Complete(note,note.Items[0]);
                Check(OpenWindow<ReminderEditor>() == null, "completion closes editor");
                board.EditReminder(note,note.Items[0]);
                board.RemoveItem(note,note.Items[0]);
                Check(OpenWindow<ReminderEditor>() == null, "removal closes editor");
            }
        }

        static void Reminders(string folder)
        {
            using (var board = new Board(new Store(folder)))
            {
                var note = board.Data.Notes.Single();
                var task = new Todo { Text = "发送培训通知" };
                note.Items.Add(task);
                board.Start(false);
                Pump();
                Check(board.SetReminder(note,task,DateTime.UtcNow.AddMilliseconds(400))
                    && OpenWindow<ReminderWindow>() == null, "no early alert");
                Pump(1500);
                var alert = OpenWindow<ReminderWindow>();
                Check(alert != null && alert.Item == task && alert.Topmost && !alert.ShowActivated,
                    "real timer opens non-activating popup");
                Capture(alert,"reminder");
                Press(alert,"Snooze");
                Check(OpenWindow<ReminderWindow>() == null && task.DueUtc > DateTime.UtcNow.AddMinutes(9.9)
                    && task.DueUtc <= DateTime.UtcNow.AddMinutes(10), "snooze for ten minutes");
                board.EditReminder(note,task);
                board.SetReminder(note,task,DateTime.UtcNow.AddMilliseconds(400));
                board.TogglePrivacy();
                Pump(1400);
                Check(OpenWindow<ReminderEditor>() == null && OpenWindow<ReminderWindow>() == null
                    && task.DueUtc <= DateTime.UtcNow, "presentation suppresses scheduled popup and closes editor");
                board.TogglePrivacy();
                Pump();
                Check(OpenWindow<ReminderWindow>()?.Item == task, "catch up when presentation ends");
                board.TogglePrivacy();
                Check(OpenWindow<ReminderWindow>() == null && task.DueUtc.HasValue, "hide open popup without acknowledging");
            }

            using (var board = new Board(new Store(folder)))
            {
                board.Start(false);
                Pump();
                Check(board.IsHidden && OpenWindow<ReminderWindow>() == null, "hidden restart suppresses overdue alert");
                var note = board.Data.Notes.Single();
                var older = new Todo { Text = "核对培训名单", DueUtc = DateTime.UtcNow.AddMinutes(-3) };
                note.Items.Add(older);
                board.Windows[note].Rebuild();
                board.TogglePrivacy();
                Pump();
                var alert = OpenWindow<ReminderWindow>();
                Check(alert?.Item == older && Children<TextBlock>(alert).Any(t => t.Text.Contains("另有 1 条")),
                    "only one alert, oldest first and remaining count");
                using (var locked = new FileStream(Path.Combine(folder,"notes.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Press(alert,"Acknowledge");
                    Check(older.DueUtc.HasValue && alert.IsVisible && board.Failure != null,
                        "acknowledge failure preserves popup and due time");
                }
                Press(alert,"Acknowledge");
                Check(!older.DueUtc.HasValue && OpenWindow<ReminderWindow>()?.Item == note.Items[0]
                    && board.Failure == null, "acknowledge advances to next without completing task");
            }
            using (var board = new Board(new Store(folder)))
            {
                board.Start(false);
                Pump();
                var note = board.Data.Notes.Single();
                Check(OpenWindow<ReminderWindow>()?.Item == note.Items[0] && !note.Items[1].DueUtc.HasValue,
                    "restart catches up only unacknowledged alerts");
                board.Complete(note,note.Items[0]);
                Pump();
                Check(OpenWindow<ReminderWindow>() == null, "completion immediately retires active popup");
                board.Restore(board.Data.History.Single());
                Check(!note.Items[0].DueUtc.HasValue, "restore does not replay past reminders");
                board.SetReminder(note,note.Items[0],DateTime.UtcNow.AddMilliseconds(500));
                board.RemoveNote(note);
                Pump(1200);
                Check(OpenWindow<ReminderWindow>() == null, "removed note has no reminders");
            }
        }

        [STAThread]
        public static int Main()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Directory.CreateDirectory(run);
            Console.WriteLine(run);
            try
            {
                OrderView(Path.Combine(run,"Order"));
                NoteActions(Path.Combine(run,"Notes"));
                Reminders(Path.Combine(run,"Reminders"));
                return 0;
            }
            catch (Exception ex) { Console.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
    }
}

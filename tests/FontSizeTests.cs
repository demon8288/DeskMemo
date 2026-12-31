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

namespace DeskNotes
{
    internal static class FontSizeTests
    {
        static readonly string run = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "Run-" + Guid.NewGuid().ToString("N"));
        // Keep fixture order independent of the application's sorting and of object replacements on restore.
        static readonly Dictionary<string, string[]> expectedOrder = new Dictionary<string, string[]>();
        static int passed;

        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception("FAIL " + message);
            Console.WriteLine("PASS " + ++passed + " " + message);
        }

        static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        static void Capture(FrameworkElement view, string name)
        {
            view.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth * 1.5),
                (int)Math.Ceiling(view.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
            bitmap.Render(view);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Open(Path.Combine(run, name + ".png"), FileMode.CreateNew))
                png.Save(file);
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

        static void Click(NoteWindow window, string name)
        {
            var button = Visuals<Button>(window).Single(b => AutomationProperties.GetName(b) == name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            Pump();
        }

        static void SizeMenu(NoteWindow window, string current, string choose = null, bool capture = false)
        {
            Click(window, "便签菜单");
            var menu = (ContextMenu)typeof(NoteWindow).GetField("popup",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
            var sizes = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "字号（所有便签）");
            var options = sizes.Items.OfType<MenuItem>().ToArray();
            Check(menu.IsOpen && options.Select(m => m.Header as string).SequenceEqual(new[] { "小", "标准", "大" })
                && options.Single(m => m.IsChecked).Header as string == current,
                window.Title + " has three shared sizes, checked " + current);
            if (capture)
            {
                sizes.IsSubmenuOpen = true;
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
                timer.Tick += (s, e) => { timer.Stop(); frame.Continue = false; };
                timer.Start();
                Dispatcher.PushFrame(frame);
                Check(options.All(m => m.IsVisible), "size submenu renders all three choices");
                Capture((FrameworkElement)PresentationSource.FromVisual(options[0]).RootVisual, "font-menu");
            }
            menu.IsOpen = false;
            if (choose != null)
            {
                var option = options.Single(m => m.Header as string == choose);
                option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, option));
            }
            Pump();
        }

        static IEnumerable<Border> Rows(NoteWindow window)
        {
            return Visuals<Border>(window).Where(row => row.Tag is Todo);
        }

        static TextBox Editor(NoteWindow window, Todo task)
        {
            return Visuals<TextBox>(Rows(window).Single(row => row.Tag == task)).Single();
        }

        static TextBox Input(NoteWindow window)
        {
            return Visuals<TextBox>(window).Single(t => AutomationProperties.GetName(t) == "添加事项");
        }

        static bool Styled(Border row, int size)
        {
            var task = (Todo)row.Tag;
            var field = Visuals<TextBox>(row).Single();
            var color = task.Pinned ? Color.FromRgb(0xC1, 0x1F, 0x28) : Color.FromRgb(0x20, 0x23, 0x27);
            return field.Text == task.Text && field.FontSize == size &&
                field.FontWeight == (task.Pinned ? FontWeights.Bold : FontWeights.Normal) &&
                ((SolidColorBrush)field.Foreground).Color == color;
        }

        static void CheckRows(Board board, int size, string stage)
        {
            Pump();
            Check(board.Windows.Count == board.Data.Notes.Count && board.Windows.Count > 0 &&
                board.Windows.All(pair => {
                    var rows = Rows(pair.Value).ToArray();
                    return rows.Length == pair.Key.Items.Count && rows.Select(r => ((Todo)r.Tag).Id)
                        .SequenceEqual(expectedOrder[pair.Key.Id]) && rows.All(row => Styled(row, size));
                }), stage + " - all rows share size " + size + " and match star, text and order");
        }

        static void Run(string folder)
        {
            using (var board = new Board(new Store(folder)))
            {
                var a = board.Data.Notes.Single();
                var b = board.Data.AddNote();
                a.Title = "课程备课";
                b.Title = "日常工作";
                var urgent = new Todo { Text = "校对参考答案", Pinned = true, DueUtc = DateTime.UtcNow.AddDays(1) };
                var normal = new Todo { Text = "整理培训计划" };
                var practice = new Todo { Text = "准备课堂练习" };
                var slides = new Todo { Text = "制作 Excel 课件" };
                a.Items.Add(practice);
                a.Items.Add(slides);
                a.Items.Add(urgent);
                b.Items.Add(normal);
                expectedOrder[a.Id] = new[] { urgent.Id, practice.Id, slides.Id };
                expectedOrder[b.Id] = new[] { normal.Id };
                board.Start(false);
                var first = board.Windows[a];
                var second = board.Windows[b];
                second.Width = second.MinWidth;
                CheckRows(board, 17, "first start");

                var editor = Editor(second, normal);
                const string revised = "整理培训计划并核对分组练习素材和答疑时间";
                editor.Text = revised;
                editor.Select(2, 4);
                SizeMenu(first, "标准", "大");
                CheckRows(board, 20, "choose large from first note");
                Capture(first, "font-note");
                Check(Editor(second, normal) == editor && editor.Text == revised && editor.SelectedText == "培训计划"
                    && editor.LineCount > 1, "editing control, text and selection survive reflow in a narrow note");
                Check(Visuals<TextBlock>(first).Single(t => t.Text == a.Title).FontSize == 21 &&
                    Visuals<Button>(first).Single(t => t.Content as string ==
                        urgent.DueUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")).FontSize == 13 &&
                    Input(first).FontSize == 16 && Input(second).FontSize == 16,
                    "title, due time and compose fields keep their sizes");
                first.Conceal();
                SizeMenu(second, "大", "标准");
                Check(!first.IsVisible, "changing size leaves the hidden note hidden");
                first.Present();
                CheckRows(board, 17, "reopen hidden note");
                SizeMenu(first, "标准", "大");

                Click(first, "取消置顶");
                expectedOrder[a.Id] = new[] { practice.Id, slides.Id, urgent.Id };
                Check(!urgent.Pinned && Rows(first).Last().Tag == urgent, "unpin returns item to original position");
                CheckRows(board, 20, "unpin restores gray regular text");
                Click(second, "重要事项置顶");
                Check(normal.Pinned && !urgent.Pinned, "pin affects only the selected task");
                SizeMenu(second, "大", "小", true);
                CheckRows(board, 15, "choose small from second note");

                board.Add(a);
                Pump();
                var third = board.Windows[board.Data.Notes.Last()];
                Input(third).Text = "新建待办";
                third.FinishDraft();
                expectedOrder[third.Note.Id] = new[] { third.Note.Items.Single().Id };
                CheckRows(board, 15, "new note and submitted draft");
                Check(board.Complete(a, urgent), "complete starred test item after unpinning");
                SizeMenu(second, "小", "大");
                board.Restore(board.Data.History.Single());
                urgent = a.Items.Single(item => item.Id == urgent.Id);
                CheckRows(board, 20, "undo completion after changing size");
                Check(board.Complete(a, urgent) && board.Complete(b, normal), "complete two items");
                board.RemoveNote(b);
                SizeMenu(third, "大", "小");
                Check(board.RestoreHistory(board.Data.History.ToArray()), "batch restore including deleted source");
                CheckRows(board, 15, "restore uses current size, including rebuilt note");

                Check(board.Flush(), "saved before lock");
                using (var locked = File.Open(Path.Combine(folder, "notes.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    SizeMenu(first, "小", "大");
                    Check(!board.Flush() && board.Failure != null, "locked save reports failure");
                    CheckRows(board, 20, "pending size retained across save failure");
                }
                Check(board.Flush() && board.Failure == null, "retry size change after unlocking");
            }

            using (var board = new Board(new Store(folder)))
            {
                board.Start(false);
                CheckRows(board, 20, "restart");
                Check(board.Data.Notes.SelectMany(n => n.Items).Count(t => t.Pinned) == 1, "star survives batch and restart");
                board.TogglePrivacy();
                board.TogglePrivacy();
                CheckRows(board, 20, "resume from presentation mode");
                SizeMenu(board.Windows[board.Data.Notes.Last()], "大");
            }
        }

        [STAThread]
        public static int Main()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Directory.CreateDirectory(run);
            Console.WriteLine(run);
            try { Run(Path.Combine(run, "Data")); return 0; }
            catch (Exception ex) { Console.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
    }
}

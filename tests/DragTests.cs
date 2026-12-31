using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DeskNotes
{
    // Supply points in the actual WPF layout without moving the desktop mouse.
    internal sealed partial class NoteWindow
    {
        internal Border TestRow(Todo task)
        {
            return rows.Children.OfType<Border>().Single(r => r.Tag == task);
        }

        internal Point TestPoint(Todo task, double fraction)
        {
            var row = TestRow(task);
            return row.TranslatePoint(new Point(11, row.ActualHeight * fraction), scroll);
        }

        internal void StartTestDrag(Todo task)
        {
            var row = TestRow(task);
            var handle = ((Grid)row.Child).Children.OfType<Thumb>().Single();
            if (AutomationProperties.GetName(handle) != "拖动排序") throw new Exception("Missing grip");
            BeginRowDrag(row, handle, handle.TranslatePoint(new Point(11, 17), scroll));
        }

        internal bool TestPreview(Point point)
        {
            PreviewRowDrag(point);
            UpdateLayout();
            return insertionLine.IsVisible;
        }

        internal void TestDrop(Point point, bool cancel = false)
        {
            EndRowDrag(point, cancel);
            UpdateLayout();
            if (dragHandle != null || insertionLine.IsVisible || dragScroll.IsEnabled)
                throw new Exception("Drag state not cleared");
        }

        internal void TestScroll(Todo item)
        {
            scroll.ScrollToVerticalOffset(TestPoint(item, 0).Y + scroll.VerticalOffset);
        }

        internal string DisplayedIds()
        {
            return string.Concat(rows.Children.OfType<Border>().Select(r => ((Todo)r.Tag).Id));
        }
    }

    internal static class DragTests
    {
        static int passed;
        static readonly string run = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "Drag-" + Guid.NewGuid().ToString("N"));

        static void Check(bool value, string label)
        {
            if (!value) throw new Exception("FAIL " + label);
            Console.WriteLine("PASS " + ++passed + " " + label);
        }

        static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        static void Capture(NoteWindow window)
        {
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * 1.5),
                (int)Math.Ceiling(window.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
            bmp.Render(window);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using (var file = File.Create(Path.Combine(run, "order-drag.png"))) png.Save(file);
        }

        static void Expect(NoteWindow window, string ids, string label)
        {
            string shown = window.DisplayedIds();
            Check(shown == ids && string.Concat(window.Note.OrderedItems().Select(t => t.Id)) == ids &&
                window.Note.Items.All(t => window.TestRow(t).Opacity == 1),
                label + " expected " + ids + ", got " + shown);
        }

        static void Run()
        {
            Directory.CreateDirectory(run);
            string folder = Path.Combine(run, "Data");
            using (var board = new Board(new Store(folder)))
            {
                var note = board.Data.Notes.Single();
                note.Title = "课程备课";
                var items = new[] { "制作 Excel 课件", "准备课堂练习", "校对参考答案",
                    "确认培训时间", "整理学员反馈", "录制演示视频" }
                    .Select((text, i) => new Todo { Text = text, Id = ((char)('A' + i)).ToString() }).ToArray();
                note.Items.AddRange(items);
                foreach (int index in new[] { 2, 0, 3 }) note.TogglePin(items[index]);
                board.Start(false);
                Pump();
                var win = board.Windows[note];
                Expect(win, "CADBEF", "initial");

                win.StartTestDrag(items[0]);
                Check(win.TestPreview(win.TestPoint(items[2], .15)), "show insertion line");
                Capture(win);
                win.TestDrop(win.TestPoint(items[2], .15));
                Expect(win, "ACDBEF", "drag pin up");
                var original = win.TestRow(items[1]);
                win.StartTestDrag(items[1]);
                win.TestDrop(win.TestPoint(items[5], .8));
                Expect(win, "ACDEFB", "drag normal down");
                Check(win.TestRow(items[1]) == original, "reuses row and editor");

                foreach (var pair in new[] { new[] { 0, 4 }, new[] { 1, 3 } })
                {
                    win.StartTestDrag(items[pair[0]]);
                    var point = win.TestPoint(items[pair[1]], .4);
                    Check(!win.TestPreview(point), "no insertion across groups");
                    win.TestDrop(point);
                    Expect(win, "ACDEFB", "reject crossing");
                }
                win.StartTestDrag(items[2]);
                win.TestDrop(win.TestPoint(items[2], .5));
                Expect(win, "ACDEFB", "click only");
                win.StartTestDrag(items[3]);
                win.TestPreview(win.TestPoint(items[0], .1));
                win.TestDrop(new Point(-10, 10));
                Expect(win, "ACDEFB", "release outside");
                win.StartTestDrag(items[3]);
                win.TestPreview(win.TestPoint(items[0], .1));
                win.TestDrop(win.TestPoint(items[0], .1), true);
                Expect(win, "ACDEFB", "cancel capture");
                win.StartTestDrag(items[0]);
                win.TestPreview(win.TestPoint(items[3], .8));
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(win),
                    Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                win.RaiseEvent(escape);
                Check(escape.Handled, "escape intercepted");
                win.TestDrop(win.TestPoint(items[3], .8));
                Expect(win, "ACDEFB", "no drop after escape");

                win.StartTestDrag(items[2]);
                win.TestPreview(win.TestPoint(items[0], .1));
                board.TogglePrivacy();
                board.TogglePrivacy();
                Pump();
                win.TestDrop(win.TestPoint(items[0], .1));
                Expect(win, "ACDEFB", "presentation cancels pending drag");
                Check(board.Flush(), "saved order");
                using (var locked = File.Open(Path.Combine(folder, "notes.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    win.StartTestDrag(items[0]);
                    win.TestDrop(win.TestPoint(items[3], .85));
                    Check(!board.Flush() && board.Failure != null, "save conflict is visible");
                }
                Check(board.Flush() && board.Failure == null, "retry after unlocking");
                Expect(win, "CDAEFB", "retry keeps order");
            }
            using (var board = new Board(new Store(folder)))
            {
                var note = board.Data.Notes.Single();
                board.Start(false);
                Pump();
                var win = board.Windows[note];
                Expect(win, "CDAEFB", "persisted order");
                var more = new List<Todo>();
                for (int i = 0; i < 12; i++)
                    more.Add(new Todo { Text = "后续事项 " + i });
                note.Items.AddRange(more);
                win.SizeToContent = SizeToContent.Manual;
                win.Height = 350;
                win.Width = win.MinWidth;
                more[4].Text = "窄窗口换行和带提醒的长文字排序";
                more[4].DueUtc = DateTime.UtcNow.AddDays(3);
                win.Rebuild();
                Pump();
                win.TestScroll(more[4]);
                Pump();
                var top = win.TestPoint(more[4], .12);
                Check(top.Y > 0 && top.Y < 50, "scrolled row visible");
                win.StartTestDrag(more[5]);
                Check(win.TestPreview(top), "offset viewer accepts variable row height");
                win.TestDrop(top);
                Check(note.Items.IndexOf(more[5]) + 1 == note.Items.IndexOf(more[4]),
                    "drop in scrolled note");
            }
        }

        [STAThread]
        public static int Main()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Console.WriteLine(run);
            try { Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
    }
}

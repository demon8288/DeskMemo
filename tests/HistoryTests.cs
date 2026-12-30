using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DeskNotes
{
    internal static class HistoryTests
    {
        private static HistoryWindow window;
        private static ListBox list;
        private static int passed;

        private static void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("FAIL " + name);
            Console.WriteLine("PASS " + ++passed + " " + name);
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            window.UpdateLayout();
        }

        private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent,i);
                if (child is T) yield return (T)child;
                foreach (var descendant in Descendants<T>(child)) yield return descendant;
            }
        }

        private static T Named<T>(string name) where T : FrameworkElement
        {
            return (T)((FrameworkElement)window.Content).FindName(name);
        }

        private static CheckBox Box(int index)
        {
            var item = list.Items[index];
            list.ScrollIntoView(item);
            Pump();
            return Descendants<CheckBox>(list.ItemContainerGenerator.ContainerFromItem(item)).Single();
        }

        private static void Click(ButtonBase button)
        {
            if (!button.IsEnabled || !button.IsVisible) throw new Exception("Unavailable button " + button.Tag);
            // Exercise ToggleButton's own toggle logic and two-way bindings, not just its routed event.
            button.GetType().GetMethod("OnClick",BindingFlags.Instance | BindingFlags.NonPublic).Invoke(button,null);
            Pump();
        }

        private static void Click(string tag)
        {
            Click(Descendants<Button>(window).First(b => b.IsVisible && Equals(b.Tag,tag)));
        }

        private static void Escape()
        {
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(window),
                0,Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Pump();
        }

        private static void Capture(string folder, string name)
        {
            if (folder == null) return;
            Pump();
            var client = (FrameworkElement)VisualTreeHelper.GetChild(window,0);
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(client.ActualWidth * 1.5),
                (int)Math.Ceiling(client.ActualHeight * 1.5),144,144,PixelFormats.Pbgra32);
            bmp.Render(client);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var output = File.Open(Path.Combine(folder,name + ".png"),FileMode.CreateNew))
                encoder.Save(output);
        }

        private static void Run(string folder)
        {
            var data = NotesData.Create();
            var course = data.Notes[0];
            course.Title = "课程准备";
            var team = data.AddNote();
            team.Title = "团队协作";
            var date = new DateTime(2026,12,30,16,30,0,DateTimeKind.Local);
            Action<Note,string,int> add = (note,text,minutes) =>
            {
                var task = new Todo { Text = text };
                note.Items.Add(task);
                data.Complete(note,task).CompletedUtc = date.AddMinutes(-minutes).ToUniversalTime();
            };
            add(team,"核对部门预算",1440);
            add(course,"更新 Excel 数据分析案例",380);
            add(team,"发送 Excel 练习文件",130);
            add(course,"核对 Excel 课后练习答案",0);
            var original = data.History.ToArray();
            bool fail = false;
            int calls = 0;
            Func<DoneItem[],bool,bool> apply = (items,restore) =>
            {
                ++calls;
                if (fail || data.ApplyHistory(items,restore) == null) return false;
                window.Refresh();
                return true;
            };
            window = new HistoryWindow(data, items => apply(items,true), items => apply(items,false))
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Top = -25000, Left = -25000,
                ShowActivated = false, ShowInTaskbar = false
            };
            window.Show();
            Pump();
            var search = Named<TextBox>("Search");
            list = Named<ListBox>("Records");
            var all = Named<CheckBox>("SelectAll");
            var count = Named<TextBlock>("SelectionCount");
            var restoreButton = Named<Button>("RestoreSelected");
            var deleteButton = Named<Button>("DeleteSelected");
            var confirm = Named<Border>("Confirmation");
            var error = Named<TextBlock>("Error");
            Check(list.Items.Count == 4 && all.IsChecked == false && !restoreButton.IsEnabled &&
                  !deleteButton.IsEnabled, "empty selection disables batch actions");
            search.Text = "  excel  课程   2026-12-30  16:30 ";
            Pump();
            Check(list.Items.Count == 1, "AND search across text, note, local date and time");
            search.Text = "Excel";
            Pump();
            Click(Box(0));
            Click(Box(2));
            Check(all.IsChecked == null && count.Text == "已选 2 条" && restoreButton.IsEnabled &&
                  deleteButton.IsEnabled, "independent checkboxes and partial selection");
            search.CaretIndex = search.Text.Length;
            Capture(folder,"history-selected");
            Click(deleteButton);
            Check(confirm.IsVisible && Named<TextBlock>("Question").Text.Contains("2 条") && calls == 0,
                  "batch confirmation includes count and does not delete immediately");
            Capture(folder,"history-confirm");
            Click("cancelSelected");
            Check(!confirm.IsVisible && calls == 0 && count.Text == "已选 2 条", "cancel preserves selection");
            Click(deleteButton);
            Click(Box(1));
            Check(!confirm.IsVisible && all.IsChecked == true && calls == 0, "selection change cancels confirmation");
            Click(all);
            Check(all.IsChecked == false && !deleteButton.IsEnabled, "uncheck all");
            Click(Box(1));
            Click(all);
            Check(count.Text == "已选 3 条" && all.IsChecked == true, "partial to all filtered results");
            Click(deleteButton);
            search.Text = "预算";
            Pump();
            Check(!confirm.IsVisible && count.Text == "已选 0 条" && !deleteButton.IsEnabled &&
                  list.Items.Count == 1 && Box(0).IsChecked == false && calls == 0, "filter clears pending selection");
            search.Text = "找不到";
            Pump();
            Check(!all.IsEnabled && list.Items.Count == 0 && Named<TextBlock>("Empty").IsVisible, "no matches");
            Click("clear");
            Check(search.Text == "" && list.Items.Count == 4 && count.Text == "已选 0 条", "clear filter");

            Click(Box(0));
            Click(Box(1));
            fail = true;
            Click(restoreButton);
            Check(error.IsVisible && calls == 1 && count.Text == "已选 2 条" && Box(1).IsChecked == true &&
                  data.History.SequenceEqual(original), "failed restore retains selection and rows");
            fail = false;
            Click(restoreButton);
            Check(!error.IsVisible && calls == 2 && !restoreButton.IsEnabled && list.Items.Count == 2 &&
                  course.Items.Single().Id == original[0].Id && team.Items.Single().Id == original[1].Id,
                  "one callback restores selected records to respective notes");

            for (int i = 0; i < 1000; i++) add(team,"批量测试",i);
            window.Refresh();
            search.Text = "批量测试";
            Pump();
            Check(list.Items.Count == 1000 && Descendants<CheckBox>(list).Count() < 100,
                  "large history is virtualized");
            Click(Box(0));
            Check(Box(999).IsChecked == false && Box(0).IsChecked == true, "recycled rows retain correct checkmarks");
            Click(all);
            Check(Box(999).IsChecked == true && count.Text == "已选 1000 条", "select all includes offscreen matches");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Pump();
            Click(deleteButton);
            Capture(folder,"history-minimum");
            Check(count.ActualWidth >= count.DesiredSize.Width - count.Margin.Left && confirm.IsVisible &&
                  list.ActualHeight > 0, "batch controls at minimum window size");
            Escape();
            Check(!confirm.IsVisible && all.IsChecked == true, "Escape cancels confirmation");
            Click(deleteButton);
            fail = true;
            Click("deleteSelected");
            Check(error.IsVisible && calls == 3 && all.IsChecked == true && list.Items.Count == 1000,
                  "failed deletion retains all checks");
            fail = false;
            Click(deleteButton);
            Click("deleteSelected");
            Check(calls == 4 && list.Items.Count == 0 && data.History.SequenceEqual(original.Skip(2)) &&
                  !all.IsEnabled && !deleteButton.IsEnabled, "confirmed retry deletes only matching records once");
            Escape();
            Check(search.Text == "" && list.Items.Count == 2, "Escape clears search");
        }

        [STAThread]
        public static int Main(string[] args)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try { Run(args.Length == 0 ? null : args[0]); return 0; }
            catch (Exception ex) { Console.WriteLine(ex); return 1; }
            finally { window?.Close(); app.Shutdown(); }
        }
    }
}

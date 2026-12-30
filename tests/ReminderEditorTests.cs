using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DeskNotes
{
    internal static class ReminderEditorTests
    {
        static int count;

        static void Check(bool success, string label)
        {
            if (!success) throw new Exception("FAIL " + label);
            Console.WriteLine("PASS " + ++count + " " + label);
        }

        static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        static void Run(string screenshot)
        {
            int calls = 0;
            bool canWrite = true;
            DateTime? saved = null;
            Func<DateTime?,bool> apply = value => {
                calls++;
                saved = value;
                return canWrite;
            };
            var dialog = new ReminderEditor("核对课件，发送培训通知",null,apply);
            var root = (FrameworkElement)dialog.Content;
            Func<string,Button> button = name => (Button)root.FindName(name);
            Action<string> click = name => {
                var b = button(name);
                b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
                Pump();
            };
            var hour = (TextBox)root.FindName("Hour");
            var minute = (TextBox)root.FindName("Minute");
            var day = (Calendar)root.FindName("Day");
            var error = (TextBlock)root.FindName("Error");
            dialog.ShowActivated = false;
            dialog.Show();
            Pump();
            Check(!button("Remove").IsVisible && day.SelectedDate.HasValue, "new reminder defaults");
            foreach (int minutes in new[] { 10, 60 })
            {
                click(minutes == 10 ? "TenMinutes" : "OneHour");
                var selected = day.SelectedDate.Value.AddHours(int.Parse(hour.Text)).AddMinutes(int.Parse(minute.Text));
                Check(Math.Abs((selected.ToUniversalTime() - DateTime.UtcNow).TotalMinutes - minutes) < 1.05,
                    "preset " + minutes);
            }
            click("Tomorrow");
            Check(day.SelectedDate == DateTime.Today.AddDays(1) && hour.Text == "09" && minute.Text == "00",
                "tomorrow at 9");
            if (screenshot != null)
            {
                var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * 1.5),
                    (int)Math.Ceiling(root.ActualHeight * 1.5),144,144,PixelFormats.Pbgra32);
                bmp.Render(root);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bmp));
                using (var stream = File.Open(screenshot,FileMode.CreateNew)) png.Save(stream);
            }
            hour.Text = "24";
            click("Save");
            Check(error.Text.Length > 0 && calls == 0 && dialog.IsVisible, "reject hour 24");
            hour.Text = "09";
            minute.Text = "60";
            click("Save");
            Check(error.Text.Length > 0 && calls == 0, "reject minute 60");
            minute.Text = "ab";
            click("Save");
            Check(error.Text.Length > 0 && calls == 0, "reject invalid input");
            minute.Text = "00";
            day.SelectedDate = null;
            click("Save");
            Check(error.Text.Length > 0 && calls == 0, "reject missing date");
            day.SelectedDate = DateTime.Today.AddDays(-1);
            click("Save");
            Check(error.Text.Length > 0 && calls == 0, "reject past time");
            var custom = DateTime.Today.AddDays(12).AddHours(14).AddMinutes(5);
            day.SelectedDate = custom.Date;
            hour.Text = "14";
            minute.Text = "05";
            canWrite = false;
            click("Save");
            Check(error.Text.Length > 0 && calls == 1 && dialog.IsVisible && minute.Text == "05",
                "keep inputs on failure");
            canWrite = true;
            click("Save");
            Check(!dialog.IsVisible && calls == 2 && saved == custom.ToUniversalTime() &&
                saved.Value.Kind == DateTimeKind.Utc, "save local selection in UTC");
            dialog = new ReminderEditor("提交报告",saved,apply) { ShowActivated = false };
            root = (FrameworkElement)dialog.Content;
            dialog.Show();
            Pump();
            Check(button("Remove").IsVisible && ((Calendar)root.FindName("Day")).SelectedDate == custom.Date &&
                ((TextBox)root.FindName("Minute")).Text == "05", "loaded saved reminder");
            click("TenMinutes");
            click("Cancel");
            Check(!dialog.IsVisible && calls == 2, "close without saving");
            dialog = new ReminderEditor("提交报告",saved,apply) { ShowActivated = false };
            root = (FrameworkElement)dialog.Content;
            dialog.Show();
            Pump();
            click("Remove");
            Check(!dialog.IsVisible && calls == 3 && saved == null, "remove existing reminder");
        }

        [STAThread]
        public static int Main(string[] args)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try { Run(args.Length == 0 ? null : args[0]); return 0; }
            catch (Exception ex) { Console.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
    }
}

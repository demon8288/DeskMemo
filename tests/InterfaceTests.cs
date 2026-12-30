using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;

namespace DeskNotes
{
    internal class InterfaceTests
    {
        static string run;
        static int count;
        static void Check(bool pass,string name)
        {
            if (!pass) throw new Exception("FAIL " + name);
            Console.WriteLine("PASS " + ++count + " " + name);
        }
        static void Pump()
        {
            var f = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(() => f.Continue = false));
            Dispatcher.PushFrame(f);
        }
        static void Capture(Window w, string name)
        {
            Pump(); w.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth*1.5),
                (int)Math.Ceiling(w.ActualHeight*1.5),144,144,PixelFormats.Pbgra32);
            bmp.Render(w);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using (var stream = File.Create(Path.Combine(run,name+".png"))) png.Save(stream);
        }
        static IEnumerable<T> Visuals<T>(DependencyObject node) where T: DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var c = VisualTreeHelper.GetChild(node,i);
                if(c is T) yield return (T)c;
                foreach(var x in Visuals<T>(c)) yield return x;
            }
        }
        static void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
            Pump();
        }
        static void AppTest()
        {
            var folder = Path.Combine(run,"Data");
            var path = Path.Combine(folder,"notes.json");
            using (var b = new Board(new Store(folder)))
            {
                b.Start(false);
                Pump();
                var n = b.Data.Notes[0];
                var w = b.Windows[n];
                Capture(w,"empty");
                Check(w.IsVisible && w.ActualHeight >= 127 && w.ActualWidth >= 300,"empty note");
                var box = Visuals<TextBox>(w).Single(t => AutomationProperties.GetName(t)=="添加事项");
                foreach (var t in new[]{"制作 Excel 课件","准备课堂练习","核对参考答案","录制演示视频"}) {
                    box.Text = t; w.FinishDraft(); Pump();
                }
                b.Add(); b.Add(); Pump();
                var other=b.Data.Notes[1];
                var third=b.Data.Notes[2];
                other.Items.Add(new Todo { Text = "演示：使用 Excel 进行跨工作表数据分析，核对汇总表中的应收金额" });
                b.Windows[other].Rebuild();
                Check(b.Flush() && b.Windows.Count == 3 && n.Items.Count == 4 && other.Color == 1 && third.Color == 2,"3 notes, paste and persist");
                Capture(w,"note");
                Capture(b.Windows[other],"long");
                Check(w.ActualHeight > 290 && w.ActualHeight < 400,"adaptive height "+w.ActualHeight);
                Check(b.Windows.Values.Select(v=>v.Bounds().Left).Distinct().Count()>1,"distinct desktop positions");
                var field=Visuals<TextBox>(w).Single(t=>t.Text=="录制演示视频");
                field.Text="录制演示视频 ✓";
                Check(n.Items[3].Text == field.Text && b.Flush(),"inline edit");
                Func<int,Button> check = index=>Visuals<Button>(w).Where(t=>AutomationProperties.GetName(t)=="标记为已完成").ElementAt(index);
                Click(check(1));
                Check(n.Items.Count==3 && b.Data.History.Single().Text=="准备课堂练习" && other.Items.Count==1,"checkbox");
                Capture(w,"undo");
                Click(Visuals<Button>(w).Single(x=>(x.Content as string)=="↶ 撤销"));
                Check(n.Items.Count==4 && b.Data.History.Count==0 && n.Items[1].Text=="准备课堂练习","immediate undo");
                Click(check(1));
                b.Complete(other,other.Items[0]); Pump();
                b.ShowHistory(); Pump();
                Capture(b.History,"history");
                var root = (FrameworkElement)b.History.Content;
                var search = (TextBox)root.FindName("Search");
                var records=(ListBox)root.FindName("Records");
                search.Text="课堂"; Pump();
                Check(records.Items.Count==1 && b.Data.History.Count==2,"history search");
                Func<string,Button> button = tag=>Visuals<Button>(b.History).First(t=>(t.Tag as string)==tag && t.IsVisible);
                Click(button("restore"));
                Check(b.Data.History.Count==1 && n.Items.Count==4 && records.Items.Count==0,"restore from filtered history");
                search.Clear();Pump();
                Click(button("ask"));Click(button("cancel"));
                Check(records.Items.Count==1,"cancel delete");
                Click(button("ask"));Click(button("delete"));
                Check(b.Data.History.Count==0 && records.Items.Count==0,"delete history");
                // Drive the real history window through Board and on to disk.
                var selected = n.Items.Take(2).ToArray();
                var hidden = new Todo { Text = "不在筛选范围" };
                other.Items.Add(hidden);
                foreach (var item in selected) b.Complete(n,item);
                b.Complete(other,hidden);
                search.Text = "我的待办"; Pump();
                var all = (CheckBox)root.FindName("SelectAll");
                all.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,all)); Pump();
                Check(records.Items.Count==2 && all.IsChecked==true,"select only matching history");
                using (var locked = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    Click(button("restoreSelected"));
                    Check(all.IsChecked==true && ((TextBlock)root.FindName("Error")).IsVisible &&
                        n.Items.Count==2 && b.Data.History.Count==3, "locked file retains batch and checks");
                }
                Click(button("restoreSelected"));
                var saved = new Store(folder).Load();
                Check(saved.History.Single().Id==hidden.Id && records.Items.Count==0 &&
                    saved.Notes[0].Items.Take(2).Select(t=>t.Id).SequenceEqual(selected.Select(t=>t.Id)),
                    "filtered batch restore saved in original order");
                search.Clear(); Pump();
                all.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,all)); Pump();
                Click(button("askSelected")); Click(button("deleteSelected"));
                Check(records.Items.Count==0 && new Store(folder).Load().History.Count==0 &&
                    n.Items.Count==4 && !button("askSelected").IsEnabled,"confirmed batch delete saved");
                b.TogglePrivacy();Pump();
                Check(b.History==null && b.Windows.Values.All(v=>!v.IsVisible) && new Store(folder).Load().PrivateMode,"hide history, all notes and persist privacy");
                b.TogglePrivacy();Pump();
                Check(b.Windows.Values.All(x=>x.IsVisible),"restore after privacy");
                using (var locked = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    var original=n.Items[0];
                    Check(!b.Complete(n,original) && n.Items[0]==original && b.Data.History.Count==0 && b.Failure!=null,"failure does not lose original");
                    box.Text="磁盘不可写时的新输入";
                    Check(!b.Flush() && n.Items.Last().Text==box.Text,"keep unsaved edits");
                    Capture(w,"failed");
                }
                w.FinishDraft();
                Check(b.Flush() && b.Failure==null && n.Items.Count==5,"write retry");
                Check(b.Complete(n,n.Items[3]) && b.Data.History.Count==1,"second completion");
                using (var locked = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    b.Restore(b.Data.History[0]);
                    Check(b.Data.History.Count==1 && n.Items.Count==4,"failed restore");
                }
                b.Restore(b.Data.History[0]);
                Check(b.Data.History.Count==0 && n.Items.Count==5 && b.Failure==null,"restore retry");
                b.RemoveNote(third); Pump();
                Check(b.Windows.Count==2,"remove third card");
                Check(b.Flush(),"final save");
            }
            Pump();
            var moved=Path.Combine(run,"移动后","Data");
            Directory.CreateDirectory(moved);
            File.Copy(path,Path.Combine(moved,"notes.json"));
            using (var b=new Board(new Store(moved)))
            {
                b.Data.Notes[0].X = 32000; b.Data.Notes[0].Y = -5000;
                b.Start(false);Pump();
                Check(b.Windows.Count==2 && b.Data.Notes[0].Items.Count==5 && b.Data.History.Count==0,"restart from other folder");
                var r=b.Windows[b.Data.Notes[0]].Bounds();
                Check(System.Windows.Forms.Screen.AllScreens.Any(s=>s.WorkingArea.Contains(r)),"clamp offscreen");
                b.TogglePrivacy();
            }
            using (var b=new Board(new Store(moved)))
            {
                b.Start(false);Pump();
                Check(b.IsHidden && b.Windows.Values.All(v=>!v.IsVisible),"hidden restart");
                b.TogglePrivacy();Pump();
                Check(b.Windows.Values.All(v=>v.IsVisible),"hidden restart resume");
            }
        }
        [STAThread]
        public static int Main()
        {
            run=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Run-"+Guid.NewGuid().ToString("N").Substring(0,8));
            Directory.CreateDirectory(run);
            Console.WriteLine(run);
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try {AppTest();return 0;} catch(Exception ex){Console.WriteLine(ex);return 1;}
            finally {app.Shutdown();}
        }
    }
}

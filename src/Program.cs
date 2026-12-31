using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

[assembly: AssemblyTitle(DeskNotes.AppInfo.Name)]
[assembly: AssemblyProduct(DeskNotes.AppInfo.Name)]
[assembly: AssemblyDescription("便携式桌面待办清单")]
[assembly: AssemblyVersion(DeskNotes.AppInfo.Build)]
[assembly: AssemblyFileVersion(DeskNotes.AppInfo.Build)]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]

namespace DeskNotes
{
    internal static class AppInfo
    {
        internal const string Name = "查哥便签贴";
        internal const string Build = "1.4.0.0";
        internal const string Executable = "桌面便签.exe";
        internal const string Manual = "使用说明.txt";
        internal static readonly Version Version = new Version(typeof(AppInfo).Assembly.GetName().Version.ToString(3));
        internal static string DisplayVersion { get { return "v" + Version; } }
    }

    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == UpdateSession.Apply)
                return UpdateSession.RunWorker(args);
            try
            {
                var folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data");
                string key;
                using (var sha = SHA256.Create())
                    key = @"Local\DeskNotes-" + BitConverter.ToString(sha.ComputeHash(
                        Encoding.UTF8.GetBytes(folder.ToUpperInvariant()))).Replace("-","");
                bool unique;
                using (var mutex = new Mutex(true, key, out unique))
                using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, key+"-open"))
                {
                    if (!unique) { signal.Set(); return 0; }
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    using (var guard = OpenGuard(folder))
                    using (var desk = new Board(new Store(folder)))
                    {
                        var listener = ThreadPool.RegisterWaitForSingleObject(signal,
                            (unused, timedOut) => app.Dispatcher.BeginInvoke(new Action(desk.OnReopen)),
                            null, Timeout.Infinite, false);
                        try
                        {
                            app.SessionEnding += (sender, ending) => { if (!desk.FinishEditing()) ending.Cancel = true; };
                            app.Startup += (sender, start) => {
                                desk.Start();
                                UpdateSession.Started(args);
                            };
                            return app.Run();
                        }
                        finally { listener.Unregister(null); }
                    }
                }
            }
            catch (Exception ex)
            {
                if (args.Length == 3 && args[0] == UpdateSession.Resume) return 1;
                MessageBox.Show(AppInfo.Name + "无法继续运行。\n\n" + ex.GetBaseException().Message +
                    "\n\n请检查程序旁的 Data 文件夹。若数据文件损坏，请先备份整个文件夹，再按使用说明恢复。",
                    AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }

        // Also guard the data directory itself when two different paths or
        // Windows sessions point to the same physical folder.
        static FileStream OpenGuard(string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                return new FileStream(Path.Combine(folder,"desknotes.lock"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32 || (ex.HResult & 0xffff) == 33)
            {
                throw new IOException("另一份" + AppInfo.Name + "正在使用此数据文件夹。请先退出正在运行的程序。");
            }
            catch (UnauthorizedAccessException)
            {
                throw new IOException("无法写入此位置。请将整个便签文件夹移到可写的位置再运行。");
            }
        }
    }

    internal sealed partial class Board : IDisposable
    {
        internal readonly NotesData Data;
        internal readonly Dictionary<Note,NoteWindow> Windows = new Dictionary<Note,NoteWindow>();
        internal HistoryWindow History;
        internal bool IsHidden { get { return Data.PrivateMode; } }
        internal string Failure { get; private set; }

        readonly Store store;
        readonly DispatcherTimer save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
        Forms.NotifyIcon tray;
        Forms.ContextMenuStrip menu;
        Drawing.Icon icon;
        Forms.ToolStripMenuItem privacy, newNote, history, startup, removeLink, retry;
        Startup autorun;
        bool dirty, disposed, trayEnabled;
        string executable = Assembly.GetExecutingAssembly().Location;

        public Board(Store store)
        {
            this.store = store;
            Data = store.Load();
            save.Tick += (s,e) => Flush();
        }

        internal void Start(bool withTray = true)
        {
            trayEnabled = withTray;
            if (withTray) MakeTray();
            if (Data.Notes.Count == 0) Data.AddNote().Title = "我的待办";
            bool first = Data.Notes.All(n => n.X == -99999);
            foreach (var n in Data.Notes.ToArray()) Open(n);
            if (first && !IsHidden) Change();
            StartReminders();
            if (withTray)
            {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += ScreensChanged;
                if (IsHidden) Tip("演示模式已开启。单击任务栏的便签图标即可恢复。");
                else if (first) Tip("按 Win+D 查看便签。右键单击此图标可新建便签、查看历史和设置自启。");
                else if (autorun != null)
                {
                    try { if (autorun.NeedsRepair) Tip("程序路径已变化。请右键单击图标，选择修复开机自启。"); }
                    catch (Exception) { /* The menu also exposes the startup error. */ }
                }
            }
        }

        void ScreensChanged(object sender, EventArgs args)
        {
            save.Dispatcher.BeginInvoke(new Action(() => {
                if (!disposed && !IsHidden)
                    foreach (var win in Windows.Values) win.EnsureVisible();
            }));
        }

        NoteWindow Open(Note note)
        {
            NoteWindow win;
            if (!Windows.TryGetValue(note,out win))
            {
                win = new NoteWindow(this,note);
                Windows.Add(note,win);
            }
            if (!IsHidden) win.Present();
            win.SetError(Failure);
            return win;
        }

        internal void Add(Note source = null)
        {
            if (IsHidden) return;
            var note = Data.AddNote(source);
            Open(note);
            Change();
        }

        internal void SetTextSize(NoteTextSize size)
        {
            if (disposed || Data.TextSize == size) return;
            Data.TextSize = size;
            foreach (var window in Windows.Values) window.RefreshTextSize();
            Change();
        }

        internal void Change()
        {
            if (disposed) return;
            dirty = true;
            save.Stop();
            save.Start();
        }

        internal bool Flush()
        {
            save.Stop();
            if (!dirty || disposed) return true;
            try
            {
                store.Save(Data);
                dirty = false;
                if (Failure != null) SetFailure(null);
                return true;
            }
            catch (Exception ex)
            {
                SetFailure(ex.Message);
                return false;
            }
        }

        void SetFailure(string error)
        {
            bool fresh = Failure == null;
            Failure = error;
            foreach (var w in Windows.Values) w.SetError(error);
            UpdateTray();
            if (error != null && fresh && (IsHidden || History != null))
                Tip("未保存。请检查 Data 文件夹的写入权限或磁盘空间，再选择「重试保存」。");
        }

        // Completions and removals commit before the view changes. A failure
        // rolls back exactly this action, never other pending text or positions.
        bool Commit(Action rollback)
        {
            dirty = true;
            if (Flush()) return true;
            rollback();
            return false;
        }

        internal bool Complete(Note n, Todo item)
        {
            if (!n.Items.Contains(item) || string.IsNullOrWhiteSpace(item.Text)) return false;
            var pins = n.PinOrder;
            var done = Data.Complete(n,item);
            if (!Commit(() => {
                Data.History.Remove(done);
                n.Items.Insert(done.Index,item);
                n.PinOrder = pins;
            })) return false;
            CloseEditor(item);
            CheckReminders();
            Windows[n].Completed(done);
            History?.Refresh();
            return true;
        }

        internal void Restore(DoneItem done)
        {
            RestoreHistory(new[] { done });
        }

        internal bool RestoreHistory(DoneItem[] items)
        {
            return ChangeHistory(items, true);
        }

        internal bool DeleteHistory(DoneItem[] items)
        {
            return ChangeHistory(items, false);
        }

        bool ChangeHistory(DoneItem[] items, bool restore)
        {
            if (disposed || IsHidden) return false;
            var history = Data.History.ToArray();
            int noteCount = Data.Notes.Count;
            var pinOrders = restore ? Data.Notes.ToDictionary(n => n, n => n.PinOrder) : null;
            var affected = Data.ApplyHistory(items, restore);
            if (affected == null) return false;
            // An entire batch uses one file replacement. Keep the same note, task
            // and history objects on failure so existing editor bindings survive.
            if (!Commit(() => {
                Data.History.Clear();
                Data.History.AddRange(history);
                if (!restore) return;
                Data.Notes.RemoveRange(noteCount, Data.Notes.Count - noteCount);
                var restoredIds = new HashSet<string>(items.Select(i => i.Id));
                foreach (var note in affected)
                {
                    note.Items.RemoveAll(t => restoredIds.Contains(t.Id));
                    if (pinOrders.TryGetValue(note, out var pins)) note.PinOrder = pins;
                }
            })) return false;
            var changed = new HashSet<DoneItem>(items);
            foreach (var win in Windows.Values) win.ClearUndoIfChanged(changed);
            foreach (var note in affected)
            {
                NoteWindow win;
                if (Windows.TryGetValue(note, out win)) win.Rebuild();
                else Open(note);
            }
            if (restore) CheckReminders();
            History?.Refresh();
            return true;
        }

        internal void RemoveItem(Note note, Todo item)
        {
            int index = note.Items.IndexOf(item);
            if (index < 0) return;
            var pins = note.PinOrder;
            note.RemoveAt(index);
            if (!Commit(() => { note.Items.Insert(index,item); note.PinOrder = pins; })) return;
            CloseEditor(item);
            CheckReminders();
            Windows[note].Rebuild();
        }

        internal void RemoveNote(Note note)
        {
            int index = Data.Notes.IndexOf(note);
            if (index < 0) return;
            Data.Notes.RemoveAt(index);
            if (!Commit(() => Data.Notes.Insert(index,note))) return;
            foreach (var task in note.Items) CloseEditor(task);
            CheckReminders();
            var win = Windows[note];
            Windows.Remove(note);
            win.Retire();
            if (Data.Notes.Count == 0) Tip("右键单击任务栏的便签图标，可新建便签或恢复历史事项。");
        }

        internal void ShowHistory()
        {
            if (IsHidden) return;
            if (History == null)
            {
                History = new HistoryWindow(Data,RestoreHistory,DeleteHistory);
                History.Closed += (s,e) => History = null;
                History.Show();
            }
            History.WindowState = WindowState.Normal;
            History.Activate();
        }

        internal void TogglePrivacy()
        {
            if (disposed) return;
            menu?.Close();
            Data.PrivateMode = !Data.PrivateMode;
            if (IsHidden)
            {
                updateWindow?.Close();
                HideReminders();
                History?.Close();
                foreach (var w in Windows.Values.ToList()) w.Conceal();
            }
            else
            {
                if (Data.Notes.Count == 0) Add();
                foreach (var w in Windows.Values.ToList()) w.Present();
                CheckReminders();
            }
            dirty = true;
            Flush();
            UpdateTray();
            if (Failure != null) Tip("演示状态仅在本次运行中生效，请检查数据目录后重试保存。");
        }

        void MakeTray()
        {
            icon = Drawing.Icon.ExtractAssociatedIcon(executable);
            menu = new Forms.ContextMenuStrip { ShowImageMargin = true, Font = new Drawing.Font("Microsoft YaHei UI",10f) };
            tray = new Forms.NotifyIcon { Icon = icon, Text = AppInfo.Name, ContextMenuStrip = menu };
            newNote = MenuItem("新建便签",() => Add());
            history = MenuItem("已完成记录",ShowHistory);
            menu.Items.Add(new Forms.ToolStripSeparator());
            privacy = MenuItem("演示模式", TogglePrivacy);
            startup = MenuItem("开机自启", () => SetStartup(!autorun.Enabled));
            removeLink = MenuItem("取消旧的开机自启", () => SetStartup(false));
            retry = MenuItem("重试保存", () => {
                if (!Flush()) MessageBox.Show("仍未保存，请检查数据文件夹。\n" + Failure,AppInfo.Name);
            });
            menu.Items.Add(new Forms.ToolStripSeparator());
            MenuItem("退出" + AppInfo.Name, Exit);
            MenuBrand.AddTray(menu, icon, CheckForUpdates);
            try { autorun = new Startup(executable); } catch (Exception ex) { startup.ToolTipText = ex.Message; }
            menu.Opening += (s,e) => PrepareMenu();
            tray.MouseClick += (s,e) => {
                if (e.Button == Forms.MouseButtons.Left) TogglePrivacy();
            };
            UpdateTray();
            tray.Visible = true;
        }

        Forms.ToolStripMenuItem MenuItem(string text, Action action)
        {
            var item = new Forms.ToolStripMenuItem(text);
            item.Click += (s,e) => {
                try { action(); }
                catch (Exception ex) { MessageBox.Show(ex.GetBaseException().Message, AppInfo.Name); }
            };
            menu.Items.Add(item);
            return item;
        }

        void UpdateTray()
        {
            if (tray == null) return;
            tray.Icon = icon;
            tray.Text = (Failure != null ? "未保存 · " : "") + AppInfo.Name +
                (IsHidden ? " · 演示中，单击恢复" : " · 单击隐藏，右键管理");
        }

        void PrepareMenu()
        {
            newNote.Enabled = history.Enabled = !IsHidden;
            privacy.Text = IsHidden ? "结束演示，恢复便签" : "演示模式，隐藏全部";
            privacy.Checked = IsHidden;
            retry.Visible = Failure != null;
            removeLink.Visible = false;
            startup.Enabled = autorun != null;
            if (autorun == null) return;
            try
            {
                bool moved = autorun.NeedsRepair;
                startup.Text = moved ? "修复开机自启路径" : "开机自启";
                startup.Checked = autorun.Enabled;
                removeLink.Visible = moved;
            }
            catch (Exception ex) { startup.Enabled = false; startup.ToolTipText = ex.Message; }
        }

        void SetStartup(bool enable)
        {
            autorun.SetEnabled(enable);
            Tip(enable ? "已在本机为当前用户开启登录自启。" : "已关闭本机的登录自启。");
        }

        internal void OnReopen()
        {
            if (disposed || tray == null) return;
            if (!IsHidden && Windows.Count == 0) { Add(); return; }
            // A second launch during a presentation never exposes private content.
            var point = Forms.Cursor.Position;
            menu.Show(point);
            // With the last WPF dialog closed there may be no active window.
            // Give a menu requested by a second launch its own keyboard focus.
            menu.Focus();
        }

        void Tip(string text)
        {
            tray?.ShowBalloonTip(4000, AppInfo.Name, text, Forms.ToolTipIcon.Info);
        }

        internal bool FinishEditing()
        {
            foreach (var win in Windows.Values) win.CommitEditors();
            return Flush();
        }
        void Exit()
        {
            if (!FinishEditing() && MessageBox.Show("仍有未保存的修改。强制退出将丢失这些修改。\n\n" +
                Failure + "\n\n确定放弃未保存的修改并退出吗？",AppInfo.Name,MessageBoxButton.YesNo,
                MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes) return;
            Dispose();
            Application.Current.Shutdown();
        }

        public void Dispose()
        {
            if (disposed) return;
            if (trayEnabled) Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= ScreensChanged;
            disposed = true;
            updateWindow?.Close();
            save.Stop();
            StopReminders();
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
            menu?.Dispose();
            icon?.Dispose();
            History?.Close();
            foreach (var w in Windows.Values.ToArray()) w.Retire();
            Windows.Clear();
        }
    }
}

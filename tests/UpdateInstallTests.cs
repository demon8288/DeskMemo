using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace DeskNotes
{
    // Uses only private, locally compiled fixtures. Never downloads or launches a release.
    internal static class UpdateInstallTests
    {
        static readonly string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "Run-upgrade-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        static int passed;

        static void Check(bool ok, string test)
        {
            if (!ok) throw new Exception("FAILED: " + test);
            Console.WriteLine("PASS " + ++passed + " " + test);
        }

        static void FileTransaction(string mode)
        {
            var target = Directory.CreateDirectory(Path.Combine(root, mode)).FullName;
            var stage = Directory.CreateDirectory(Path.Combine(target, "verified")).FullName;
            string exe = Path.Combine(target, AppInfo.Executable);
            string guide = Path.Combine(target, AppInfo.Manual);
            var binary = Path.Combine(stage, AppInfo.Executable);
            var manual = Path.Combine(stage, AppInfo.Manual);
            File.WriteAllText(binary, "new");
            File.WriteAllText(manual, "guide-2");
            File.WriteAllText(exe, "old");
            if (mode != "missing") File.WriteAllText(guide, "guide-1");
            int starts = 0;
            bool ok = false;
            using (var files = new UpdateFiles(target, Guid.NewGuid().ToString("N")))
            {
                files.Stage(stage, UpdateSession.Hash(binary), UpdateSession.Hash(manual));
                Check(File.ReadAllText(exe) == "old", mode + " prepare leaves live files intact");
                if (mode == "cancel") return;
                if (mode == "tamper")
                    File.WriteAllText(Directory.GetFiles(target, "*" + AppInfo.Executable + ".tmp").Single(), "changed");
                if (mode == "sync") File.WriteAllText(exe, "changed by sync");
                if (mode == "sync-guide") File.WriteAllText(guide, "changed by sync");
                try
                {
                    using (var locked = mode == "locked" ? File.OpenRead(exe) : null)
                    {
                        files.ApplyAndRestart(path => {
                            starts++;
                            if (File.ReadAllText(path) == "old") return true;
                            if (mode == "failed") return false;
                            if (mode == "throw") throw new IOException("test failure");
                            return true;
                        });
                        ok = true;
                    }
                }
                catch (IOException) { }
            }
            if (mode == "sync" || mode == "sync-guide")
            {
                Check(!ok && starts == (mode == "sync" ? 0 : 1) &&
                    File.ReadAllText(exe) == (mode == "sync" ? "changed by sync" : "old") &&
                    File.ReadAllText(guide) == (mode == "sync-guide" ? "changed by sync" : "guide-1"),
                    mode + " preserve concurrent edits and never launch a changed program");
                return;
            }
            bool expected = mode == "success" || mode == "missing";
            Check(ok == expected && File.ReadAllText(exe) == (expected ? "new" : "old") &&
                File.ReadAllText(guide) == (expected ? "guide-2" : "guide-1"), mode + " coherent program and manual");
            Check(starts == (mode == "failed" || mode == "throw" ? 2 : 1) &&
                !Directory.GetFiles(target, ".desknotes-*").Any(), mode + " starts correct copy and leaves no sidecars");
        }

        static void SaveChecks()
        {
            var directory = Path.Combine(root, "drafts");
            var store = new Store(directory);
            using (var board = new Board(store))
            {
                board.Start(false);
                var note = board.Data.Notes.Single();
                var todo = new Todo { Text = "课程提醒" };
                note.Items.Add(todo);
                board.Change();
                board.EditReminder(note, todo);
                string reason;
                Check(!board.SaveBeforeUpdate(out reason) && reason.Contains("提醒"),
                    "open reminder editor blocks installation");
                board.TogglePrivacy();
                Check(board.IsHidden && board.SaveBeforeUpdate(out reason), "hidden state saved");
                using (var locked = File.Open(Path.Combine(directory, "notes.json"),
                    FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    todo.Text = "保留未保存的输入";
                    board.Change();
                    Check(!board.SaveBeforeUpdate(out reason) && reason.Contains("保存") &&
                        board.Data.Notes.Single().Items.Single().Text == todo.Text, "failed save preserves pending input");
                }
                Check(board.SaveBeforeUpdate(out reason) &&
                    new Store(directory).Load().Notes.Single().Items.Single().Text == todo.Text, "retry succeeds");
            }
        }

        static void Handoff(bool cancel)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, cancel ? "取消" : "接力 更新")).FullName;
            string exe = Path.Combine(folder, AppInfo.Executable);
            File.Copy(Assembly.GetExecutingAssembly().Location, exe);
            var store = new Store(Path.Combine(folder, "Data"));
            var notes = store.Load();
            notes.PrivateMode = true;
            var note = notes.Notes[0];
            notes.SetTransparency(note, 35);
            var task = new Todo { Text = "已完成测试" };
            note.Items.Add(task);
            notes.Complete(note, task);
            note.Items.Add(new Todo { Text = "仍待办", Pinned = true });
            store.Save(notes);
            string before = UpdateSession.Hash(Path.Combine(folder, "Data", "notes.json"));
            File.WriteAllText(Path.Combine(folder, AppInfo.Manual), "before");
            var shortcut = new Startup(exe, Path.Combine(folder, "模拟启动"));
            shortcut.SetEnabled(true);
            using (var process = Process.Start(new ProcessStartInfo(exe, cancel ? "--cancel" : "--install") {
                UseShellExecute = false, WorkingDirectory = folder, CreateNoWindow = true }))
            {
                Check(process.WaitForExit(20000) && process.ExitCode == 0, "old process completed handoff");
            }
            if (!cancel)
                Check(SpinWait.SpinUntil(() => File.Exists(Path.Combine(folder, "ready")), 25000),
                    "new instance started from original path and confirmed ready");
            Check(File.ReadAllText(Path.Combine(folder, AppInfo.Manual)) == (cancel ? "before" : "after")
                && SpinWait.SpinUntil(() => !Directory.GetFiles(folder, ".desknotes-*").Any(), 5000),
                "cancel or install leaves consistent files");
            var after = new Store(Path.Combine(folder, "Data")).Load();
            Check(before == UpdateSession.Hash(Path.Combine(folder, "Data", "notes.json")) &&
                after.PrivateMode && after.Notes[0].Transparency == 35 && after.History.Count == 1 &&
                after.Notes[0].Items[0].Pinned && shortcut.Enabled, "data, history, transparency, hidden mode and shortcut intact");
        }

        static int Child(string[] args)
        {
            if (args[0] == UpdateSession.Apply) return UpdateSession.RunWorker(args);
            string self = Assembly.GetExecutingAssembly().Location;
            string directory = Path.GetDirectoryName(self);
            if (Path.GetFileName(self) != AppInfo.Executable) return 2;
            if (args[0] == UpdateSession.Resume)
            {
                var store = new Store(Path.Combine(directory, "Data"));
                using (var board = new Board(store))
                {
                    board.Start(false);
                    if (!board.IsHidden || board.Windows.Values.Any(w => w.IsVisible)) return 3;
                    UpdateSession.Started(args);
                    for (int n = 0; n < 100 && Directory.GetFiles(directory, ".desknotes-*").Any(); n++)
                        Thread.Sleep(50);
                    File.WriteAllText(Path.Combine(directory, "ready"), "ok");
                    Thread.Sleep(350);
                    return 0;
                }
            }
            if (args[0] != "--cancel" && args[0] != "--install") return 4;
            using (var update = new UpdateSession())
            {
                string program = Path.Combine(update.DirectoryPath, AppInfo.Executable);
                string manual = Path.Combine(update.DirectoryPath, AppInfo.Manual);
                File.Copy(self, program);
                File.WriteAllText(manual, "after");
                update.AcceptHashes(UpdateSession.Hash(program), UpdateSession.Hash(manual));
                update.Prepare(new Version(AppInfo.Version.Major + 1, 0, 0), CancellationToken.None);
                if (args[0] == "--install") update.Commit();
            }
            return 0;
        }

        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                if (args.Length > 0) return Child(args);
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                Console.WriteLine(root);
                foreach (string mode in new[] { "success", "missing", "cancel", "locked", "tamper", "throw", "failed",
                    "sync", "sync-guide" })
                    FileTransaction(mode);
                Check(!Directory.GetFiles(Path.Combine(root, "cancel"), ".desknotes-*").Any(), "cancel removes staged copies only");
                SaveChecks();
                Handoff(true);
                Handoff(false);
                app.Shutdown();
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}

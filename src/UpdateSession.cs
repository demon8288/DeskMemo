using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Windows;

namespace DeskNotes
{
    // The running file cannot replace itself. Prepare a private copy of the OLD
    // program and keep the UI running until that copy has checked the handoff.
    internal sealed class UpdateSession : IDisposable
    {
        internal const string Apply = "--apply-update";
        internal const string Resume = "--updated";
        const string Helper = "install.exe";
        readonly string id = Guid.NewGuid().ToString("N");
        internal string DirectoryPath { get; private set; }
        Process worker;
        string hashes;
        CancellationTokenRegistration cancelRegistration;
        EventWaitHandle commit, abort;
        bool handedOff;

        internal UpdateSession()
        {
            DirectoryPath = Folder(id);
            if (Directory.Exists(DirectoryPath)) throw new IOException("更新临时目录已存在，请重试。");
            Directory.CreateDirectory(DirectoryPath);
        }

        static string Folder(string key)
        {
            return Path.Combine(Path.GetTempPath(), "DeskNotes-" + key);
        }

        static string Signal(string key, string action)
        {
            return @"Local\DeskNotes-Update-" + key + "-" + action;
        }

        static EventWaitHandle CreateSignal(string key, string action)
        {
            return new EventWaitHandle(false, EventResetMode.ManualReset, Signal(key, action));
        }

        static Process Start(string file, string args)
        {
            return Process.Start(new ProcessStartInfo(file, args) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(file)
            });
        }

        internal static string Hash(string path)
        {
            using (var file = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
        }

        internal void AcceptHashes(string exe, string manual)
        {
            hashes = exe + " " + manual;
        }

        internal void Prepare(Version version, CancellationToken token)
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            if (Path.GetFileName(exe) != AppInfo.Executable)
                throw new IOException("请将程序文件名恢复为「" + AppInfo.Executable + "」后再更新。");
            if (version <= AppInfo.Version || hashes == null)
                throw new InvalidDataException("未收到已验证的更高版本。");
            token.ThrowIfCancellationRequested();
            string copy = Path.Combine(DirectoryPath, Helper);
            File.Copy(exe, copy);
            using (var current = Process.GetCurrentProcess())
            using (var ready = CreateSignal(id, "ready"))
            {
                commit = CreateSignal(id, "commit");
                abort = CreateSignal(id, "cancel");
                cancelRegistration = token.Register(() => { if (!handedOff) abort.Set(); });
                worker = Start(copy, Apply + " " + id + " " + current.Id + " " + hashes);
                var watch = Stopwatch.StartNew();
                while (!ready.WaitOne(80))
                {
                    token.ThrowIfCancellationRequested();
                    if (worker.HasExited || watch.ElapsedMilliseconds > 15000)
                        throw new IOException("无法准备更新，请检查程序文件夹的写入权限和文件占用。");
                }
            }
        }

        internal void Commit()
        {
            if (worker == null || worker.HasExited || !commit.Set())
                throw new IOException("更新程序未能启动，已保留当前版本。");
            handedOff = true;
        }

        public void Dispose()
        {
            cancelRegistration.Dispose();
            if (!handedOff)
            {
                abort?.Set();
                if (worker == null) Clean(id);
                else
                {
                    Process pending = worker;
                    worker = null;
                    ThreadPool.QueueUserWorkItem(_ => {
                        using (pending)
                            if (pending.WaitForExit(30000)) Clean(id);
                    });
                }
            }
            worker?.Dispose();
            commit?.Dispose();
            abort?.Dispose();
        }

        static void Clean(string key)
        {
            string folder = Folder(key);
            try
            {
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return;
                foreach (string file in new[] { AppInfo.Executable, AppInfo.Manual, Helper })
                    File.Delete(Path.Combine(folder, file));
                Directory.Delete(folder, false);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static int RunWorker(string[] args)
        {
            Guid key;
            int pid;
            if (args.Length != 5 || !Guid.TryParseExact(args[1], "N", out key) ||
                !int.TryParse(args[2], out pid)) return 1;
            string id = key.ToString("N");
            string stage = Folder(id);
            string executing = Assembly.GetExecutingAssembly().Location;
            if (!string.Equals(executing, Path.Combine(stage, Helper), StringComparison.OrdinalIgnoreCase)) return 1;
            bool authorized = false;
            try
            {
                using (var ready = EventWaitHandle.OpenExisting(Signal(id, "ready")))
                using (var commit = EventWaitHandle.OpenExisting(Signal(id, "commit")))
                using (var abort = EventWaitHandle.OpenExisting(Signal(id, "cancel")))
                using (var parent = Process.GetProcessById(pid))
                {
                    string target = parent.MainModule.FileName;
                    if (Path.GetFileName(target) != AppInfo.Executable || Hash(target) != Hash(executing))
                        return 1;
                    using (var files = new UpdateFiles(Path.GetDirectoryName(target), id))
                    {
                        files.Stage(stage, args[3], args[4]);
                        ready.Set();
                        var gates = new WaitHandle[] { abort, commit };
                        int result;
                        do
                        {
                            result = WaitHandle.WaitAny(gates, 500);
                            if (result == WaitHandle.WaitTimeout && parent.HasExited)
                                result = WaitHandle.WaitAny(gates, 0) == 1 ? 1 : 0;
                        } while (result == WaitHandle.WaitTimeout);
                        if (result != 1) return 1;
                        authorized = true;
                        if (!parent.WaitForExit(30000))
                            throw new IOException("便签仍在运行，已停止更新。");
                        files.ApplyAndRestart(path => Restart(path, id));
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                if (authorized) MessageBox.Show("自动更新未完成。\n" + ex.Message,
                    AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
                return 1;
            }
        }

        static bool Restart(string path, string id)
        {
            using (var started = CreateSignal(id, "started"))
            using (var self = Process.GetCurrentProcess())
            using (var fresh = Start(path, Resume + " " + id + " " + self.Id))
            {
                var watch = Stopwatch.StartNew();
                while (!started.WaitOne(100))
                {
                    if (fresh.HasExited) return false;
                    if (watch.ElapsedMilliseconds > 30000)
                        throw new TimeoutException("新版仍在启动，已保留旧版备份。请确认启动结果。");
                }
                return true;
            }
        }

        internal static void Started(string[] args)
        {
            Guid key;
            int pid;
            if (args.Length != 3 || args[0] != Resume || !Guid.TryParseExact(args[1], "N", out key)
                || !int.TryParse(args[2], out pid)) return;
            string id = key.ToString("N");
            try
            {
                using (var started = EventWaitHandle.OpenExisting(Signal(id, "started")))
                    started.Set();
            }
            catch (WaitHandleCannotBeOpenedException) { return; }
            ThreadPool.QueueUserWorkItem(_ => {
                try
                {
                    using (var worker = Process.GetProcessById(pid))
                        if (!worker.WaitForExit(60000)) return;
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { return; }
                catch (System.ComponentModel.Win32Exception) { return; }
                Clean(id);
            });
        }
    }
}

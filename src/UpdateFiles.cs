using System;
using System.IO;
using System.Threading;

namespace DeskNotes
{
    // Keep each replacement and its backup on the destination volume. Never
    // enumerate the user's directory or extract an archive into it.
    internal sealed class UpdateFiles : IDisposable
    {
        readonly Item program, guide;

        sealed class Item
        {
            internal readonly string PathName;
            readonly string pending, backup;
            bool staged, installed, hadOriginal;
            string digest, original;

            internal Item(string directory, string leaf, string id)
            {
                PathName = Path.Combine(directory, leaf);
                string prefix = Path.Combine(directory, ".desknotes-" + id + "-" + leaf);
                pending = prefix + ".tmp";
                backup = prefix + ".bak";
            }

            internal void Stage(string directory, string expected, bool required)
            {
                hadOriginal = File.Exists(PathName);
                if ((!hadOriginal && required) || Directory.Exists(PathName) || File.Exists(backup))
                    throw new IOException("原文件位置不可用。");
                if (hadOriginal && (File.GetAttributes(PathName) & FileAttributes.ReadOnly) != 0)
                    throw new IOException("原文件为只读。");
                if (hadOriginal) original = UpdateSession.Hash(PathName);
                File.Copy(Path.Combine(directory, Path.GetFileName(PathName)), pending);
                staged = true;
                digest = expected;
                Verify();
            }

            void Verify()
            {
                if (!staged || UpdateSession.Hash(pending) != digest)
                    throw new InvalidDataException("更新文件已改变。");
            }

            internal void Install()
            {
                Verify();
                if (!IsOriginal())
                    throw new IOException("原文件已被其他程序更改，已停止替换。");
                if (hadOriginal) File.Replace(pending, PathName, backup);
                else File.Move(pending, PathName);
                installed = true;
                staged = false;
                if (UpdateSession.Hash(PathName) != digest)
                    throw new IOException("更新后的文件校验失败。");
            }

            internal bool IsOriginal()
            {
                if (!hadOriginal) return !File.Exists(PathName) && !Directory.Exists(PathName);
                return original != null && File.Exists(PathName) && UpdateSession.Hash(PathName) == original;
            }

            internal void Restore()
            {
                if (!installed) return;
                if (UpdateSession.Hash(PathName) != digest)
                    throw new IOException("文件在更新过程中被其他程序修改。");
                if (hadOriginal)
                {
                    if (UpdateSession.Hash(backup) != original)
                        throw new IOException("备份内容已变化。");
                    File.Replace(backup, PathName, null);
                }
                else File.Delete(PathName);
                installed = false;
            }

            internal void Clean(bool success)
            {
                try
                {
                    if (staged) File.Delete(pending);
                    if (success && installed && hadOriginal) File.Delete(backup);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        bool success;

        internal UpdateFiles(string directory, string id)
        {
            program = new Item(directory, AppInfo.Executable, id);
            guide = new Item(directory, AppInfo.Manual, id);
        }

        internal void Stage(string directory, string exeHash, string guideHash)
        {
            program.Stage(directory, exeHash, true);
            guide.Stage(directory, guideHash, false);
        }

        internal void ApplyAndRestart(Func<string,bool> start)
        {
            try
            {
                guide.Install();
                // Some virus scanners briefly hold an image after process exit.
                for (int attempt = 0; ; attempt++)
                {
                    try { program.Install(); break; }
                    catch (IOException ex) when (attempt < 10 && (ex.HResult & 0xffff) == 32)
                    {
                        Thread.Sleep(150);
                    }
                }
                if (!start(program.PathName)) throw new IOException("新版未能正常启动。");
                success = true;
            }
            catch (TimeoutException) { throw; } // Never swap a possibly live process.
            catch (Exception cause)
            {
                bool restored = true;
                foreach (var item in new[] { program, guide })
                {
                    try { item.Restore(); restored &= item.IsOriginal(); }
                    catch { restored = false; }
                }
                bool running = false;
                try { running = program.IsOriginal() && start(program.PathName); }
                catch { }
                string result = restored ? (running ? "已恢复并打开旧版。" : "已还原旧版文件，请手动打开程序。")
                    : "无法完全还原，请保留程序目录中的备份文件并核对原文件。";
                throw new IOException(result + "\n" + cause.Message, cause);
            }
        }

        public void Dispose()
        {
            guide.Clean(success);
            program.Clean(success);
        }
    }
}

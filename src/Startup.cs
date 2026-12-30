using System;
using System.IO;
using System.Runtime.InteropServices;

namespace DeskNotes
{
    // Only this user's shortcut is managed. The preference never travels in Data.
    internal sealed class Startup
    {
        private const string FileName = "桌面便签 (DeskNotes).lnk";
        private const string Owner = "登录后启动桌面便签 [DeskNotes.Startup.4EF88051]";
        private readonly string exePath, workingDir, startupDir, linkPath;
        private enum State { Missing, Other, Current, Moved }

        public Startup(string exePath, string startupDir = null)
        {
            if (string.IsNullOrWhiteSpace(exePath)) throw new ArgumentException("程序路径不能为空。", "exePath");
            this.exePath = Path.GetFullPath(exePath);
            workingDir = Path.GetDirectoryName(this.exePath);
            startupDir = startupDir ?? Environment.GetFolderPath(Environment.SpecialFolder.Startup,
                Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrWhiteSpace(startupDir)) throw new IOException("找不到当前用户的启动文件夹。");
            this.startupDir = Path.GetFullPath(startupDir);
            linkPath = Path.Combine(this.startupDir, FileName);
        }

        public bool Enabled { get { return Inspect() == State.Current; } }
        public bool NeedsRepair { get { return Inspect() == State.Moved; } }

        public void SetEnabled(bool value)
        {
            State state = Inspect();
            if (!value)
            {
                if (state == State.Current || state == State.Moved) File.Delete(linkPath);
                return;
            }
            if (state == State.Current) return;
            if (state == State.Other)
                throw new IOException("启动文件夹中有同名文件，已保留原文件，无法开启自启。\n" + linkPath);
            if (!File.Exists(exePath)) throw new FileNotFoundException("找不到便签程序。", exePath);
            Directory.CreateDirectory(startupDir);
            WithShortcut(link =>
            {
                link.TargetPath = exePath;
                link.WorkingDirectory = workingDir;
                link.Arguments = "";
                link.Description = Owner;
                link.Save();
            });
            if (!Enabled) throw new IOException("未能确认自启快捷方式，请检查启动文件夹。\n" + linkPath);
        }

        private State Inspect()
        {
            try
            {
                var attributes = File.GetAttributes(linkPath);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    return State.Other;
            }
            catch (FileNotFoundException) { return State.Missing; }
            catch (DirectoryNotFoundException) { return State.Missing; }

            // A matching name or target alone doesn't authorize replacing a user's shortcut.
            State state = State.Other;
            WithShortcut(link =>
            {
                if ((string)link.Description != Owner || !string.IsNullOrEmpty((string)link.Arguments)) return;
                state = string.Equals((string)link.TargetPath, exePath, StringComparison.OrdinalIgnoreCase)
                     && string.Equals((string)link.WorkingDirectory, workingDir, StringComparison.OrdinalIgnoreCase)
                     ? State.Current : State.Moved;
            });
            return state;
        }

        private void WithShortcut(Action<dynamic> action)
        {
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            object link = null;
            try
            {
                link = ((dynamic)shell).CreateShortcut(linkPath);
                action(link);
            }
            finally
            {
                if (link != null) Marshal.ReleaseComObject(link);
                Marshal.ReleaseComObject(shell);
            }
        }
    }
}

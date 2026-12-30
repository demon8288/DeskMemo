using System;
using System.IO;
using System.Runtime.InteropServices;

namespace DeskNotes
{
    internal static class StartupTests
    {
        private static void Check(bool pass, string message)
        {
            if (!pass) throw new Exception("FAILED: " + message);
            Console.WriteLine("PASS " + message);
        }

        private static void WriteTestLink(string path, string target, bool keepOwner = false)
        {
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            object link = null;
            try
            {
                link = ((dynamic)shell).CreateShortcut(path);
                ((dynamic)link).TargetPath = target;
                if (!keepOwner) ((dynamic)link).Description = "用户手动创建的快捷方式";
                ((dynamic)link).Save();
            }
            finally
            {
                if (link != null) Marshal.ReleaseComObject(link);
                Marshal.ReleaseComObject(shell);
            }
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                // Every instance uses a newly generated, isolated directory beside this test executable.
                string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "隔离测试 " + Guid.NewGuid().ToString("N"));
                string sandbox = Path.Combine(root, "模拟 启动目录");
                string original = Path.Combine(root, "原 始", "桌面 便签.exe");
                string moved = Path.Combine(root, "新 文件夹", "桌面 便签.exe");
                Console.WriteLine(root);
                Directory.CreateDirectory(Path.GetDirectoryName(original));
                Directory.CreateDirectory(Path.GetDirectoryName(moved));
                File.WriteAllText(original, "inert fixture");
                File.WriteAllText(moved, "inert fixture");
                var first = new Startup(original, sandbox);
                first.SetEnabled(false);
                Check(!first.Enabled && !first.NeedsRepair && !Directory.Exists(sandbox), "default off without side effects");
                first.SetEnabled(true);
                first.SetEnabled(true);
                string[] links = Directory.GetFiles(sandbox, "*.lnk");
                Check(links.Length == 1 && first.Enabled && !first.NeedsRepair, "one shortcut across repeated enables, Unicode and spaces");
                string manual = Path.Combine(sandbox, "用户创建.lnk");
                WriteTestLink(manual, original);
                string before = Convert.ToBase64String(File.ReadAllBytes(manual));
                var second = new Startup(moved, sandbox);
                Check(!second.Enabled && second.NeedsRepair, "moved directory detected");
                second.SetEnabled(true);
                Check(second.Enabled && !second.NeedsRepair && first.NeedsRepair, "new target and working directory saved");
                WriteTestLink(links[0], Path.Combine(root, "已移走.exe"), true);
                Check(!second.Enabled && second.NeedsRepair, "missing shortcut target detected");
                second.SetEnabled(true);
                Check(second.Enabled && !second.NeedsRepair, "missing shortcut target repaired");
                second.SetEnabled(false);
                second.SetEnabled(false);
                Check(!File.Exists(links[0]) && !second.Enabled && !second.NeedsRepair, "disable is idempotent");
                first.SetEnabled(true);
                second.SetEnabled(false);
                Check(!File.Exists(links[0]), "can remove stale owned shortcut");
                Check(before == Convert.ToBase64String(File.ReadAllBytes(manual)), "unrelated shortcut untouched");

                WriteTestLink(links[0], moved);
                string foreign = Convert.ToBase64String(File.ReadAllBytes(links[0]));
                second.SetEnabled(false);
                bool refused = false;
                try { second.SetEnabled(true); }
                catch (IOException) { refused = true; }
                Check(refused && !second.Enabled && !second.NeedsRepair &&
                    foreign == Convert.ToBase64String(File.ReadAllBytes(links[0])), "same name and target without owner marker protected");
                bool failed = false;
                try { new Startup(moved, original).SetEnabled(true); } // Folder path is an existing file.
                catch (IOException) { failed = true; }
                Check(failed, "startup directory error surfaced");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}

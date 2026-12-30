using System;
using System.IO;
using System.Linq;
using System.Text;

namespace DeskNotes
{
    internal static class StorageTests
    {
        private static int passed;
        private static void Check(bool success, string name)
        {
            if (!success) throw new Exception("Failed: " + name);
            Console.WriteLine("OK " + ++passed + " " + name);
        }

        private static void Throws<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { Check(true, name); return; }
            throw new Exception("Expected " + typeof(T).Name + ": " + name);
        }

        public static int Main(string[] args)
        {
            if (args.Length != 1)
            {
                Console.Error.WriteLine("Usage: StorageTests.exe <test output directory>");
                return 2;
            }
            string root = Path.Combine(Path.GetFullPath(args[0]), Guid.NewGuid().ToString("N"));
            string dir = Path.Combine(root, "便携版 A", "Data");
            string file = Path.Combine(dir, "notes.json");
            string bak = Path.Combine(dir, "notes.bak");
            Console.WriteLine("Output: " + root);
            var store = new Store(dir);
            var data = store.Load();
            var a = data.Notes.Single();
            Check(a.Title == "我的待办" && a.Width == 320 && a.Height == 0 &&
                  a.X == -99999 && a.Y == -99999 && !data.PrivateMode &&
                  a.Items.Count == 0 && data.History.Count == 0, "empty start");
            var b = data.AddNote();
            var c = data.AddNote();
            Check(a.Color == 0 && b.Color == 1 && c.Color == 2, "first three colors");
            var cycle = NotesData.Create();
            Check(Enumerable.Range(1, 18).All(i => cycle.AddNote().Color == (i % 6)),
                  "color cycle");

            data.PrivateMode = true;
            a.Title = "课程开发《第 1 课》";
            b.Title = a.Title;
            b.Color = 4;
            b.X = -1902.625;
            b.Y = 940.25;
            b.Width = 420.75;
            b.Height = 326.5;
            string text = "复核 Excel \"答案\" / 🥇\r\n第2轮，预算 ¥100，<>&\\";
            var first = new Todo { Text = text };
            var second = new Todo { Text = text };
            var third = new Todo { Text = "确认时间" };
            a.Items.AddRange(new[] { first, second, third });
            b.Items.Add(new Todo { Text = text });
            store.Save(data);
            var before = File.ReadAllBytes(file);
            var done = data.Complete(a, second);
            store.Save(data);
            Check(a.Items.SequenceEqual(new[] { first, third }) && b.Items.Single().Text == text &&
                  done.Index == 1 && done.Id == second.Id && done.NoteId == a.Id,
                  "duplicate text on multiple notes");
            Check(before.SequenceEqual(File.ReadAllBytes(bak)), "previous committed backup");
            Throws<InvalidOperationException>(() => data.Complete(a, second), "reject repeated complete");
            var doneB = data.Complete(b, b.Items.Single());
            store.Save(data);
            Check(data.History.SequenceEqual(new[] { doneB, done }), "newest completion first");

            string copy = Path.Combine(root, "换电脑 B", "Data");
            Directory.CreateDirectory(copy);
            foreach (var path in Directory.GetFiles(dir))
                File.Copy(path, Path.Combine(copy, Path.GetFileName(path)));
            var onB = new Store(copy);
            var moved = onB.Load();
            var movedNote = moved.Notes[1];
            Check(moved.PrivateMode && movedNote.Color == b.Color && movedNote.X == b.X &&
                  movedNote.Y == b.Y && movedNote.Width == b.Width && movedNote.Height == b.Height &&
                  movedNote.Title == b.Title && moved.History[1].Text == text &&
                  moved.History[1].CompletedUtc.Kind == DateTimeKind.Utc, "portable copy and Unicode");
            var record = moved.History[1];
            var target = moved.Restore(record);
            Check(target.Id == a.Id && target.Items[1].Id == second.Id && target.Items[2].Id == third.Id,
                  "restore to source note and position");
            Throws<InvalidOperationException>(() => moved.Restore(record), "reject repeated undo");
            moved.Notes.Remove(movedNote);
            var reborn = moved.Restore(moved.History.Single());
            Check(reborn.Id == b.Id && reborn.Title == b.Title && reborn.Color == b.Color &&
                  reborn.Items.Single().Id == doneB.Id, "recreate deleted source note");
            onB.Save(moved);
            Check(new Store(copy).Load().History.Count == 0 &&
                  new Store(dir).Load().History.Count == 2, "copy is independent");

            data.History.Remove(done);
            store.Save(data);
            var restarted = new Store(dir).Load();
            Check(restarted.History.Single().Id == doneB.Id &&
                  !restarted.Notes.SelectMany(n => n.Items).Any(t => t.Id == second.Id),
                  "history deletion survives restart without merging backup");
            var saved = File.ReadAllBytes(file);
            using (var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                data.Complete(a, first);
                Throws<IOException>(() => store.Save(data), "sharing violation on atomic replace");
                Check(File.ReadAllBytes(file).SequenceEqual(saved), "failed commit preserves current data");
            }
            Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "failed commit leaves no staging file");
            store.Save(data);
            Check(new Store(dir).Load().History.Count == 2, "retry succeeds after file unlocked");
            var invalid = new Store(dir).Load();
            invalid.Notes[0].Items.Add(new Todo { Id = invalid.History[0].Id });
            Throws<InvalidDataException>(() => store.Save(invalid), "reject task duplicated in history");
            invalid.Notes[0].Items.Clear();
            invalid.Notes[0].X = double.NaN;
            Throws<InvalidDataException>(() => store.Save(invalid), "reject invalid coordinates");

            var conflicting = new Store(dir);
            var old = conflicting.Load();
            data.PrivateMode = false;
            store.Save(data);
            Throws<IOException>(() => conflicting.Save(old), "detect externally changed data");
            Check(!new Store(dir).Load().PrivateMode, "preserve latest snapshot");
            string corrupt = Path.Combine(root, "损坏");
            Directory.CreateDirectory(corrupt);
            string broken = Path.Combine(corrupt, "notes.json");
            File.WriteAllText(broken, "{\"Notes\":[", Encoding.UTF8);
            var bad = new Store(corrupt);
            Throws<InvalidDataException>(() => bad.Load(), "reject truncated JSON");
            Throws<IOException>(() => bad.Save(NotesData.Create()), "prevent overwriting unreadable file");
            Check(File.ReadAllText(broken) == "{\"Notes\":[", "retain original bytes");
            string orphan = Path.Combine(root, "孤立备份");
            Directory.CreateDirectory(orphan);
            File.Copy(bak, Path.Combine(orphan, "notes.bak"));
            Throws<InvalidDataException>(() => new Store(orphan).Load(), "never auto-import stale history");
            var blocked = Path.Combine(root, "不可写路径");
            File.WriteAllText(blocked, "test");
            Throws<IOException>(() => new Store(blocked).Save(data), "failed first write is visible to UI");
            Console.WriteLine("All " + passed + " checks passed.");
            return 0;
        }
    }
}

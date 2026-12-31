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

        private static void LegacyFile(string folder)
        {
            Directory.CreateDirectory(folder);
            const string original = @"{""Version"":1,""NextColor"":1,""PrivateMode"":false,
                ""Notes"":[{""Id"":""n"",""Title"":""原有便签"",""Color"":0,""X"":20,""Y"":50,
                    ""Width"":320,""Height"":0,""Items"":[{""Id"":""a"",""Text"":""待办""}]}],
                ""History"":[{""Id"":""b"",""Text"":""已完成"",""Color"":0,""Index"":1,
                    ""CompletedUtc"":""\/Date(1760000000000)\/"",""NoteId"":""n"",""NoteTitle"":""原有便签""}]}";
            File.WriteAllText(Path.Combine(folder,"notes.json"),original,new UTF8Encoding(false));
            var store = new Store(folder);
            var data = store.Load();
            var note = data.Notes.Single();
            var task = note.Items.Single();
            var done = data.History.Single();
            Check(data.TextSize == NoteTextSize.Standard, "legacy files use standard body text");
            Check(note.Transparency == 0 && !task.Pinned && !done.Pinned && !task.DueUtc.HasValue &&
                !done.DueUtc.HasValue && note.Title == done.NoteTitle && task.Text == "待办" && done.Text == "已完成",
                "open v1.0 note and completion without new fields");
            note.Transparency = 35;
            data.TextSize = NoteTextSize.Large;
            task.Pinned = true;
            var due = DateTime.UtcNow.Date.AddDays(2);
            task.DueUtc = due;
            data.Complete(note,task);
            store.Save(data);
            var reloaded = new Store(folder).Load();
            Check(reloaded.TextSize == NoteTextSize.Large, "upgrade persists the shared size");
            Check(File.ReadAllText(Path.Combine(folder,"notes.bak")) == original &&
                reloaded.Notes.Single().Transparency == 35 && reloaded.History[1].Id == done.Id &&
                reloaded.History[0].Pinned && reloaded.History[0].DueUtc == due &&
                reloaded.History[0].DueUtc.Value.Kind == DateTimeKind.Utc,
                "upgrade preserves original backup, old history, new reminder and pin");
            var restored = reloaded.Restore(reloaded.History.First());
            Check(restored.Items.Single().DueUtc == due && restored.Items[0].Pinned, "restore saved reminder and pin");
            note.Transparency = -1;
            Throws<InvalidDataException>(() => store.Save(data), "reject negative transparency");
            note.Transparency = Note.MaxTransparency + 1;
            Throws<InvalidDataException>(() => store.Save(data), "reject excessive transparency");
            note.Transparency = 10;
            done.DueUtc = DateTime.Now;
            Throws<InvalidDataException>(() => store.Save(data), "reject local reminder in persisted data");
        }

        private static void SharedTextSize(string folder)
        {
            var store = new Store(folder);
            var data = store.Load();
            Check(data.TextSize == NoteTextSize.Standard, "first launch uses standard body text");
            var first = data.Notes.Single();
            var task = new Todo { Text = "重点事项", Pinned = true };
            first.Items.Add(task);
            data.TextSize = NoteTextSize.Large;
            data.Complete(first, task);
            data.Notes.Clear();
            data.TextSize = NoteTextSize.Small;
            store.Save(data);
            data = store.Load();
            Check(data.Notes.Count == 0 && data.TextSize == NoteTextSize.Small,
                "keep the new size without any open notes");
            var restored = data.Restore(data.History.Single());
            data.AddNote(restored);
            data.AddNote();
            Check(data.TextSize == NoteTextSize.Small && restored.Items.Single().Pinned,
                "restoring and creating notes cannot replace the global size");
            data.TextSize = NoteTextSize.Standard;
            store.Save(data);
            data = store.Load();
            Check(data.TextSize == NoteTextSize.Standard && data.Notes.Count == 3,
                "standard reset survives restart");
            data.TextSize = (NoteTextSize)99;
            Throws<InvalidDataException>(() => store.Save(data), "reject unknown text size");
            Check(store.Load().TextSize == NoteTextSize.Standard, "invalid size preserves last save");
        }

        private static void TransparencyDefaults(string folder)
        {
            var store = new Store(folder);
            var data = store.Load();
            var first = data.Notes.Single();
            Check(first.Transparency == 0, "new profile is opaque");
            // v1.1.0 persisted per-note transparency only.
            first.Transparency = 40;
            store.Save(data);
            data = store.Load();
            first = data.Notes.Single();
            var second = data.AddNote();
            Check(second.Transparency == 40 && second.Color == 1 && second.Items.Count == 0,
                "v1.1.0 fallback copies transparency without changing color sequence");
            data.SetTransparency(second,15);
            var third = data.AddNote(first);
            Check(third.Transparency == 40 && first.Transparency == 40 && second.Transparency == 15,
                "source overrides remembered value without changing other notes");
            store.Save(data);
            data = store.Load();
            Check(data.AddNote().Transparency == 15, "restart remembers last adjustment over last creation");
            data.SetTransparency(data.Notes[0],0);
            store.Save(data);
            data = store.Load();
            Check(data.AddNote().Transparency == 0, "remembered reset overrides a nonzero previous note");
            data.SetTransparency(data.Notes[0],25);
            data.Notes.Clear();
            store.Save(data);
            data = store.Load();
            Check(data.AddNote().Transparency == 25, "remember preference after deleting all notes");
            Throws<ArgumentOutOfRangeException>(() => data.SetTransparency(data.Notes[0],61),
                "reject invalid adjustment");
            Check(data.Notes[0].Transparency == 25 && data.AddNote().Transparency == 25,
                "invalid adjustment affects neither source nor preference");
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
            LegacyFile(Path.Combine(root,"升级测试"));
            SharedTextSize(Path.Combine(root,"全局字号"));
            TransparencyDefaults(Path.Combine(root,"透明度"));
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

using System;
using System.IO;
using System.Linq;
using System.Text;

namespace DeskNotes
{
    internal static class OrderTests
    {
        private static int passed;

        private static void Check(bool success, string name)
        {
            if (!success) throw new Exception("Failed: " + name);
            Console.WriteLine("OK " + ++passed + " " + name);
        }

        // Every row has the same caption. Only its stable ID distinguishes it.
        private static void Fill(Note note, string ids)
        {
            foreach (char id in ids)
                note.Items.Add(new Todo { Id = id.ToString(), Text = "核对参考答案" });
        }

        private static Todo Item(Note note, char id)
        {
            return note.Items.Single(t => t.Id == id.ToString());
        }

        private static void Toggle(Note note, string ids)
        {
            foreach (char id in ids) note.TogglePin(Item(note, id));
        }

        private static void Move(Note note, char id, char target, bool after)
        {
            if (!note.MoveWithinGroup(Item(note, id), Item(note, target), after))
                throw new Exception("Move rejected: " + id + (after ? " after " : " before ") + target);
        }

        // The separator marks the boundary between pinned and ordinary rows.
        private static void Order(Note note, string expected, string name)
        {
            var shown = note.OrderedItems().ToArray();
            int pins = shown.TakeWhile(t => t.Pinned).Count();
            string actual = string.Concat(shown.Select(t => t.Id)).Insert(pins, "|");
            Check(actual == expected && !shown.Skip(pins).Any(t => t.Pinned) &&
                shown.Length == note.Items.Count && !note.Items.Except(shown).Any(),
                name + " (expected " + expected + ", got " + actual + ")");
        }

        private static void ManualOrder(string folder)
        {
            var store = new Store(folder);
            var data = store.Load();
            var note = data.Notes.Single();
            var other = data.AddNote();
            Fill(note, "ABCDEF");
            Fill(other, "XY");
            Toggle(other, "Y");
            Toggle(note, "ECB");
            Order(note, "ECB|ADF", "pins follow click order even in reverse");
            Move(note, 'B', 'C', false);
            Move(note, 'E', 'B', true);
            Order(note, "BEC|ADF", "move pins before and after a target");
            Check(string.Concat(note.Items.Select(t => t.Id)) == "ABCDEF",
                "moving pins preserves the underlying ordinary positions");

            Move(note, 'F', 'A', false);
            Order(note, "BEC|FAD", "move an ordinary row past hidden pin positions");
            var a = Item(note, 'A');
            var b = Item(note, 'B');
            var x = Item(other, 'X');
            Check(!note.MoveWithinGroup(a, b, false) && !note.MoveWithinGroup(b, a, true) &&
                !note.MoveWithinGroup(a, x, true) && !note.MoveWithinGroup(x, a, false) &&
                !note.MoveWithinGroup(a, a, true), "reject cross-group, cross-note and self moves");
            Check(!note.MoveWithinGroup(a, Item(note, 'D'), false) &&
                !note.MoveWithinGroup(b, Item(note, 'E'), false),
                "adjacent no-op drops leave even the hidden positions untouched");
            Order(note, "BEC|FAD", "invalid drops leave both groups unchanged");
            Order(other, "Y|X", "each note has its own order");
            store.Save(data);
            data = new Store(folder).Load();
            note = data.Notes.Single(n => n.Id != other.Id);
            Order(note, "BEC|FAD", "both manually arranged groups survive restart");
            Toggle(note, "B");
            Order(note, "EC|FABD", "unpin returns to the ordinary position after A");
            Toggle(note, "B");
            Order(note, "ECB|FAD", "re-pinning appends to the current pinned order");
            Toggle(note, "CEB");
            Order(note, "|FABCDE", "unpinning in another order restores ordinary positions");
            Move(note, 'A', 'D', true);
            Order(note, "|FBCDAE", "move an ordinary row down after its target");
        }

        private static void SameGap()
        {
            foreach (bool after in new[] { false, true })
            {
                var note = new Note();
                Fill(note, "ABCD");
                Toggle(note, "B");
                Move(note, 'D', after ? 'A' : 'C', after);
                Toggle(note, "B");
                Order(note, "|ABDC", "same upward gap preserves hidden slot on either side");
                Toggle(note, "D");
                Move(note, 'A', after ? 'B' : 'C', after);
                Toggle(note, "D");
                Order(note, "|BADC", "same downward gap preserves hidden slot on either side");
            }
        }

        private static void RestoreAfterReorder(string folder)
        {
            var store = new Store(folder);
            var data = store.Load();
            var note = data.Notes.Single();
            Fill(note, "ABCDEFGH");
            Toggle(note, "HDBF");
            Move(note, 'F', 'D', false);
            Move(note, 'G', 'C', false);
            Order(note, "HFDB|AGCE", "manually ordered same-name rows before completion");
            data.Complete(note, Item(note, 'D'));
            data.Complete(note, Item(note, 'C'));
            Move(note, 'B', 'F', false);
            Move(note, 'E', 'G', false);
            Order(note, "HBF|AEG", "reverse both pairs of surviving neighbors");
            store.Save(data);
            data = new Store(folder).Load();
            note = data.Restore(data.History.Single(d => d.Id == "D"));
            Order(note, "HBFD|AEG", "restore pin after its old predecessor despite reordered neighbors");
            data.Restore(data.History.Single());
            Order(note, "HBFD|AEGC", "restore ordinary row after its old predecessor without undoing moves");
        }

        private static void MissingNeighbors(bool bothMissing)
        {
            var data = NotesData.Create();
            var note = data.Notes.Single();
            Fill(note, "ABCDEFGH");
            Toggle(note, "HFDB");
            // D was between F and B, C was between A and E.
            var pin = data.Complete(note, Item(note, 'D'));
            var normal = data.Complete(note, Item(note, 'C'));
            Toggle(note, "FA");
            if (bothMissing)
                Toggle(note, "BE");
            else
            {
                Move(note, 'B', 'A', true);
                Move(note, 'E', 'G', true);
            }
            data.Restore(pin);
            data.Restore(normal);
            if (bothMissing)
                Order(note, "HAED|BFGC", "neighbors in the other group do not prevent a group-tail fallback");
            else
                Order(note, "HADB|FGCE", "use the moved successor when the predecessor changed groups");
        }

        private static void CompletedNeighbors()
        {
            var data = NotesData.Create();
            var note = data.Notes.Single();
            Fill(note, "ABCDEFGH");
            Toggle(note, "HFDB");
            var pin = data.Complete(note, Item(note, 'D'));
            var normal = data.Complete(note, Item(note, 'C'));
            foreach (char id in "FBAE") data.Complete(note, Item(note, id));
            data.Restore(pin);
            data.Restore(normal);
            Order(note, "HD|GC", "when both neighbors are gone, append to the original group");
        }

        private static void BatchRecovery(string folder)
        {
            var store = new Store(folder);
            var data = store.Load();
            var note = data.Notes.Single();
            Fill(note, "ABCDEFG");
            Toggle(note, "GBD");
            Move(note, 'D', 'B', false);
            Move(note, 'F', 'A', false);
            Order(note, "GDB|FACE", "both groups arranged before batch completion");
            var done = data.Complete(note, Item(note, 'B'));
            data.Restore(done);
            Order(note, "GDB|FACE", "immediate undo keeps the manually arranged pin position");
            Toggle(note, "B");
            Order(note, "GD|FABCE", "restored pin retains its original ordinary position");
            Toggle(note, "B");

            foreach (char id in "DCGAEBF") data.Complete(note, Item(note, id));
            data.Notes.Remove(note);
            var other = data.AddNote();
            Fill(other, "XYZ");
            Toggle(other, "ZX");
            data.Complete(other, Item(other, 'Z'));
            store.Save(data);
            store = new Store(folder);
            data = store.Load();
            var selection = data.History.AsEnumerable().Reverse().ToArray();
            var affected = data.ApplyHistory(selection, true);
            Check(affected != null && affected.Count == 2 && data.Notes.Count == 2 &&
                data.History.Count == 0, "batch restore recreates the deleted source exactly once");
            Order(data.Notes.Single(n => n.Id == note.Id), "GDB|FACE",
                "recreate both groups in order regardless of selection order");
            Order(data.Notes.Single(n => n.Id == other.Id), "ZX|Y", "restore the other note independently");
            store.Save(data);
            data = new Store(folder).Load();
            Order(data.Notes.Single(n => n.Id == note.Id), "GDB|FACE", "batch order survives restart");
        }

        private static void Legacy(string folder)
        {
            const string legacy = @"{""Version"":1,""NextColor"":1,""PrivateMode"":false,
                ""Notes"":[{""Id"":""n"",""Title"":""旧便签"",""Color"":0,""X"":20,""Y"":50,
                    ""Width"":320,""Height"":0,""Items"":[{""Id"":""A"",""Text"":""事项""},
                    {""Id"":""C"",""Text"":""事项"",""Pinned"":true},{""Id"":""B"",""Text"":""事项""},
                    {""Id"":""D"",""Text"":""事项"",""Pinned"":true}]}],
                ""History"":[{""Id"":""H"",""Text"":""事项"",""Color"":0,""Index"":0,""Pinned"":true,
                    ""CompletedUtc"":""\/Date(1760000000000)\/"",""NoteId"":""n"",""NoteTitle"":""旧便签""}]}";
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "notes.json"), legacy, new UTF8Encoding(false));
            var store = new Store(folder);
            var data = store.Load();
            var note = data.Notes.Single();
            Order(note, "CD|AB", "legacy pins keep their visible list order");
            Move(note, 'D', 'C', false);
            data.Restore(data.History.Single());
            Order(note, "DCH|AB", "legacy history pin joins the tail regardless of its old index");
            Toggle(note, "A");
            store.Save(data);
            Order(new Store(folder).Load().Notes.Single(), "DCHA|B", "upgraded pins accept new clicks and persist");
        }

        public static int Main()
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "OrderTests-" + Guid.NewGuid().ToString("N"));
            Console.WriteLine("Output: " + root);
            ManualOrder(Path.Combine(root, "manual"));
            SameGap();
            RestoreAfterReorder(Path.Combine(root, "neighbors"));
            MissingNeighbors(false);
            MissingNeighbors(true);
            CompletedNeighbors();
            BatchRecovery(Path.Combine(root, "batch"));
            Legacy(Path.Combine(root, "legacy"));
            Console.WriteLine("All " + passed + " checks passed.");
            return 0;
        }
    }
}

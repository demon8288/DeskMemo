using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DeskNotes
{
    internal static class BatchTests
    {
        static int passed;

        static void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("FAIL " + name);
            Console.WriteLine("PASS " + ++passed + " " + name);
        }

        static bool HasUndo(DependencyObject root)
        {
            var button = root as Button;
            if (button != null && button.IsVisible && (button.Content as string ?? "").Contains("撤销"))
                return true;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (HasUndo(VisualTreeHelper.GetChild(root, i))) return true;
            return false;
        }

        static DoneItem Complete(Board board, Note note, Todo item)
        {
            if (!board.Complete(note, item)) throw new Exception("Cannot prepare history: " + board.Failure);
            return board.Data.History.First();
        }

        static void Run(string folder)
        {
            var file = Path.Combine(folder, "notes.json");
            var backup = Path.Combine(folder, "notes.bak");
            var future = DateTime.UtcNow.Date.AddDays(2);
            const string sameText = "核对名单";
            using (var board = new Board(new Store(folder)))
            {
                var data = board.Data;
                var a = data.Notes.Single();
                var b = data.AddNote();
                var c = data.AddNote();
                a.Title = b.Title = "培训安排";
                var first = new Todo { Text = "保留第一条" };
                var pin = new Todo { Text = sameText, Pinned = true, DueUtc = future };
                var next = new Todo { Text = sameText };
                var last = new Todo { Text = "保留最后一条" };
                var other = new Todo { Text = sameText };
                var expired = new Todo { Text = "发通知" };
                var keep = new Todo { Text = sameText };
                a.Items.AddRange(new[] { first, pin, next, last });
                b.Items.AddRange(new[] { other, expired });
                c.Items.Add(keep);
                board.Start(false);

                var one = Complete(board, a, pin);
                var two = Complete(board, b, other);
                var three = Complete(board, a, next);
                var four = Complete(board, b, expired);
                four.DueUtc = DateTime.UtcNow.AddHours(-1);
                var untouched = Complete(board, c, keep);
                board.RemoveNote(b);
                var selection = new[] { one, two, three, four };
                var original = data.History.ToArray();
                var before = File.ReadAllBytes(file);
                Check(!board.Windows.ContainsKey(b) && HasUndo(board.Windows[a]) && HasUndo(board.Windows[c]),
                    "removed source and two independent undo buttons");
                Check(!board.RestoreHistory(null) && !board.DeleteHistory(new DoneItem[0]) &&
                    !board.RestoreHistory(new[] { one, null }) && !board.DeleteHistory(new[] { one, one }) &&
                    !board.RestoreHistory(new[] { one, new DoneItem { Id = two.Id } }) &&
                    data.History.SequenceEqual(original) && File.ReadAllBytes(file).SequenceEqual(before),
                    "invalid, duplicate or foreign entries reject the entire selection");

                first.Text = "尚未保存的修改";
                board.Change();
                using (var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Check(!board.RestoreHistory(selection) && board.Failure != null &&
                        data.History.SequenceEqual(original) && data.Notes.SequenceEqual(new[] { a, c }) &&
                        a.Items.SequenceEqual(new[] { first, last }) && first.Text == "尚未保存的修改",
                        "failed restore rolls back references, ordering and new note, preserving pending edits");
                    Check(board.Windows.Count == 2 && HasUndo(board.Windows[a]) && HasUndo(board.Windows[c]) &&
                        File.ReadAllBytes(file).SequenceEqual(before), "failed restore leaves windows, undo and disk intact");
                }

                Check(board.RestoreHistory(selection) && board.Failure == null && data.History.Single() == untouched &&
                    File.ReadAllBytes(backup).SequenceEqual(before), "retry restores selected entries in a single commit");
                Check(a.Items.Select(t => t.Id).SequenceEqual(new[] { first.Id, pin.Id, next.Id, last.Id }) &&
                    a.Items[1].Pinned && a.Items[1].DueUtc == future,
                    "same-index removals replay in reverse completion order, preserving pin and future reminder");
                var recreated = data.Notes.Single(n => n.Id == b.Id);
                Check(recreated.Title == b.Title && recreated.Color == b.Color &&
                    recreated.Items.Select(t => t.Id).SequenceEqual(new[] { other.Id, expired.Id }) &&
                    !recreated.Items[1].DueUtc.HasValue && board.Windows[recreated].IsVisible,
                    "recreate deleted source once by ID, dropping expired reminder");
                Check(!HasUndo(board.Windows[a]) && HasUndo(board.Windows[c]), "restore clears only affected undo");
                var saved = new Store(folder).Load();
                Check(saved.Notes.Single(n => n.Id == a.Id).Items[0].Text == first.Text &&
                    saved.Notes.Single(n => n.Id == a.Id).Items[1].DueUtc == future &&
                    saved.History.Single().Id == keep.Id, "restored data survives reload");
                Check(!board.DeleteHistory(new[] { untouched, one }) && !board.RestoreHistory(selection) &&
                    data.History.Single() == untouched, "reject stale references after restore");

                var deletes = new[] { Complete(board, a, a.Items[1]), Complete(board, recreated, recreated.Items[0]) };
                before = File.ReadAllBytes(file);
                original = data.History.ToArray();
                using (var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Check(!board.DeleteHistory(deletes) && board.Failure != null && data.History.SequenceEqual(original) &&
                        File.ReadAllBytes(file).SequenceEqual(before) && HasUndo(board.Windows[a]) &&
                        HasUndo(board.Windows[recreated]), "failed delete preserves every entry and undo");
                }
                Check(board.DeleteHistory(deletes) && board.Failure == null && data.History.Single() == untouched &&
                    File.ReadAllBytes(backup).SequenceEqual(before), "retry deletes only selected IDs in a single commit");
                Check(!HasUndo(board.Windows[a]) && !HasUndo(board.Windows[recreated]) && HasUndo(board.Windows[c]),
                    "delete clears undo for both affected notes only");
                Check(!board.RestoreHistory(new[] { untouched, deletes[1] }) &&
                    !board.DeleteHistory(deletes) && data.History.Single() == untouched, "reject stale references after delete");
                board.TogglePrivacy();
                Check(!board.RestoreHistory(new[] { untouched }) && !board.DeleteHistory(new[] { untouched }) &&
                    data.History.Single() == untouched && board.Windows.Values.All(w => !w.IsVisible),
                    "privacy mode rejects both operations");
                saved = new Store(folder).Load();
                Check(saved.History.Single().Id == keep.Id && !saved.Notes.SelectMany(n => n.Items)
                    .Any(t => t.Id == pin.Id || t.Id == other.Id), "deletion persists and leaves unselected history intact");
            }
        }

        [STAThread]
        public static int Main()
        {
            var folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Run-" + Guid.NewGuid().ToString("N"), "Data");
            Console.WriteLine(folder);
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try { Run(folder); return 0; }
            catch (Exception ex) { Console.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
    }
}

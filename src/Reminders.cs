using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace DeskNotes
{
    internal sealed partial class Board
    {
        readonly DispatcherTimer reminders = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly Dictionary<Todo,ReminderEditor> editors = new Dictionary<Todo,ReminderEditor>();
        ReminderWindow alert;

        void StartReminders()
        {
            reminders.Tick += OnReminderTick;
            CheckReminders();
        }

        void OnReminderTick(object sender, EventArgs e)
        {
            CheckReminders();
        }

        void HideReminders()
        {
            reminders.Stop();
            alert?.Dismiss();
            foreach (var editor in editors.Values.ToArray()) editor.Close();
        }

        void StopReminders()
        {
            reminders.Tick -= OnReminderTick;
            HideReminders();
        }

        void CloseEditor(Todo item)
        {
            ReminderEditor editor;
            if (editors.TryGetValue(item, out editor)) editor.Close();
        }

        internal void EditReminder(Note note, Todo item)
        {
            if (disposed || IsHidden || !Windows.ContainsKey(note) || !note.Items.Contains(item)) return;
            ReminderEditor editor;
            if (!editors.TryGetValue(item, out editor))
            {
                editor = new ReminderEditor(item.Text, item.DueUtc, due => SetReminder(note, item, due));
                editors.Add(item, editor);
                editor.Closed += (s,e) => editors.Remove(item);
                editor.Show();
            }
            if (editor.WindowState == WindowState.Minimized) editor.WindowState = WindowState.Normal;
            editor.Activate();
        }

        internal bool SetReminder(Note note, Todo item, DateTime? dueUtc)
        {
            if (!SaveReminder(note, item, dueUtc)) return false;
            CheckReminders();
            return true;
        }

        internal void CancelReminder(Note note, Todo item)
        {
            if (SetReminder(note, item, null)) CloseEditor(item);
        }

        bool SaveReminder(Note note, Todo item, DateTime? dueUtc)
        {
            if (disposed || IsHidden || !Windows.ContainsKey(note) || !note.Items.Contains(item)) return false;
            if (dueUtc.HasValue && (dueUtc.Value.Kind != DateTimeKind.Utc || dueUtc.Value <= DateTime.UtcNow))
                return false;
            var previous = item.DueUtc;
            item.DueUtc = dueUtc;
            if (!Commit(() => item.DueUtc = previous)) return false;
            Windows[note].RefreshReminder(item);
            return true;
        }

        // Keep each due time until the user acknowledges or postpones it. A
        // restart, sleep or presentation can delay an alert but never consume it.
        void CheckReminders()
        {
            if (disposed || IsHidden) return;
            DateTime now = DateTime.UtcNow;
            int count = 0;
            bool scheduled = false, showing = false;
            Note firstNote = null;
            Todo first = null;
            foreach (var note in Data.Notes)
            {
                foreach (var item in note.Items)
                {
                    if (!item.DueUtc.HasValue) continue;
                    scheduled = true;
                    if (item.DueUtc.Value > now) continue;
                    ++count;
                    if (alert != null && alert.Item == item) showing = true;
                    if (first == null || item.DueUtc < first.DueUtc)
                    {
                        first = item;
                        firstNote = note;
                    }
                }
            }
            if (scheduled) reminders.Start();
            else reminders.Stop();
            if (!showing) alert?.Dismiss();
            if (first == null) return;
            if (alert == null)
            {
                alert = new ReminderWindow(firstNote, first, due => {
                    if (!SaveReminder(firstNote, first, due)) return false;
                    CloseEditor(first);
                    return true;
                });
                alert.Closed += (s,e) => {
                    alert = null;
                    if (!disposed && !IsHidden)
                        reminders.Dispatcher.BeginInvoke(new Action(CheckReminders));
                };
                alert.UpdateText(count);
                alert.Show();
            }
            else alert.UpdateText(count);
        }
    }
}

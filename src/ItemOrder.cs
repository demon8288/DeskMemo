using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace DeskNotes
{
    // Anchor to identities, not text or a row number that can change after a drag.
    [DataContract]
    internal sealed class ItemPosition
    {
        [DataMember(EmitDefaultValue = false)] string previous;
        [DataMember(EmitDefaultValue = false)] string next;

        internal ItemPosition(List<Todo> list, Todo item)
        {
            int index = list.IndexOf(item);
            if (index > 0) previous = list[index - 1].Id;
            if (index + 1 < list.Count) next = list[index + 1].Id;
        }

        internal int Locate(List<Todo> list)
        {
            int index = previous == null ? -1 : list.FindIndex(t => t.Id == previous);
            if (index >= 0) return index + 1;
            index = next == null ? -1 : list.FindIndex(t => t.Id == next);
            return index >= 0 ? index : list.Count;
        }
    }

    internal sealed partial class Note
    {
        // Items keeps each starred task's place for unpinning. Only the stars
        // need a separate order. Replace its array so a failed save can roll back.
        List<Todo> Group(bool pinned)
        {
            var group = Items.Where(t => t.Pinned == pinned);
            if (!pinned || PinOrder == null) return group.ToList();
            var byId = group.ToDictionary(t => t.Id);
            return PinOrder.Select(id => byId[id]).ToList();
        }

        void StorePins(List<Todo> pins)
        {
            PinOrder = pins.Count < 2 ? null : pins.Select(t => t.Id).ToArray();
        }

        internal IEnumerable<Todo> OrderedItems()
        {
            return Group(true).Concat(Items.Where(t => !t.Pinned));
        }

        internal void TogglePin(Todo task)
        {
            if (task == null || !Items.Contains(task)) return;
            var pins = Group(true);
            if (task.Pinned) pins.Remove(task);
            else pins.Add(task);
            task.Pinned = !task.Pinned;
            StorePins(pins);
        }

        internal bool MoveWithinGroup(Todo task, Todo target, bool after)
        {
            if (task == null || target == null || task == target || task.Pinned != target.Pinned)
                return false;
            var group = Group(task.Pinned);
            int from = group.IndexOf(task);
            int to = group.IndexOf(target);
            if (from < 0 || to < 0) return false;
            if (after) to++;
            if (to == from || to == from + 1) return false;

            // Both halves of the same visible gap must resolve to the same
            // underlying slot, even when a hidden star sits between the rows.
            bool down = to > from;
            var anchor = group[down ? to - 1 : to];
            var list = task.Pinned ? group : Items;
            list.Remove(task);
            list.Insert(list.IndexOf(anchor) + (down ? 1 : 0), task);
            if (task.Pinned) StorePins(group);
            return true;
        }

        internal void RememberPosition(DoneItem done, Todo task)
        {
            done.ListPosition = new ItemPosition(Items, task);
            done.GroupPosition = new ItemPosition(Group(task.Pinned), task);
        }

        internal void RemoveAt(int index)
        {
            var item = Items[index];
            if (item.Pinned && PinOrder != null)
                PinOrder = PinOrder.Length <= 2 ? null : PinOrder.Where(id => id != item.Id).ToArray();
            Items.RemoveAt(index);
        }

        internal void RestoreItem(DoneItem done, Todo item)
        {
            // Old completions have only Index, which still identifies a slot
            // in the underlying list. Their historical star order is unknown.
            int index = done.ListPosition != null ? done.ListPosition.Locate(Items) :
                System.Math.Min(done.Index, Items.Count);
            if (item.Pinned)
            {
                var pins = Group(true);
                pins.Insert(done.GroupPosition?.Locate(pins) ?? pins.Count, item);
                StorePins(pins);
            }
            else if (done.GroupPosition != null)
            {
                var normal = Group(false);
                int slot = done.GroupPosition.Locate(normal);
                // Retain the original place among hidden stars when this
                // produces the same visible position in the normal group.
                if (Items.Take(index).Count(t => !t.Pinned) != slot)
                    index = slot == normal.Count ? Items.Count : Items.IndexOf(normal[slot]);
            }
            Items.Insert(index, item);
        }
    }
}

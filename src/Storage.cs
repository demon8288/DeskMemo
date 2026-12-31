using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace DeskNotes
{
    [DataContract]
    internal sealed class Todo
    {
        [DataMember(IsRequired = true)] public string Id = Guid.NewGuid().ToString("N");
        [DataMember(IsRequired = true)] public string Text = "";
        [DataMember(EmitDefaultValue = false)] public bool Pinned;
        [DataMember(EmitDefaultValue = false)] public DateTime? DueUtc;
    }

    [DataContract]
    internal sealed partial class Note
    {
        [DataMember(IsRequired = true)] public string Id = Guid.NewGuid().ToString("N");
        [DataMember(IsRequired = true)] public string Title = "新便签";
        [DataMember(IsRequired = true)] public int Color;
        [DataMember(IsRequired = true)] public double X = -99999;
        [DataMember(IsRequired = true)] public double Y = -99999;
        [DataMember(IsRequired = true)] public double Width = 320;
        [DataMember(IsRequired = true)] public double Height; // Zero selects automatic height.
        // A missing value in a v1.0 file means fully opaque.
        [DataMember(EmitDefaultValue = false)] public int Transparency;
        public const int MaxTransparency = 60;
        [DataMember(IsRequired = true)] public List<Todo> Items = new List<Todo>();
        // A missing order means the original, stable v1.3 display order.
        [DataMember(EmitDefaultValue = false)] internal string[] PinOrder;
    }

    [DataContract]
    internal sealed class DoneItem
    {
        [DataMember(IsRequired = true)] public string Id = Guid.NewGuid().ToString("N");
        [DataMember(IsRequired = true)] public string Text = "";
        [DataMember(IsRequired = true)] public string NoteId = "";
        [DataMember(IsRequired = true)] public string NoteTitle = "";
        [DataMember(IsRequired = true)] public int Color;
        [DataMember(IsRequired = true)] public int Index;
        [DataMember(EmitDefaultValue = false)] internal ItemPosition ListPosition;
        [DataMember(EmitDefaultValue = false)] internal ItemPosition GroupPosition;
        [DataMember(IsRequired = true)] public DateTime CompletedUtc = DateTime.UtcNow;
        [DataMember(EmitDefaultValue = false)] public bool Pinned;
        [DataMember(EmitDefaultValue = false)] public DateTime? DueUtc;
    }

    // Zero is also the value read from older files without a size setting.
    internal enum NoteTextSize { Standard = 0, Small = 1, Large = 2 }

    [DataContract]
    internal sealed class NotesData
    {
        [DataMember(IsRequired = true)] private int Version = 1;
        [DataMember(IsRequired = true)] private int NextColor;
        // Older saves have no remembered slider value. An explicit 0 is a reset.
        [DataMember(EmitDefaultValue = false)] private int? LastTransparency;
        [DataMember(EmitDefaultValue = false)] public NoteTextSize TextSize;
        [DataMember(IsRequired = true)] public List<Note> Notes = new List<Note>();
        [DataMember(IsRequired = true)] public List<DoneItem> History = new List<DoneItem>();
        [DataMember(IsRequired = true)] public bool PrivateMode;

        public static NotesData Create()
        {
            var data = new NotesData();
            data.AddNote().Title = "我的待办";
            return data;
        }

        public Note AddNote(Note source = null)
        {
            var note = new Note {
                Color = NextColor,
                Transparency = source?.Transparency ?? LastTransparency ?? Notes.LastOrDefault()?.Transparency ?? 0
            };
            NextColor = (NextColor + 1) % 6;
            Notes.Add(note);
            return note;
        }

        internal void SetTransparency(Note note, int value)
        {
            if (value < 0 || value > Note.MaxTransparency) throw new ArgumentOutOfRangeException(nameof(value));
            note.Transparency = value;
            LastTransparency = value;
        }

        // A task keeps its own identity, even when several rows have the same text.
        public DoneItem Complete(Note n, Todo item)
        {
            int index = n.Items.IndexOf(item);
            if (index < 0 || !Notes.Contains(n))
                throw new InvalidOperationException("这条待办已不在当前便签中。");
            var done = new DoneItem {
                Id = item.Id, Text = item.Text, NoteId = n.Id, NoteTitle = n.Title,
                Color = n.Color, Index = index, Pinned = item.Pinned, DueUtc = item.DueUtc
            };
            n.RememberPosition(done, item);
            n.RemoveAt(index);
            History.Insert(0, done);
            return done;
        }

        public Note Restore(DoneItem done)
        {
            var affected = ApplyHistory(new[] { done }, true);
            if (affected == null)
                throw new InvalidOperationException("这条历史记录已被处理。");
            return affected.Single();
        }

        // Replay completions backwards, regardless of checkbox order. Each saved
        // index describes the list at the instant that particular row was removed.
        internal List<Note> ApplyHistory(DoneItem[] selection, bool restore)
        {
            if (selection == null || selection.Length == 0) return null;
            var picked = new HashSet<DoneItem>(selection);
            if (picked.Count != selection.Length || picked.Contains(null)) return null;
            var ordered = History.Where(picked.Contains).ToList();
            if (ordered.Count != selection.Length) return null;

            var affected = new List<Note>();
            if (restore)
            {
                var byId = Notes.ToDictionary(n => n.Id);
                var seen = new HashSet<Note>();
                var now = DateTime.UtcNow;
                foreach (var done in ordered)
                {
                    Note note;
                    if (!byId.TryGetValue(done.NoteId, out note))
                    {
                        note = new Note { Id = done.NoteId, Title = done.NoteTitle, Color = done.Color };
                        Notes.Add(note);
                        byId.Add(note.Id, note);
                    }
                    if (seen.Add(note)) affected.Add(note);
                    note.RestoreItem(done, new Todo {
                        Id = done.Id, Text = done.Text, Pinned = done.Pinned,
                        DueUtc = done.DueUtc > now ? done.DueUtc : null
                    });
                }
            }
            History.RemoveAll(picked.Contains);
            return affected;
        }

        internal void Validate()
        {
            if (Version != 1)
                throw new InvalidDataException("请使用支持此数据版本的" + AppInfo.Name + "。");
            if (Notes == null || History == null || !ValidColor(NextColor))
                throw new InvalidDataException("便签数据不完整。");
            if (LastTransparency < 0 || LastTransparency > Note.MaxTransparency)
                throw new InvalidDataException("新建便签的透明度设置异常。");
            if (!Enum.IsDefined(typeof(NoteTextSize), TextSize))
                throw new InvalidDataException("便签正文字号设置异常。");
            var notes = new HashSet<string>();
            var tasks = new HashSet<string>();
            foreach (var n in Notes)
            {
                if (n == null || string.IsNullOrWhiteSpace(n.Id) || !notes.Add(n.Id) ||
                    n.Title == null || !ValidColor(n.Color) || n.Items == null ||
                    !Finite(n.X) || !Finite(n.Y) || !Finite(n.Width) || !Finite(n.Height) ||
                    n.Width <= 0 || n.Height < 0 || n.Transparency < 0 || n.Transparency > Note.MaxTransparency)
                    throw new InvalidDataException("便签名称、编号或布局数据异常。");
                foreach (var item in n.Items)
                    if (item == null || item.Text == null || string.IsNullOrWhiteSpace(item.Id) ||
                        !tasks.Add(item.Id) || !ValidDue(item.DueUtc))
                        throw new InvalidDataException("待办事项数据异常或重复。");
                if (n.PinOrder != null)
                {
                    var pins = new HashSet<string>(n.Items.Where(t => t.Pinned).Select(t => t.Id));
                    if (pins.Count != n.PinOrder.Length || !pins.SetEquals(n.PinOrder))
                        throw new InvalidDataException("星标事项的顺序与便签内容不一致。");
                }
            }
            foreach (var done in History)
                if (done == null || string.IsNullOrWhiteSpace(done.Id) || !tasks.Add(done.Id) ||
                    done.Text == null || string.IsNullOrWhiteSpace(done.NoteId) ||
                    done.NoteTitle == null || done.Index < 0 || !ValidColor(done.Color) ||
                    done.CompletedUtc == default(DateTime) || !ValidDue(done.DueUtc))
                    throw new InvalidDataException("历史记录数据异常或重复。");
        }

        private static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
        private static bool ValidDue(DateTime? value)
        {
            return !value.HasValue || (value.Value.Kind == DateTimeKind.Utc && value.Value != default(DateTime));
        }
        private static bool ValidColor(int value) { return value >= 0 && value < 6; }
    }

    // Notes, layout, presentation mode and history always commit together.
    internal sealed class Store
    {
        private readonly string directory;
        private readonly string file;
        private readonly string backup;
        private byte[] lastRead;

        public Store(string directory)
        {
            this.directory = Path.GetFullPath(directory);
            file = Path.Combine(this.directory, "notes.json");
            backup = Path.Combine(this.directory, "notes.bak");
        }

        private static DataContractJsonSerializer Serializer()
        {
            return new DataContractJsonSerializer(typeof(NotesData),
                new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = int.MaxValue });
        }

        public NotesData Load()
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(file); }
            catch (DirectoryNotFoundException) { return FirstRun(); }
            catch (FileNotFoundException) { return FirstRun(); }

            NotesData data;
            try
            {
                using (var stream = new MemoryStream(bytes, false))
                    data = (NotesData)Serializer().ReadObject(stream);
            }
            catch (SerializationException ex)
            {
                throw new InvalidDataException("无法读取 notes.json，已保留原文件。", ex);
            }
            if (data == null) throw new InvalidDataException("notes.json 中没有有效的便签数据。");
            data.Validate();
            lastRead = bytes;
            return data;
        }

        private NotesData FirstRun()
        {
            // Never silently reintroduce deleted history from an older snapshot.
            if (lastRead != null || File.Exists(backup))
                throw new InvalidDataException("未找到 notes.json。请检查 Data 文件夹及 notes.bak 备份。");
            return NotesData.Create();
        }

        public void Save(NotesData data)
        {
            data.Validate();
            byte[] bytes;
            using (var stream = new MemoryStream())
            {
                Serializer().WriteObject(stream, data);
                bytes = stream.ToArray();
            }

            Directory.CreateDirectory(directory);
            string temp = Path.Combine(directory, "notes-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool pending = false;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    pending = true;
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }

                if (lastRead == null)
                {
                    if (File.Exists(backup))
                        throw new InvalidDataException("检测到已有备份，请先核对 Data 文件夹。");
                    // Move refuses to overwrite a file that appeared since the initial load.
                    File.Move(temp, file);
                }
                else
                {
                    // A sync client or another running copy may have changed the file.
                    if (!System.Linq.Enumerable.SequenceEqual(lastRead, File.ReadAllBytes(file)))
                        throw new IOException("便签文件已被其他程序修改，未覆盖。请先备份并核对数据。");
                    File.Replace(temp, file, backup);
                }
                pending = false;
                lastRead = bytes;
            }
            finally
            {
                if (pending)
                {
                    try { File.Delete(temp); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
    }
}

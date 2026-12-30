using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace DeskNotes
{
    [DataContract]
    internal sealed class Todo
    {
        [DataMember(IsRequired = true)] public string Id = Guid.NewGuid().ToString("N");
        [DataMember(IsRequired = true)] public string Text = "";
    }

    [DataContract]
    internal sealed class Note
    {
        [DataMember(IsRequired = true)] public string Id = Guid.NewGuid().ToString("N");
        [DataMember(IsRequired = true)] public string Title = "新便签";
        [DataMember(IsRequired = true)] public int Color;
        [DataMember(IsRequired = true)] public double X = -99999;
        [DataMember(IsRequired = true)] public double Y = -99999;
        [DataMember(IsRequired = true)] public double Width = 320;
        [DataMember(IsRequired = true)] public double Height; // Zero selects automatic height.
        [DataMember(IsRequired = true)] public List<Todo> Items = new List<Todo>();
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
        [DataMember(IsRequired = true)] public DateTime CompletedUtc = DateTime.UtcNow;
    }

    [DataContract]
    internal sealed class NotesData
    {
        [DataMember(IsRequired = true)] private int Version = 1;
        [DataMember(IsRequired = true)] private int NextColor;
        [DataMember(IsRequired = true)] public List<Note> Notes = new List<Note>();
        [DataMember(IsRequired = true)] public List<DoneItem> History = new List<DoneItem>();
        [DataMember(IsRequired = true)] public bool PrivateMode;

        public static NotesData Create()
        {
            var data = new NotesData();
            data.AddNote().Title = "我的待办";
            return data;
        }

        public Note AddNote()
        {
            var note = new Note { Color = NextColor };
            NextColor = (NextColor + 1) % 6;
            Notes.Add(note);
            return note;
        }

        // A task keeps its own identity, even when several rows have the same text.
        public DoneItem Complete(Note n, Todo item)
        {
            int index = n.Items.IndexOf(item);
            if (index < 0 || !Notes.Contains(n))
                throw new InvalidOperationException("这条待办已不在当前便签中。");
            var done = new DoneItem {
                Id = item.Id, Text = item.Text, NoteId = n.Id, NoteTitle = n.Title,
                Color = n.Color, Index = index
            };
            n.Items.RemoveAt(index);
            History.Insert(0, done);
            return done;
        }

        public Note Restore(DoneItem done)
        {
            if (!History.Contains(done))
                throw new InvalidOperationException("这条历史记录已被处理。");
            var note = Notes.Find(n => n.Id == done.NoteId);
            if (note == null)
            {
                note = new Note { Id = done.NoteId, Title = done.NoteTitle, Color = done.Color };
                Notes.Add(note);
            }
            int index = Math.Min(done.Index, note.Items.Count);
            note.Items.Insert(index, new Todo { Id = done.Id, Text = done.Text });
            History.Remove(done);
            return note;
        }

        internal void Validate()
        {
            if (Version != 1)
                throw new InvalidDataException("请使用支持此数据版本的桌面便签。");
            if (Notes == null || History == null || !ValidColor(NextColor))
                throw new InvalidDataException("便签数据不完整。");
            var notes = new HashSet<string>();
            var tasks = new HashSet<string>();
            foreach (var n in Notes)
            {
                if (n == null || string.IsNullOrWhiteSpace(n.Id) || !notes.Add(n.Id) ||
                    n.Title == null || !ValidColor(n.Color) || n.Items == null ||
                    !Finite(n.X) || !Finite(n.Y) || !Finite(n.Width) || !Finite(n.Height) ||
                    n.Width <= 0 || n.Height < 0)
                    throw new InvalidDataException("便签名称、编号或布局数据异常。");
                foreach (var item in n.Items)
                    if (item == null || item.Text == null || string.IsNullOrWhiteSpace(item.Id) ||
                        !tasks.Add(item.Id))
                        throw new InvalidDataException("待办事项数据异常或重复。");
            }
            foreach (var done in History)
                if (done == null || string.IsNullOrWhiteSpace(done.Id) || !tasks.Add(done.Id) ||
                    done.Text == null || string.IsNullOrWhiteSpace(done.NoteId) ||
                    done.NoteTitle == null || done.Index < 0 || !ValidColor(done.Color) ||
                    done.CompletedUtc == default(DateTime))
                    throw new InvalidDataException("历史记录数据异常或重复。");
        }

        private static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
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

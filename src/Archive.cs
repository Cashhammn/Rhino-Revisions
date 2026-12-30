using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace RhinoTimeMachine
{
    internal enum Kind { Manual, Auto, Protection, Restore, Fork }

    internal sealed class Revision
    {
        public Revision() { Branch = Archive.Main; }
        public int Number { get; set; }
        public int Parent { get; set; }
        internal int OriginalParent;
        internal bool Deleted, IsCurrent;
        internal string WorkingHash;
        internal long WorkingBytes;
        internal DateTime? RestoredUtc;
        public string Branch { get; set; }
        public string Note { get; set; }
        public string FilePath { get; set; }
        public DateTime CreatedUtc { get; set; }
        public string Hash { get; set; }
        public long Bytes { get; set; }
        public Kind Type { get; set; }
        public string ImagePath { get { return Path.Combine(Path.GetDirectoryName(FilePath), "preview.png"); } }
        public string Code { get { return "V" + Number.ToString("D2"); } }
        public string Label
        {
            get
            {
                switch (Type)
                {
                    case Kind.Auto: return "自动";
                    case Kind.Protection: return "保护";
                    case Kind.Restore: return "恢复";
                    case Kind.Fork: return "分支起点";
                    default: return "手动";
                }
            }
        }
        public string LocalTime { get { return CreatedUtc.ToLocalTime().ToString("MM/dd  HH:mm"); } }
        public string Detail { get { return Code + "   ·   " + Branch + "   ·   " + CreatedUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss")
            + "   ·   " + Archive.Size(Bytes) + "\n" + Note; } }
    }

    // Each completed version is a self-contained folder. No mutable index is needed for recovery.
    internal sealed partial class Archive
    {
        internal static readonly string Home = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RhinoTimeMachine");
        public const int Keep = 30;
        public const string Main = "主线";
        public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
        // All branch work files share the main project's lock and monotonic version numbers.
        // Each work file's key also holds its own return position and recovery copy.
        private readonly string home;
        public readonly string Model;
        public readonly string Project;
        public readonly string Branch;
        public readonly string Root;
        public int Unreadable { get; private set; }
        private string AutoFlag { get { return Path.Combine(Root, "auto.on"); } }
        public bool Automatic { get { return File.Exists(AutoFlag); } }

        public Archive(string model, string home = null)
        {
            this.home = home ?? Home;
            Project = Model = Path.GetFullPath(model);
            Branch = Main;
            var link = Path.Combine(KeyPath(Model), "branch.xml");
            if (File.Exists(link))
            {
                var info = new FileInfo(link);
                if (info.Length > 8192 || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("分支索引异常，已停止读写。");
                XElement data;
                using (var xml = XmlReader.Create(link, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                    data = XElement.Load(xml);
                string file = (string)data.Element("project");
                Branch = (string)data.Element("name");
                if (data.Name != "branch" || !ValidName(Branch) || String.IsNullOrEmpty(file) ||
                    file != Path.GetFileName(file) || !String.Equals(Path.GetExtension(file), ".3dm", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("无法识别分支索引。");
                Project = Path.Combine(Path.GetDirectoryName(Model), file);
                if (!Same(Model, WorkingFile(Branch))) throw new InvalidDataException("分支索引与工作文件不匹配。");
            }
            Root = KeyPath(Project);
        }

        string KeyPath(string path)
        {
            string key;
            using (var sha = SHA256.Create())
                key = Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))).Substring(0, 32);
            return Path.Combine(home, "Projects", key);
        }

        static bool ValidName(string name)
        {
            return !String.IsNullOrWhiteSpace(name) && name.Length <= 36 && name == name.Trim() &&
                name != Main && !name.EndsWith(".") && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        }

        public string WorkingFile(string name)
        {
            if (name == Main) return Project;
            if (!ValidName(name)) throw new ArgumentException("请用 1 至 36 个字符命名分支，避开文件名禁用符号。");
            return Path.Combine(Path.GetDirectoryName(Project), Path.GetFileNameWithoutExtension(Project) + " - " + name + ".3dm");
        }

        public Archive Resolve(string name)
        {
            var target = new Archive(WorkingFile(name), home);
            if (!Same(target.Project, Project) || target.Branch != name)
                throw new IOException("分支与项目不匹配，请先检查分支工作文件与本机索引。");
            if (!File.Exists(target.Model))
                throw new FileNotFoundException("找不到分支工作文件，请将它放回原位，或从已有节点新建分支。\n" + target.Model);
            return target;
        }

        public string CheckNewBranch(string name)
        {
            if (name == Main) throw new ArgumentException("主线是保留名称。");
            string path = WorkingFile(name);
            if (File.Exists(path) || Directory.Exists(path) || Directory.Exists(KeyPath(path)) ||
                Read().Any(x => String.Equals(x.Branch, name, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("分支名、工作文件或历史目录已存在，请换一个名称。");
            return path;
        }

        // Caller holds the project lock. A full checkpoint protects the branch baseline
        // even if the designer edits the new working file immediately after it opens.
        internal Archive ForkLocked(Revision from, string name)
        {
            string dest = CheckNewBranch(name);
            var source = Read().FirstOrDefault(r => r.Number == from.Number && r.Hash == from.Hash && Same(r.FilePath, from.FilePath));
            if (source == null) throw new IOException("起点版本已变化，请刷新后重试。");
            string folder = KeyPath(dest);
            string link = Path.Combine(folder, "branch.xml");
            var meta = new XElement("branch", new XElement("project", Path.GetFileName(Project)), new XElement("name", name));
            byte[] preview = File.Exists(source.ImagePath) ? File.ReadAllBytes(source.ImagePath) : null;
            Extract(source, dest);
            bool linked = false;
            try
            {
                Directory.CreateDirectory(folder);
                using (var file = File.Open(link, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    linked = true;
                    meta.Save(file);
                }
                var branch = new Archive(dest, home);
                using (var input = OpenSaved(dest))
                    branch.Commit(input, Kind.Fork, "从 " + source.Code + " 分出", preview, DateTime.UtcNow, source);
                return branch;
            }
            catch (Exception ex)
            {
                if (linked)
                {
                    File.Delete(link);
                    if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
                }
                throw new IOException("分支存档未能完成，已保留模型副本。\n" + dest + "\n" + ex.Message, ex);
            }
        }

        public static bool Same(string a, string b)
        {
            return !String.IsNullOrEmpty(a) && !String.IsNullOrEmpty(b)
                && String.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }

        static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }

        public static string Size(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1048576) return (bytes / 1024d).ToString("0.#") + " KB";
            if (bytes < 1073741824) return (bytes / 1048576d).ToString("0.#") + " MB";
            return (bytes / 1073741824d).ToString("0.##") + " GB";
        }

        public FileStream Lock()
        {
            CheckDirectory(Root);
            Directory.CreateDirectory(Root);
            FileStream held;
            try { held = File.Open(Path.Combine(Root, "write.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) { throw new IOException("此项目正在存档或导出，请稍后重试。", ex); }
            try
            {
                string path = Path.Combine(Root, "project.txt");
                if (!File.Exists(path)) File.WriteAllText(path, Project, Encoding.UTF8);
                if (!Same(File.ReadAllText(path), Project)) throw new IOException("存档目录与当前模型不符。");
                return held;
            }
            catch { held.Dispose(); throw; }
        }

        public void SetAuto(bool enable)
        {
            using (Lock())
            {
                if (enable) File.WriteAllText(AutoFlag, "15 min / 30");
                else File.Delete(AutoFlag);
            }
        }

        static IEnumerable<string> Folders(string root)
        {
            if (!Directory.Exists(root)) yield break;
            foreach (string dir in Directory.GetDirectories(root, "v*"))
            {
                var name = Path.GetFileName(dir);
                int n;
                if (name.Length >= 7 && name[0] == 'v' && Int32.TryParse(name.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out n)
                    && n > 0 && name == "v" + n.ToString("D6")) yield return dir;
            }
        }

        private void ReadDirectory(string root, List<Revision> all, bool deleted)
        {
            foreach (string folder in Folders(root))
            {
                try
                {
                    if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
                    var file = new FileInfo(Path.Combine(folder, "model.3dm"));
                    var meta = new FileInfo(Path.Combine(folder, "version.xml"));
                    if (!file.Exists || !meta.Exists || meta.Length > 32768 ||
                        ((file.Attributes | meta.Attributes) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
                    XElement data;
                    using (var reader = XmlReader.Create(meta.FullName, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                        data = XElement.Load(reader);
                    Kind kind;
                    string hash = (string)data.Element("sha256");
                    string branch = (string)data.Element("branch") ?? Main;
                    int number = Int32.Parse(Path.GetFileName(folder).Substring(1), CultureInfo.InvariantCulture);
                    int parent = (int?)data.Element("parent") ?? 0;
                    if (data.Name != "version" || (long)data.Element("bytes") != file.Length || file.Length == 0 ||
                        hash == null || hash.Length != 64 || !hash.All(Uri.IsHexDigit)
                        || !Enum.TryParse((string)data.Element("kind"), out kind) || !Enum.IsDefined(typeof(Kind), kind)
                        || (branch != Main && !ValidName(branch)) || parent < 0 || parent >= number
                        || (kind == Kind.Fork && (branch == Main || parent == 0)))
                        throw new InvalidDataException();
                    all.Add(new Revision {
                        Number = number, Branch = branch, Parent = parent, Deleted = deleted,
                        OriginalParent = data.Element("parent") == null ? -1 : parent,
                        CreatedUtc = ((DateTime)data.Element("utc")).ToUniversalTime(),
                        Note = (string)data.Element("note") ?? "", FilePath = file.FullName,
                        Type = kind, Bytes = file.Length, Hash = hash
                    });
                }
                catch (Exception) { Unreadable++; } // A broken entry must never hide the remaining history.
            }
        }

        public static bool Due(Revision last, DateTime now)
        {
            if (last == null) return true;
            var start = last.RestoredUtc ?? last.CreatedUtc;
            return now < start || now - start >= Interval;
        }

        internal static FileStream OpenSaved(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 131072, FileOptions.SequentialScan);
        }

        // Only the stream opened on the Rhino UI thread crosses to the worker; never a RhinoDoc.
        public Revision Save(Stream input, Kind kind, string note, byte[] preview, DateTime? timestamp = null)
        {
            using (Lock())
                return SaveLocked(input, kind, note, preview, timestamp ?? DateTime.UtcNow);
        }

        public Revision SaveLocked(Stream input, Kind kind, string note, byte[] preview, DateTime utc)
        {
            if (kind == Kind.Fork) throw new ArgumentException("请从已有版本新建分支。");
            return Commit(input, kind, note, preview, utc, null);
        }

        internal Revision Tip(IEnumerable<Revision> history)
        {
            return Head(history,Branch);
        }

        internal static Revision Head(IEnumerable<Revision> history,string branch)
        {
            Revision newest = null;
            foreach (var r in history)
            {
                if (r.Branch != branch) continue;
                if (r.IsCurrent) return r;
                if (newest == null || r.Number > newest.Number) newest = r;
            }
            return newest;
        }

        private Revision Commit(Stream input, Kind kind, string note, byte[] preview, DateTime utc, Revision origin)
        {
            var history = Read();
            if (InvalidPositions.Contains(Branch)) throw new IOException(PositionWarning);
            var last = Tip(history);
            if (Branch != Main && origin == null && !history.Any(x => x.Branch == Branch && x.Type == Kind.Fork))
                throw new IOException("当前分支缺少起点记录，已停止存档。");
            int parent = origin != null ? origin.Number : last == null ? 0 : last.Number;
            bool auto = kind == Kind.Auto;
            if (auto && (!Automatic || !Due(last, utc))) return null;
            note = (note ?? "").Trim();
            if (note.Length > 2000) throw new ArgumentException("版本备注最多 2000 个字符。");
            if (note == "") note = auto ? "自动存档" : "手动存档";
            int n = checked(HighWater() + 1);
            string stage = Path.Combine(Root, ".writing-" + Guid.NewGuid().ToString("N"));
            string dest = Path.Combine(Root, "v" + n.ToString("D6"));
            Directory.CreateDirectory(stage);
            try
            {
                long bytes;
                string hash = WriteModel(input, Path.Combine(stage, "model.3dm"), out bytes);
                if (origin != null && hash != origin.Hash) throw new IOException("新建的分支文件内容与起点版本不一致。");
                if (auto && last != null && (last.Hash == hash || last.WorkingHash == hash)) return null;
                if (preview != null && preview.Length > 0) File.WriteAllBytes(Path.Combine(stage, "preview.png"), preview);
                new XElement("version",
                    new XElement("branch", Branch), new XElement("parent", parent),
                    new XElement("utc", utc.ToUniversalTime()), new XElement("kind", kind.ToString()),
                    new XElement("bytes", bytes), new XElement("sha256", hash),
                    new XElement("note", note)).Save(Path.Combine(stage, "version.xml"));
                Directory.Move(stage, dest);
                var result = new Revision { Number = n, Branch = Branch, Parent = parent, OriginalParent = parent, Type = kind, Hash = hash, CreatedUtc = utc,
                    FilePath = Path.Combine(dest, "model.3dm"), Bytes = bytes, Note = note };
                if (auto && Unreadable == 0)
                    foreach (var r in Removable(history, Keep - 1))
                        Retire(r);
                return result;
            }
            finally { RemoveKnownFiles(stage); }
        }

        // Never prune a fork point, even if it was an automatic save.
        public List<Revision> Removable(List<Revision> history, int keep)
        {
            var pins = Pinned(history);
            return history.Where(r => r.Type == Kind.Auto && r.Branch == Branch).Skip(keep)
                .Where(r => !pins.Contains(r.Number)).ToList();
        }

        public int PruneAuto()
        {
            using (Lock())
            {
                int removed = 0;
                var history = Read();
                if (InvalidPositions.Count > 0) throw new IOException(PositionWarning);
                if (Unreadable != 0) throw new IOException("有版本无法读取，已停止自动清理。");
                foreach (var r in Removable(history, 1))
                    if (Retire(r)) removed++;
                return removed;
            }
        }

        static bool RemoveKnownFiles(string folder)
        {
            try
            {
                if (!Directory.Exists(folder) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return false;
                var items = Directory.GetFileSystemEntries(folder);
                var allowed = new[] { "model.3dm", "preview.png", "version.xml" };
                foreach (var file in items)
                {
                    if (!allowed.Contains(Path.GetFileName(file)) ||
                        (File.GetAttributes(file) & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                        return false;
                    using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                }
                string trash = Path.Combine(Path.GetDirectoryName(folder), ".deleting-" + Guid.NewGuid().ToString("N"));
                Directory.Move(folder, trash);
                foreach (var name in allowed) File.Delete(Path.Combine(trash, name));
                Directory.Delete(trash, false);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        static string WriteModel(Stream input, string path, out long bytes)
        {
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, FileOptions.SequentialScan))
            using (var sha = SHA256.Create())
            {
                byte[] buffer = new byte[131072];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                    sha.TransformBlock(buffer, 0, read, buffer, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                bytes = output.Length;
                if (bytes == 0 || (input.CanSeek && input.Length != bytes)) throw new InvalidDataException("模型文件不完整。");
                output.Flush(true);
                return Hex(sha.Hash);
            }
        }

        public static bool Matches(string path, Revision revision)
        {
            using (var input = OpenSaved(path))
            using (var sha = SHA256.Create())
                return input.Length == revision.Bytes && Hex(sha.ComputeHash(input)) == revision.Hash;
        }

        // Publish only after verification. File.Move refuses to overwrite even if another process wins a race.
        public static void Extract(Revision revision, string destination)
        {
            if (File.Exists(destination)) throw new IOException("文件已存在，请换一个文件名。");
            string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination)), ".rtm-" + Guid.NewGuid().ToString("N"));
            try
            {
                long size;
                using (var input = OpenSaved(revision.FilePath))
                    if (WriteModel(input, temp, out size) != revision.Hash || size != revision.Bytes)
                        throw new InvalidDataException("版本校验失败，文件可能已损坏。没有覆盖任何文件。");
                File.Move(temp, destination);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}

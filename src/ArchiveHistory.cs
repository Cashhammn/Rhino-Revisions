using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace RhinoTimeMachine
{
    internal sealed partial class Archive
    {
        // Keep the immutable version folders usable on their own. A restore
        // changes only the base of one working file, not any other snapshot.
        string Bin { get { return Path.Combine(Root, "Deleted"); } }
        string Links { get { return Path.Combine(Root, "Removed"); } }
        string Recovery(string branch)
        {
            var key = KeyPath(WorkingFile(branch));
            CheckDirectory(key);
            var folder = Path.Combine(key,"Recovery");
            CheckDirectory(folder);
            return folder;
        }

        static string VersionName(int number) { return "v" + number.ToString("D6", CultureInfo.InvariantCulture); }
        static int Id(string folder)
        {
            return Int32.Parse(Path.GetFileName(folder).Substring(1), CultureInfo.InvariantCulture);
        }

        static void CheckDirectory(string path)
        {
            if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("存档目录是链接，已停止操作。\n" + path);
        }

        static XElement Metadata(string path)
        {
            var file = new FileInfo(path);
            if (file.Length > 8192 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("存档信息异常。");
            using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                return XElement.Load(reader);
        }

        static void Publish(string path, XElement data)
        {
            string temp = Path.Combine(Path.GetDirectoryName(path),Path.GetRandomFileName());
            try
            {
                using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    data.Save(stream);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        // A small link survives physical removal, so a number is never reused
        // and a child still resolves to its actual ancestor after pruning.
        int HighWater()
        {
            return Folders(Root).Concat(Folders(Bin)).Concat(Folders(Links)).Select(Id).DefaultIfEmpty().Max();
        }

        bool Retire(Revision revision)
        {
            try
            {
                CheckDirectory(Links);
                string folder = Path.Combine(Links, VersionName(revision.Number));
                CheckDirectory(folder);
                Directory.CreateDirectory(folder);
                Publish(Path.Combine(folder, "link.xml"), new XElement("link",
                    new XAttribute("parent", revision.OriginalParent), new XAttribute("branch", revision.Branch)));
                return RemoveKnownFiles(Path.GetDirectoryName(revision.FilePath));
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        int Previous(int parent, string branch, Dictionary<int,Revision> index, int fallback)
        {
            // Only snapshots from before the parent field (or very old auto
            // cleanup gaps with no link) may use their chronological neighbour.
            while (parent > 0 && !index.ContainsKey(parent))
            {
                string folder = Path.Combine(Links, VersionName(parent));
                string path = Path.Combine(folder, "link.xml");
                if (!File.Exists(path)) return fallback;
                CheckDirectory(folder);
                var link = Metadata(path);
                int before = (int)link.Attribute("parent");
                if (before < 0 || before >= parent || (string)link.Attribute("branch") != branch)
                    throw new InvalidDataException("已清理版本的来源信息异常。");
                parent = before;
            }
            return parent < 0 ? fallback : parent;
        }

        public List<Revision> Read() { return ReadHistory(false); }
        internal List<Revision> Recycled() { return ReadHistory(true); }
        readonly HashSet<string> InvalidPositions = new HashSet<string>();
        internal string PositionWarning
        {
            get { return InvalidPositions.Count == 0 ? null :
                "「" + InvalidPositions.First() + "」恢复位置损坏，暂按最新版本显示。请重新恢复到所需版本。"; }
        }

        List<Revision> ReadHistory(bool deleted)
        {
            Unreadable = 0;
            CheckDirectory(Bin);
            CheckDirectory(Links);
            var all = new List<Revision>();
            ReadDirectory(Root, all, false);
            ReadDirectory(Bin, all, true);
            all.Sort((a,b) => a.Number.CompareTo(b.Number));
            var previous = new Dictionary<string,int>();
            var index = new Dictionary<int,Revision>();
            foreach (var r in all)
            {
                int last;
                previous.TryGetValue(r.Branch, out last);
                if (r.Type != Kind.Fork)
                    r.OriginalParent = Previous(r.OriginalParent, r.Branch, index, last);
                r.Parent = r.OriginalParent;
                Revision source;
                if (index.TryGetValue(r.Parent, out source))
                {
                    if (r.Type != Kind.Fork && source.Branch != r.Branch)
                        throw new InvalidDataException(r.Code + " 的来源分支异常。");
                    // The display skips deleted nodes. Original edges have not
                    // been rewritten, so undeleting in any order is lossless.
                    if (source.Deleted) r.Parent = source.Parent;
                }
                if (index.ContainsKey(r.Number)) throw new IOException("检测到重复版本号，请刷新后重试。");
                index.Add(r.Number,r);
                previous[r.Branch] = r.Number;
            }
            all.Reverse();
            var result = all.Where(r => r.Deleted == deleted).ToList();
            if (!deleted)
            {
                InvalidPositions.Clear();
                foreach (var group in result.GroupBy(r=>r.Branch))
                {
                    try { MarkCurrent(group.First(),index); }
                    catch (Exception)
                    {
                        // Still allow extraction of intact models and an
                        // explicit restore. Never save from a guessed base.
                        InvalidPositions.Add(group.Key);
                        group.First().IsCurrent = true;
                    }
                }
            }
            return result;
        }

        void MarkCurrent(Revision newest, Dictionary<int,Revision> index)
        {
            var current = newest;
            string file = Path.Combine(Recovery(newest.Branch), "position.xml");
            if (File.Exists(file))
            {
                var state = Metadata(file);
                // Publishing a new version advances that branch atomically.
                // Saves on another branch must not move this working file.
                if (newest.Number <= (int)state.Attribute("through"))
                {
                    int id = (int)state.Attribute("base");
                    Revision candidate;
                    string hash = (string)state.Attribute("working");
                    if (!index.TryGetValue(id, out candidate) || candidate.Deleted ||
                        candidate.Branch != newest.Branch || candidate.Hash != (string)state.Attribute("source") ||
                        hash == null || hash.Length != 64 || !hash.All(Uri.IsHexDigit))
                        throw new InvalidDataException("「" + newest.Branch + "」的恢复位置无法验证，请检查存档。");
                    current = candidate;
                    current.WorkingHash = hash;
                    current.WorkingBytes = (long)state.Attribute("bytes");
                    current.RestoredUtc = ((DateTime)state.Attribute("utc")).ToUniversalTime();
                }
            }
            current.IsCurrent = true;
        }

        internal static bool SameVersion(Revision a, Revision b)
        {
            return a != null && b != null && a.Number == b.Number && a.Hash == b.Hash &&
                a.Branch == b.Branch && a.CreatedUtc == b.CreatedUtc && Same(a.FilePath,b.FilePath);
        }

        internal Revision RequireVersion(Revision target, IEnumerable<Revision> history)
        {
            var found = history.FirstOrDefault(r => SameVersion(r, target));
            if (found == null) throw new IOException("版本已变化，请刷新后重新选择。");
            return found;
        }

        static HashSet<int> Pinned(IEnumerable<Revision> versions)
        {
            var pins = new HashSet<int>();
            var parents = new HashSet<int>();
            foreach (var r in versions)
            {
                if (r.IsCurrent || r.Type == Kind.Fork) pins.Add(r.Number);
                if (r.Type == Kind.Fork || !parents.Add(r.Parent)) pins.Add(r.Parent);
            }
            return pins;
        }

        internal static string DeleteLimit(Revision r, IEnumerable<Revision> versions)
        {
            if (r.Type == Kind.Fork) return "分支起点";
            if (r.IsCurrent) return "当前版本";
            if (Pinned(versions).Contains(r.Number)) return "分叉点";
            return null;
        }

        internal List<Revision> RestoreRecords(List<Revision> versions)
        {
            var protectedIds = Pinned(versions);
            return versions.Where(r => r.Branch == Branch && !protectedIds.Contains(r.Number) &&
                (r.Type == Kind.Restore || (r.Type == Kind.Protection && r.Note.StartsWith("恢复 V") &&
                    r.Note.EndsWith(" 前的进度")))).ToList();
        }

        // Never act on a stale confirmation or derive a filesystem path from
        // menu text. Always look up the actual folder under this project's lock.
        internal void Trash(params Revision[] selection)
        {
            using (Lock())
            {
                var versions = Read();
                if (InvalidPositions.Count > 0) throw new IOException(PositionWarning);
                if (Unreadable != 0) throw new IOException("存在无法读取的版本，已停止删除。");
                var chosen = selection.Select(r => RequireVersion(r, versions)).Distinct().ToList();
                var protectedIds = Pinned(versions);
                foreach (var item in chosen)
                    if (protectedIds.Contains(item.Number))
                        throw new IOException(item.Code + " 是" + DeleteLimit(item,versions) + "，不能删除。");
                CheckDirectory(Bin);
                Directory.CreateDirectory(Bin);
                MoveVersions(chosen,Bin);
            }
        }

        static void MoveVersions(IEnumerable<Revision> items,string destination)
        {
            var moved = new List<Revision>();
            try
            {
                foreach (var item in items)
                {
                    string folder = Path.GetDirectoryName(item.FilePath);
                    CheckDirectory(folder);
                    Directory.Move(folder, Path.Combine(destination, VersionName(item.Number)));
                    moved.Add(item);
                }
            }
            catch
            {
                foreach (var item in moved)
                    Directory.Move(Path.Combine(destination, VersionName(item.Number)), Path.GetDirectoryName(item.FilePath));
                throw;
            }
        }

        internal void Undelete(params Revision[] selection)
        {
            using (Lock())
            {
                var bin = Recycled();
                var items = selection.Select(r => RequireVersion(r,bin)).Distinct().ToList();
                foreach (var r in items)
                {
                    if (!Matches(r.FilePath,r)) throw new InvalidDataException(r.Code + " 校验失败，未能还原。");
                    if (Directory.Exists(Path.Combine(Root,VersionName(r.Number))))
                        throw new IOException("原版本号已占用，未能还原。");
                }
                MoveVersions(items,Root);
            }
        }

        internal int Purge(IList<Revision> selection)
        {
            using (Lock())
            {
                var bin = Recycled();
                if (Unreadable != 0) throw new IOException("存在无法读取的版本，已停止清理。");
                var items = selection.Select(r => RequireVersion(r,bin)).Distinct().ToList();
                return items.Count(Retire);
            }
        }

        // Rhino reserializes the model when transferring it from the temporary
        // document to the working path. Its byte hash can differ from the source.
        internal bool MatchesBase(Revision tip)
        {
            if (tip == null) return false;
            using (var input = OpenSaved(Model))
            using (var sha = SHA256.Create())
            {
                string hash = Hex(sha.ComputeHash(input));
                return (tip.Bytes == input.Length && hash == tip.Hash) ||
                    (tip.WorkingBytes == input.Length && hash == tip.WorkingHash);
            }
        }

        internal void CheckRecoveryFolder()
        {
            Directory.CreateDirectory(Recovery(Branch));
        }

        internal void RecordPositionLocked(Revision target)
        {
            CheckRecoveryFolder();
            using (var input = OpenSaved(Model))
            using (var sha = SHA256.Create())
            {
                var state = new XElement("position",
                    new XAttribute("base",target.Number), new XAttribute("source",target.Hash),
                    new XAttribute("through",HighWater()), new XAttribute("utc",DateTime.UtcNow),
                    new XAttribute("bytes",input.Length), new XAttribute("working",Hex(sha.ComputeHash(input))));
                Publish(Path.Combine(Recovery(Branch),"position.xml"),state);
            }
        }

        // Only unversioned edits need an extra copy. Restoring several already
        // archived models in a row must not overwrite the last unsaved design.
        IEnumerable<string> BackupFolders()
        {
            string root = Recovery(Branch);
            if (!Directory.Exists(root)) return Enumerable.Empty<string>();
            return Directory.GetDirectories(root,"backup-*").Where(d => {
                string name = Path.GetFileName(d);
                long id;
                return name.Length == 26 && Int64.TryParse(name.Substring(7), out id) && id > 0;
            }).OrderByDescending(d => d,StringComparer.Ordinal);
        }

        internal Revision RecoveryCopy()
        {
            string folder = BackupFolders().FirstOrDefault();
            if (folder == null) return null;
            CheckDirectory(folder);
            var xml = Metadata(Path.Combine(folder,"version.xml"));
            string path = Path.Combine(folder,"model.3dm");
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("备份异常。");
            return new Revision { Type = Kind.Protection, Branch = Branch, FilePath = path,
                CreatedUtc = ((DateTime)xml.Attribute("utc")).ToUniversalTime(),
                Bytes = (long)xml.Attribute("bytes"), Hash = (string)xml.Attribute("sha256"),
                Note = "恢复前的进度" };
        }

        internal Revision ProtectLocked()
        {
            CheckRecoveryFolder();
            string root = Recovery(Branch);
            var earlier = BackupFolders().ToList();
            long ticks = DateTime.UtcNow.Ticks;
            if (earlier.Count > 0) ticks = Math.Max(ticks,checked(Int64.Parse(Path.GetFileName(earlier[0]).Substring(7)) + 1));
            string stage = Path.Combine(root,".writing-" + Guid.NewGuid().ToString("N"));
            string dest = Path.Combine(root,"backup-" + ticks.ToString("D19",CultureInfo.InvariantCulture));
            Directory.CreateDirectory(stage);
            try
            {
                long size;
                string hash;
                using (var input = OpenSaved(Model)) hash = WriteModel(input,Path.Combine(stage,"model.3dm"),out size);
                new XElement("backup",new XAttribute("utc",DateTime.UtcNow),
                    new XAttribute("sha256",hash),new XAttribute("bytes",size)).Save(Path.Combine(stage,"version.xml"));
                Directory.Move(stage,dest);
                var result = RecoveryCopy();
                if (result == null || !Matches(result.FilePath,result))
                    throw new IOException("恢复前的进度备份校验失败，已停止恢复。");
                return result;
            }
            finally { RemoveKnownFiles(stage); }
        }

        internal void TrimRecoveryLocked()
        {
            foreach (var folder in BackupFolders().Skip(1)) RemoveKnownFiles(folder);
        }
    }
}

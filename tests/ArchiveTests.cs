#if ARCHIVE_TEST
using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace RhinoTimeMachine
{
    // Synthetic model bytes only. No Rhino session or production archive is needed.
    internal static class ArchiveTests
    {
        static readonly DateTime Epoch = new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);
        static readonly byte[] Thumbnail = { 1, 2, 3 };
        static string home;

        static Archive Project(string name)
        {
            return new Archive(Path.Combine(home, name + ".3dm"), home);
        }

        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }

        static void Throws<T>(Action operation) where T : Exception
        {
            try { operation(); }
            catch (T) { return; }
            throw new Exception("Expected " + typeof(T).Name);
        }

        static Revision Add(Archive project, int seed, Kind kind = Kind.Manual, int minute = 0, string note = null)
        {
            using (var input = new MemoryStream(BitConverter.GetBytes(seed)))
                return project.Save(input, kind, note, Thumbnail, Epoch.AddMinutes(minute));
        }

        static void PathsAndLocks()
        {
            var a = Project(@"方案 A\椅子 [V1] & 🪑");
            var b = Project(@"方案 a\.\椅子 [v1] & 🪑");
            var c = Project(@"方案 B\椅子 [V1] & 🪑");
            Check(Archive.Same(a.Model, b.Model) && a.Root == b.Root && a.Root != c.Root, "Path isolation");
            Check(!Archive.Same(null, null) && !Archive.Same("", a.Model), "Empty paths");
            Check(!a.Automatic && a.Read().Count == 0 && !Directory.Exists(a.Root), "Unexpected side effect on read");
            using (a.Lock())
            {
                Throws<IOException>(() => b.SetAuto(true));
                Throws<IOException>(() => Add(b, 1));
                Throws<IOException>(() => b.PruneAuto());
                Add(c, 1);
            }
            b.SetAuto(true);
            Check(a.Automatic && !c.Automatic && !a.Read().Any(), "Cross-project contamination");
            string identity = Path.Combine(a.Root, "project.txt");
            File.WriteAllText(identity, c.Model);
            Throws<IOException>(() => Add(a, 1));
            File.WriteAllText(identity, a.Model);
            a.SetAuto(false);
            Check(!b.Automatic, "Flag or lock leaked after identity failure");
        }

        static void RoundTrip()
        {
            var a = Project("RoundTrip");
            string note = "版本 <A> & \"B\"\n修改靠背 🪑";
            byte[] content = new byte[3 * 131072 + 17];
            new Random(812).NextBytes(content);
            File.WriteAllBytes(a.Model, content);
            using (var input = Archive.OpenSaved(a.Model))
            {
                // Simulate a subsequent save replacing the model while an archive read is pending.
                string next = Path.Combine(home, "next.3dm");
                File.WriteAllBytes(next, Thumbnail);
                File.Replace(next, a.Model, null);
                a.Save(input, Kind.Manual, "  " + note + " ", Thumbnail, Epoch);
            }
            var r = Project("RoundTrip").Read().Single();
            Check(r.Code == "V01" && r.Type == Kind.Manual && r.Note == note && r.CreatedUtc == Epoch, "Metadata did not round-trip");
            Check(r.Bytes == content.Length && File.ReadAllBytes(r.ImagePath).SequenceEqual(Thumbnail), "Size or preview mismatch");
            string output = Path.Combine(home, "副本 & [1].3dm");
            Archive.Extract(r, output);
            Check(Archive.Matches(output, r) && File.ReadAllBytes(output).SequenceEqual(content), "Extracted bytes mismatch");
            Throws<IOException>(() => Archive.Extract(r, a.Model));
            Check(File.ReadAllBytes(a.Model).SequenceEqual(Thumbnail), "Existing file overwritten");
        }

        static void AutomaticPolicy()
        {
            var a = Project("Automatic");
            Check(Add(a, 1, Kind.Auto) == null, "Automatic enabled by default");
            a.SetAuto(true);
            var first = Add(a, 1, Kind.Auto);
            Check(first != null && Archive.Due(first, Epoch.AddMinutes(-1)), "First save or clock rollback");
            Check(Add(a, 2, Kind.Auto, 14) == null && Add(a, 1, Kind.Auto, 15) == null, "Interval or duplicates");
            Check(Add(a, 2, Kind.Auto, 15).Number == 2, "Due boundary or numbering");
            Check(Add(a, 2, Kind.Manual, 16).Number == 3, "Explicit checkpoint suppressed");
            Check(Add(a, 3, Kind.Auto, 30) == null, "Manual checkpoint did not reset interval");
            Check(!Directory.GetDirectories(a.Root, ".writing-*").Any(), "Duplicate left a staging folder");
        }

        static void Retention()
        {
            var a = Project("Retention");
            a.SetAuto(true);
            var manual = Add(a, 1);
            var protection = Add(a, 2, Kind.Protection);
            var restore = Add(a, 3, Kind.Restore);
            for (int i = 1; i <= 34; i++) Add(a, i, Kind.Auto, i * 15);
            var all = a.Read();
            Check(all.Count == 33 && all.First().Number == 37 && all[29].Number == 8, "Keep latest 30 automatics");
            Check(a.PruneAuto() == 29 && a.PruneAuto() == 0, "Cleanup count or idempotency");
            Check(a.Read().Select(x => x.Number).SequenceEqual(new[] { 37, 3, 2, 1 }), "Cleanup removed protected revisions");
            foreach (var r in new[] { manual, protection, restore, all.First() })
                Check(Archive.Matches(r.FilePath, r), "Retained bytes missing");
            Check(a.Unreadable == 0 && Add(a, 42).Number == 38, "Cleanup or numbering after retention");
        }

        static void Corruption()
        {
            var a = Project("Corrupt");
            var original = Add(a, 1);
            var changed = Add(a, 2);
            File.WriteAllBytes(changed.FilePath, BitConverter.GetBytes(8));
            Check(!Archive.Matches(changed.FilePath, changed), "Same-length corruption missed");
            string output = Path.Combine(home, "invalid.3dm");
            Throws<InvalidDataException>(() => Archive.Extract(changed, output));
            Check(!File.Exists(output) && !Directory.GetFiles(home, ".rtm-*").Any(), "Bad copy published or temp leaked");
            File.WriteAllBytes(changed.FilePath, Thumbnail);
            File.Delete(Add(a, 3).FilePath);
            var meta = Path.Combine(Path.GetDirectoryName(Add(a, 4).FilePath), "version.xml");
            File.WriteAllText(meta, "<invalid>");
            meta = Path.Combine(Path.GetDirectoryName(Add(a, 5).FilePath), "version.xml");
            var xml = XElement.Load(meta);
            xml.Element("kind").Value = "unknown";
            xml.Save(meta);
            Directory.CreateDirectory(Path.Combine(a.Root, ".writing-stale"));
            Directory.CreateDirectory(Path.Combine(a.Root, "v6"));
            Check(a.Read().Single().Number == original.Number && a.Unreadable == 4, "Malformed entries affected good history");
            Check(Add(a, 6).Number == 6, "Overwrote a corrupt version or accepted invalid directory name");
        }

        sealed class BrokenStream : MemoryStream
        {
            public BrokenStream() : base(new byte[200000]) { }
            public override int Read(byte[] buffer, int offset, int count)
            {
                if (Position != 0) throw new IOException("Simulated mid-stream read failure");
                return base.Read(buffer, offset, Math.Min(count, 128));
            }
        }

        static void Failures()
        {
            var a = Project("Failures");
            var original = Add(a, 1);
            using (var input = new MemoryStream(Thumbnail))
                Throws<ArgumentException>(() => a.Save(input, Kind.Manual, new string('&',7000), null));
            using (var broken = new BrokenStream())
                Throws<IOException>(() => a.Save(broken, Kind.Manual, null, null));
            using (var empty = new MemoryStream())
                Throws<InvalidDataException>(() => a.Save(empty, Kind.Manual, null, null));
            using (var partial = new MemoryStream(Thumbnail))
            {
                partial.Position = 1;
                Throws<InvalidDataException>(() => a.Save(partial, Kind.Manual, null, null));
            }
            Check(!Directory.GetDirectories(a.Root, ".writing-*").Any(), "Failed write leaked staging folder");
            Check(a.Read().Count == 1 && Archive.Matches(original.FilePath, original), "Failed write damaged prior snapshot");
            Check(Add(a, 2).Number == 2, "Failed write consumed revision or lock");
            a.SetAuto(true);
            var old = Add(a, 3, Kind.Auto, 15);
            Add(a, 4, Kind.Auto, 30);
            var extra = Path.Combine(Path.GetDirectoryName(old.FilePath), "notes.txt");
            File.WriteAllText(extra, "user notes");
            Check(a.PruneAuto() == 0 && Archive.Matches(old.FilePath, old), "Extra files in auto folder");
            File.Delete(extra);
            using (var handle = File.OpenRead(old.FilePath))
                Check(a.PruneAuto() == 0 && File.Exists(old.FilePath), "In-use model should not be pruned");
        }

        static void Branches()
        {
            var a = Project("分支试验");
            a.SetAuto(true);
            var first = Add(a, 1);
            string oldMeta = Path.Combine(Path.GetDirectoryName(first.FilePath), "version.xml");
            var legacy = XElement.Load(oldMeta);
            legacy.Element("parent").Remove();
            legacy.Element("branch").Remove();
            legacy.Save(oldMeta);
            var basis = Add(a, 2, Kind.Auto, 15);
            var main = Add(a, 3, Kind.Manual, 20);
            File.WriteAllBytes(a.Model, BitConverter.GetBytes(3));
            Archive b;
            using (a.Lock()) b = a.ForkLocked(basis, "方案 B");
            Check(b.Branch == "方案 B" && b.Project == a.Model && b.Automatic && b.Root == a.Root, "Project sharing");
            Check(Archive.Matches(b.Model, basis) && Archive.Matches(a.Model, main), "Fork changed active file or used wrong bytes");
            b = new Archive(b.Model, home);
            Check(b.Read().First().Parent == basis.Number && b.Read().First().Type == Kind.Fork, "Fork origin");
            var edit = Add(b, 4);
            var next = Add(a, 5);
            Check(edit.Parent == 4 && next.Parent == main.Number, "Branches intertwined");
            Archive c;
            using (b.Lock()) c = b.ForkLocked(edit, "小样 C");
            Check(c.Read().First().Parent == edit.Number && Archive.Matches(c.Model, edit), "Nested fork");
            Check(c.Resolve(Archive.Main).Model == a.Model && c.Resolve(b.Branch).Model == b.Model, "Reopen branch");
            Check(c.Read().Last().Branch == Archive.Main && c.Read().Last().Parent == 0, "Legacy version changed");
            Check(!File.ReadAllText(oldMeta).Contains("parent"), "Legacy metadata rewritten");
            Throws<IOException>(() => a.CheckNewBranch("方案 b"));
            Throws<ArgumentException>(() => a.CheckNewBranch(Archive.Main));
            Throws<ArgumentException>(() => a.CheckNewBranch(@"..\test"));
            Throws<ArgumentException>(() => a.CheckNewBranch("bad?"));
            var occupied = a.WorkingFile("占用");
            File.WriteAllBytes(occupied, Thumbnail);
            using(a.Lock()) Throws<IOException>(() => a.ForkLocked(first, "占用"));
            Check(File.ReadAllBytes(occupied).SequenceEqual(Thumbnail), "Overwrote unrelated file");
            using(a.Lock()) Throws<IOException>(() => Add(b, 6));
            using(a.Lock()) Throws<IOException>(() => a.ForkLocked(Add(Project("外部"), 7), "外来版本"));
            for (int i = 1; i <= 36; i++) Add(a, 10+i, Kind.Auto, i * 15);
            var before = Add(b, 120, Kind.Auto, 15);
            var after = Add(b, 121, Kind.Auto, 30);
            Check(before.Parent == edit.Number && after.Parent == before.Number, "Auto schedule and ancestry per branch");
            Check(a.PruneAuto() == 29 && Archive.Matches(basis.FilePath, basis) && File.Exists(before.FilePath), "Cleaned a fork base or unrelated branch");
            Check(b.PruneAuto() == 1 && b.Tip(b.Read()).Parent == edit.Number, "Auto gap not bridged on branch");
            var graph = a.Read();
            Check(graph.All(r => r.Parent == 0 || graph.Any(p => p.Number == r.Parent && p.Number < r.Number)), "Dangling edge");
            Check(a.Tip(graph).Parent == next.Number && c.Tip(graph).Parent == edit.Number, "Lineage after pruning");
            File.WriteAllBytes(edit.FilePath, BitConverter.GetBytes(999));
            using (a.Lock()) Throws<InvalidDataException>(() => a.ForkLocked(edit, "损坏"));
            Check(!File.Exists(a.WorkingFile("损坏")), "Corrupt work file created");
        }

        static void PointTo(Archive a, Revision target, int savedBytes)
        {
            File.WriteAllBytes(a.Model,BitConverter.GetBytes(savedBytes));
            using (a.Lock()) a.RecordPositionLocked(target);
        }

        static void ReturnAndContinue()
        {
            var a = Project("回到旧节点");
            a.SetAuto(true);
            var one = Add(a,1);
            var two = Add(a,2);
            var three = Add(a,3);
            int count = a.Read().Count;
            PointTo(a,one,101);
            a = Project("回到旧节点");
            var head = a.Tip(a.Read());
            Check(head.Number==1 && a.Read().Count==count && a.MatchesBase(head), "Restored current did not persist");
            Check(!Archive.Due(head,DateTime.UtcNow), "Restore should not immediately trigger auto");
            using (var input=Archive.OpenSaved(a.Model))
                Check(a.Save(input,Kind.Auto,"",null,DateTime.UtcNow.AddMinutes(16))==null, "Reserialized duplicate auto");
            PointTo(a,two,102);
            PointTo(a,one,101);
            Check(a.Read().Count==count && a.Tip(a.Read()).Number==1, "Repeated restore produced visible nodes");
            Throws<IOException>(()=>a.Trash(one));
            Archive b;
            using (a.Lock()) b=a.ForkLocked(three,"另一条线");
            var bHead = b.Tip(b.Read());
            Add(b,5);
            PointTo(b,bHead,401);
            Check(a.Tip(a.Read()).Number==1 && b.Tip(b.Read()).Number==4, "Changing branch lost base");
            var next=Add(a,6);
            Check(next.Parent==1 && next.Number==6, "New edit did not start at restored base");
            var all=b.Read();
            Check(all.Count==6 && all.Single(x=>x.Number==6).Parent==1 && all.Single(x=>x.Number==3).Parent==2,
                "Earlier path changed on read");
            Check(a.Tip(all).Number==6 && b.Tip(all).Number==4 && all.Count(r=>r.IsCurrent)==2, "Wrong branch positions");
            Throws<IOException>(()=>a.Trash(one));
            Throws<IOException>(()=>a.Trash(three));
            Throws<IOException>(()=>a.Trash(bHead));
            var auto=Add(b,7,Kind.Auto,25);
            Check(auto!=null && auto.Parent==bHead.Number, "Auto did not follow restored branch");
            Check(File.ReadAllBytes(three.FilePath).SequenceEqual(BitConverter.GetBytes(3)), "Restore rewrote an old version");
        }

        static void Recycle()
        {
            var a=Project("回收站");
            var first=Add(a,1);
            var second=Add(a,2);
            var third=Add(a,3);
            var last=Add(a,4);
            File.WriteAllBytes(a.Model,BitConverter.GetBytes(4));
            string oldMeta=File.ReadAllText(Path.Combine(Path.GetDirectoryName(last.FilePath),"version.xml"));
            Throws<IOException>(()=>a.Trash(second,last));
            using (a.Lock()) Throws<IOException>(()=>a.Trash(second));
            Throws<IOException>(()=>a.Trash(Add(Project("其他文件"),2)));
            Check(a.Read().Count==4 && a.Recycled().Count==0, "Unsafe/stale selection mutated project");
            a.Trash(second,third);
            Check(a.Read().First().Parent==1 && a.Recycled().Count==2 && !File.Exists(second.FilePath),"Collapsed path");
            Check(Archive.Matches(a.Model,last) && File.ReadAllText(Path.Combine(Path.GetDirectoryName(last.FilePath),"version.xml"))==oldMeta,
                "Deleting rewrote the work file or another snapshot");
            Throws<IOException>(()=>a.Trash(second));
            var deleted=a.Recycled();
            a.Undelete(deleted.Last());
            Check(a.Read().First().Parent==2 && Archive.Matches(second.FilePath,second),"Restore middle only");
            a.Undelete(deleted.First());
            Check(a.Read().First().Parent==3 && a.Read().Count==4,"Original graph not restored");
            a.Trash(first);
            Check(a.Read().Last().Parent==0,"Deleted root visible");
            a.Undelete(a.Recycled().Single());
            PointTo(a,first,1);
            a.Trash(last,third);
            var bin=a.Recycled();
            using(var busy=File.OpenRead(bin.First().FilePath))
                Check(a.Purge(bin)==1 && a.Recycled().Count==1,"Purge included busy content");
            Check(a.Purge(a.Recycled())==1 && a.Recycled().Count==0,"Purge failed");
            var next=Add(a,5);
            Check(next.Number==5 && next.Parent==1 && a.Read().Single(x=>x.Number==2).Parent==1,"Number reuse after purge");
            Throws<IOException>(()=>a.Trash(first));
            a.Trash(second);
            a.Undelete(a.Recycled().Single());
            Check(a.Tip(a.Read()).Number==5,"Undelete moved current head");
        }

        static void OldRecordsAndRecovery()
        {
            var a=Project("旧恢复记录");
            var first=Add(a,1);
            var switchBackup=Add(a,2,Kind.Protection,0,"切换到「B」前的进度");
            var manual=Add(a,3,Kind.Manual,0,"恢复 V01 前的进度");
            var progress=Add(a,4,Kind.Protection,0,"恢复 V01 前的进度");
            Add(a,5,Kind.Restore,0,"已恢复至 V01");
            Add(a,6,Kind.Protection,0,"恢复 V05 前的进度");
            Add(a,7,Kind.Restore,0,"已恢复至 V05");
            Archive b;
            using(a.Lock()) b=a.ForkLocked(progress,"B");
            Add(b,9,Kind.Restore);
            var old=a.RestoreRecords(a.Read());
            Check(old.Select(r=>r.Number).SequenceEqual(new[]{6,5}), "Cleanup touched a pinned, manual or unrelated record");
            a.Trash(old.ToArray());
            Check(a.Tip(a.Read()).Parent==4 && File.Exists(switchBackup.FilePath) && File.Exists(manual.FilePath),"Cleanup changed unrelated history");
            a.Undelete(a.Recycled().ToArray());
            Check(a.Tip(a.Read()).Parent==6 && a.Read().Count==9, "Restoring old pairs lost order");
            File.WriteAllBytes(a.Model,BitConverter.GetBytes(88));
            Revision backup;
            using(a.Lock()) backup=a.ProtectLocked();
            PointTo(a,first,1);
            Check(a.Read().Count==9 && Archive.Matches(backup.FilePath,a.RecoveryCopy()) && b.RecoveryCopy()==null, "Leaked recovery file");
            File.WriteAllBytes(a.Model,BitConverter.GetBytes(99));
            using(a.Lock()) { a.ProtectLocked(); a.TrimRecoveryLocked(); }
            Check(!File.Exists(backup.FilePath) && Archive.Matches(a.Model,a.RecoveryCopy()), "Recovery retention");
            var output=Path.Combine(home,"找回进度.3dm");
            Archive.Extract(a.RecoveryCopy(),output);
            Check(File.ReadAllBytes(output).SequenceEqual(BitConverter.GetBytes(99)), "Recovered model bytes");
        }

        static void PruneAfterRestore()
        {
            var a=Project("恢复后清理");
            a.SetAuto(true);
            var basis=Add(a,1,Kind.Auto);
            Add(a,2);
            PointTo(a,basis,1);
            var intermediate=Add(a,3,Kind.Auto,30);
            var child=Add(a,4,Kind.Auto,60);
            Check(a.PruneAuto()==1 && File.Exists(basis.FilePath) && !File.Exists(intermediate.FilePath),"Auto cleanup lost fork point");
            Check(a.Read().Single(x=>x.Number==child.Number).Parent==basis.Number, "Auto gap attached to wrong path");
            PointTo(a,basis,1);
            Check(a.PruneAuto()==0 && a.Tip(a.Read()).Number==basis.Number, "Current auto version removed");
        }

        static void PositionRepair()
        {
            var a=Project("恢复位置损坏");
            var first=Add(a,1);
            var last=Add(a,2);
            PointTo(a,first,101);
            File.WriteAllText(Path.Combine(a.Root,"Recovery","position.xml"),"<broken>");
            Check(a.Read().Count==2 && a.PositionWarning!=null,"Unreadable marker hid good models");
            Throws<IOException>(()=>Add(a,3));
            Throws<IOException>(()=>a.Trash(first));
            PointTo(a,last,102);
            Check(a.Tip(a.Read()).Number==2 && a.PositionWarning==null && Add(a,3).Parent==2,"Cannot repair position");
        }

        public static int Main(string[] args)
        {
            home = args.Single();
            int failures = 0;
            foreach (var test in new Action[] { PathsAndLocks, RoundTrip, AutomaticPolicy, Retention, Corruption, Failures, Branches,
                ReturnAndContinue, Recycle, OldRecordsAndRecovery, PruneAfterRestore, PositionRepair })
            {
                try { test(); Console.WriteLine("PASS " + test.Method.Name); }
                catch (Exception ex) { Console.Error.WriteLine("FAIL " + test.Method.Name + "\n" + ex); failures++; }
            }
            return failures;
        }
    }
}
#endif

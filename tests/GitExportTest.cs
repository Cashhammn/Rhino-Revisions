#if GIT_EXPORT_TEST
using System;
using System.IO;
using System.Security.Cryptography;

namespace RhinoTimeMachine
{
    internal static class GitExportTest
    {
        private static Revision Make(string dir, int number, int seed, string note)
        {
            var bytes = new byte[32768];
            new Random(seed).NextBytes(bytes);
            string file = Path.Combine(dir, "source" + number + ".3dm");
            File.WriteAllBytes(file, bytes);
            using (var sha = SHA256.Create())
                return new Revision {
                    Number = number, Note = note, FilePath = file,
                    Hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", ""),
                    CreatedUtc = new DateTime(2026, 7, number, 4, 5, 6, DateTimeKind.Utc)
                };
        }

        public static int Main(string[] args)
        {
            try
            {
                string root = args[0], name = args[1];
                if (args.Length > 2)
                    Environment.SetEnvironmentVariable("PATH", Environment.SystemDirectory);
                string target = Path.Combine(root, "history");
                var revisions = new[] {
                    Make(root, 1, 18, "初始模型"),
                    Make(root, 3, 19, "改动 [A] & \"B\""),
                    Make(root, 4, 19, "重要节点")
                };
                Environment.SetEnvironmentVariable("GIT_DIR", Path.Combine(root, "unrelated"));
                int reports = 0;
                GitExport.Export(target, name, revisions, (i, total) => {
                    if (i != reports++ || total != 3) throw new Exception("Unexpected progress");
                });
                if (reports != 4 || Directory.Exists(Path.Combine(root, "unrelated")))
                    throw new Exception("Progress or Git environment not isolated");
                Revision fork = Make(root, 5, 18, "从 V01 分出");
                fork.Branch = "方案 B";
                fork.Type = Kind.Fork;
                fork.Parent = 1;
                Revision edit = Make(root, 6, 21, "分支修改");
                edit.Parent = 5;
                edit.Branch = fork.Branch;
                Revision sub = Make(root, 8, 21, "从 V06 分出");
                sub.Type = Kind.Fork;
                sub.Branch = "方案 C";
                sub.Parent = 6;
                GitExport.Export(Path.Combine(root, "graph"), name,
                    new [] { revisions[0], revisions[1], revisions[2], fork, edit, Make(root, 7, 24, "主线回切"), sub },
                    null, edit.Branch);
                var continued = Make(root,9,100,"从 V01 继续");
                continued.Parent = 1;
                revisions[1].Parent = 1;
                revisions[2].Parent = 3;
                revisions[1].IsCurrent = true;
                GitExport.Export(Path.Combine(root,"returned"),name,
                    new [] { revisions[0],revisions[1],revisions[2],continued },null);
                try
                {
                    GitExport.Export(target, name, revisions, null);
                    throw new Exception("Existing folder accepted");
                }
                catch (IOException) { }
                string failed = Path.Combine(root, "broken");
                revisions[0].Hash = new string('0', 64);
                try
                {
                    GitExport.Export(failed, name, revisions, null);
                    throw new Exception("Invalid checksum accepted");
                }
                catch (InvalidDataException) { }
                if (Directory.Exists(failed) || Directory.GetDirectories(root, ".rtm-*").Length > 0)
                    throw new Exception("Incomplete repository left on disk");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }
    }
}
#endif

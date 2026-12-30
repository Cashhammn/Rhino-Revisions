using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace RhinoTimeMachine
{
    // One-way, offline export. The model's own directory is never a Git working tree.
    internal static class GitExport
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        public static void Export(string destination, string modelFileName,
            IList<Revision> oldestFirst, Action<int, int> progress, string active = Archive.Main)
        {
            if (oldestFirst == null || oldestFirst.Count == 0)
                throw new InvalidOperationException("还没有可导出的版本。");
            if (String.IsNullOrWhiteSpace(modelFileName) ||
                modelFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !String.Equals(Path.GetExtension(modelFileName), ".3dm", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("请使用有效的 .3dm 文件名。");

            destination = Path.GetFullPath(destination).TrimEnd('\\', '/');
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("导出位置已存在，请换一个新文件夹名称。");
            string parent = Path.GetDirectoryName(destination);
            if (!Directory.Exists(parent))
                throw new DirectoryNotFoundException("请先选择一个可用的上级文件夹。");

            string git = FindGit();
            string stage = Path.Combine(parent, ".rtm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                if (progress != null) progress(0, oldestFirst.Count);
                Run(git, stage, "init --quiet --initial-branch=main --template=");
                Run(git, stage, "lfs install --local --skip-repo");
                File.WriteAllText(Path.Combine(stage, ".gitattributes"),
                    "*.3[dD][mM] filter=lfs diff=lfs merge=lfs -text\n", Utf8);

                string model = Path.Combine(stage, modelFileName);
                // Only point Git HEAD at a known local ref. Every revision rewrites
                // the same tracked model, so switching refs does not have to check
                // out potentially huge LFS blobs on each interleaved commit.
                var refs = new Dictionary<string,string> { { Archive.Main, "main" } };
                var parents = new HashSet<int>(oldestFirst.Select(x => x.Parent));
                var heads = new Dictionary<string,int>();
                var commits = new Dictionary<int,string>();
                string current = Archive.Main;
                for (int i = 0; i < oldestFirst.Count; ++i)
                {
                    Revision r = oldestFirst[i];
                    if (r.Type == Kind.Fork)
                    {
                        string id;
                        if (refs.ContainsKey(r.Branch) || !commits.TryGetValue(r.Parent, out id))
                            throw new InvalidDataException("分支的起点不存在，无法导出 " + r.Code + "。");
                        string slug = new string(r.Branch.Select(c => Char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
                        string name = "design/" + r.Code + (slug.Length == 0 ? "" : "-" + slug);
                        refs.Add(r.Branch, name);
                        Run(git, stage, "update-ref refs/heads/" + name + " " + id);
                    }
                    if (!refs.ContainsKey(r.Branch))
                        throw new InvalidDataException("分支缺少起点，无法导出 " + r.Code + "。");
                    if (current != r.Branch)
                    {
                        Run(git, stage, "symbolic-ref HEAD refs/heads/" + refs[r.Branch]);
                        current = r.Branch;
                    }
                    // A save made after returning to an older node has the
                    // same working file but a different parent. Keep both tips
                    // reachable, including when the old line has no named fork.
                    int last;
                    if (r.Parent > 0 && heads.TryGetValue(r.Branch,out last) && last != r.Parent)
                    {
                        string id;
                        if (!commits.TryGetValue(r.Parent,out id))
                            throw new InvalidDataException(r.Code + " 缺少来源版本。");
                        Run(git,stage,"update-ref refs/heads/history/V" + last.ToString("D2") + " HEAD");
                        Run(git,stage,"update-ref refs/heads/" + refs[r.Branch] + " " + id);
                    }
                    // Stream into the staging tree, even when two revisions have the same timestamp.
                    using (var input = File.OpenRead(r.FilePath))
                    using (var output = File.Create(model))
                        input.CopyTo(output);

                    Run(git, stage, "add --force -- .gitattributes \"" + modelFileName + "\"");
                    // Never read the Git blob into memory. A misconfigured filter could have
                    // stored a multi-GB model instead of a small pointer.
                    string lfs = Run(git, stage, "lfs ls-files --long");
                    if (r.Hash == null || r.Hash.Length != 64 ||
                        !lfs.StartsWith(r.Hash + " ", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("V" + r.Number + " 的文件校验失败，请检查存档与 Git LFS。");

                    string message = String.Format(CultureInfo.InvariantCulture, "V{0:D2} {1}\n",
                        r.Number, (r.Note ?? "").Replace("\0", "").Trim());
                    if (current != Archive.Main) message += "\n分支  " + current + "\n";
                    Run(git, stage, "-c core.hooksPath=.git/no-hooks commit --quiet --allow-empty --no-gpg-sign --cleanup=verbatim -F -",
                        message, r.CreatedUtc);
                    heads[r.Branch] = r.Number;
                    if (parents.Contains(r.Number) || r.IsCurrent)
                        commits.Add(r.Number, Run(git, stage, "rev-parse HEAD").Trim());
                    if (progress != null) progress(i + 1, oldestFirst.Count);
                }
                // The restored base may not yet have a new child. Move that
                // branch back, without dropping the newer model from the export.
                foreach (var r in oldestFirst.Where(x => x.IsCurrent && heads[x.Branch] != x.Number))
                {
                    string saved = "refs/heads/history/V" + heads[r.Branch].ToString("D2");
                    string line = "refs/heads/" + refs[r.Branch];
                    Run(git,stage,"update-ref " + saved + " " + line);
                    if (current == r.Branch)
                    {
                        Run(git,stage,"symbolic-ref HEAD " + saved);
                        current = null;
                    }
                    Run(git,stage,"update-ref " + line + " " + commits[r.Number]);
                }
                if (active != current)
                    Run(git, stage, "-c core.hooksPath=.git/no-hooks checkout --quiet " + refs[active]);
                // The LFS clean filter can auto-install hooks, even with install --skip-repo.
                // These were never enabled for commits, and do not belong in the exported repo.
                RemoveStage(new DirectoryInfo(Path.Combine(stage, ".git", "hooks")));
                // Same-volume rename fails safely if the user created the destination while exporting.
                Directory.Move(stage, destination);
            }
            catch (Exception ex)
            {
                try { RemoveStage(new DirectoryInfo(stage)); }
                catch (Exception cleanup)
                {
                    throw new IOException(ex.Message + " 另有未清理的临时目录 " + stage +
                        "（" + cleanup.Message + "）", ex);
                }
                throw;
            }
        }

        // Git marks object files as read-only on Windows. Only visit our random staging directory.
        private static void RemoveStage(DirectoryInfo folder)
        {
            if (!folder.Exists) return;
            if ((folder.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                foreach (FileInfo f in folder.GetFiles())
                {
                    if (f.IsReadOnly && (f.Attributes & FileAttributes.ReparsePoint) == 0) f.IsReadOnly = false;
                    f.Delete();
                }
                foreach (DirectoryInfo child in folder.GetDirectories()) RemoveStage(child);
            }
            folder.Delete();
        }

        private static string FindGit()
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var folders = new List<string> {
                Path.Combine(programs, @"Git\cmd"),
                Path.Combine(local, @"Programs\Git\cmd")
            };
            folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));
            foreach (string entry in folders)
            {
                string dir = entry.Trim().Trim('"');
                // Never search the model's directory by implicitly resolving relative PATH entries.
                if (dir.Length < 3 || dir[1] != ':' || (dir[2] != '\\' && dir[2] != '/')) continue;
                try
                {
                    string candidate = Path.Combine(dir, "git.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { }
            }

            // On PCs with only the Codex runtime, Rhino may not inherit the app's private PATH.
            try
            {
                using (var packages = Registry.CurrentUser.OpenSubKey(
                    @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"))
                {
                    if (packages != null)
                    foreach (string key in packages.GetSubKeyNames())
                    {
                        if (!key.StartsWith("OpenAI.CodexPrimaryRuntime.", StringComparison.OrdinalIgnoreCase) ||
                            !key.EndsWith("__3k8sg7r9htsxt", StringComparison.OrdinalIgnoreCase) ||
                            key.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                        string candidate = Path.Combine(programs, "WindowsApps", key,
                            @"dependencies\native\git\cmd\git.exe");
                        if (File.Exists(candidate)) return candidate;
                    }
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            throw new FileNotFoundException("未找到 Git。请安装带 Git LFS 的 Git for Windows，重启 Rhino 后再导出。");
        }

        private static string Run(string git, string stage, string args,
            string message = null, DateTime? timestamp = null)
        {
            var info = new ProcessStartInfo(git, "-c maintenance.auto=false -c gc.auto=0 -c core.attributesFile=NUL " +
                "--literal-pathspecs " + args) {
                WorkingDirectory = stage,
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8
            };
            var env = info.EnvironmentVariables;
            var inherited = new List<string>();
            foreach (string key in env.Keys)
                if (key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)) inherited.Add(key);
            foreach (string key in inherited) env.Remove(key);
            env["PATH"] = Path.GetDirectoryName(git) + ";" + env["PATH"];
            env["GIT_CONFIG_NOSYSTEM"] = "1";
            env["GIT_CONFIG_GLOBAL"] = "NUL";
            env["GIT_ATTR_NOSYSTEM"] = "1";
            env["GIT_TERMINAL_PROMPT"] = "0";
            if (timestamp.HasValue)
            {
                string date = timestamp.Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                env["GIT_AUTHOR_DATE"] = env["GIT_COMMITTER_DATE"] = date;
                env["GIT_AUTHOR_NAME"] = env["GIT_COMMITTER_NAME"] = "Rhino TimeMachine";
                env["GIT_AUTHOR_EMAIL"] = env["GIT_COMMITTER_EMAIL"] = "timemachine@localhost";
            }

            using (var p = Process.Start(info))
            {
                var output = p.StandardOutput.ReadToEndAsync();
                var errors = p.StandardError.ReadToEndAsync();
                if (message != null)
                {
                    byte[] data = Utf8.GetBytes(message);
                    p.StandardInput.BaseStream.Write(data, 0, data.Length);
                }
                p.StandardInput.Close();
                p.WaitForExit();
                if (p.ExitCode != 0)
                {
                    string error = errors.Result.Trim();
                    if (error.Length > 500) error = error.Substring(0, 500);
                    throw new IOException("Git 导出失败，请检查 Git LFS、磁盘空间与目录权限。\n" + error);
                }
                return output.Result;
            }
        }
    }
}

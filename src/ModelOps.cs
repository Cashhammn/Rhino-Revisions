using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Rhino;
using Rhino.FileIO;

namespace RhinoTimeMachine
{
    internal static class ModelOps
    {
        public static bool Writing { get; private set; }

        public static string ProjectPath(RhinoDoc doc)
        {
            if (doc == null || doc.IsHeadless || String.IsNullOrEmpty(doc.Path)) return null;
            string path = Path.GetFullPath(doc.Path);
            if (!String.Equals(Path.GetExtension(path), ".3dm", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(Archive.Home + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(Path.Combine(Path.GetTempPath(), "RhinoTimeMachine") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(path).StartsWith(".rtm-restore-", StringComparison.OrdinalIgnoreCase))
                return null;
            return path;
        }

        public static void CheckActive(RhinoDoc doc, string path)
        {
            var current = RhinoDoc.ActiveDoc;
            if (current == null || doc == null || doc.RuntimeSerialNumber != current.RuntimeSerialNumber ||
                !Archive.Same(current.Path, path)) throw new IOException("当前模型已改变，请重新选择版本。");
            if (RhinoApp.InCommand != 0) throw new InvalidOperationException("请先结束当前 Rhino 命令。");
            if (current.IsReadOnly) throw new IOException("此文档为只读，请先另存为可编辑的 .3dm。");
        }

        public static void EnsureSaved(RhinoDoc doc, string path)
        {
            CheckActive(doc, path);
            if (!File.Exists(path)) throw new IOException("找不到原文件。请先在 Rhino 中保存模型。");
            if (!doc.Modified) return;
            Writing = true;
            try
            {
                if (!doc.Save()) throw new IOException("Rhino 未能保存当前修改，操作已取消。");
                CheckActive(doc, path);
                if (doc.Modified) throw new IOException("模型仍有未保存的修改，操作已取消。");
            }
            finally { Writing = false; }
        }

        // Preview generation is best effort. Do not fail a backup just because the GPU is unavailable.
        public static byte[] Preview(RhinoDoc doc, string path)
        {
            try
            {
                var view = doc.Views.ActiveView;
                if (view != null)
                    using (var image = ComparisonSession.CapturePreview(view))
                        if (image != null) return Png(image);
            }
            catch (Exception) { }
            try
            {
                using (var image = File3dm.ReadPreviewImage(path))
                    if (image != null) return Png(image);
            }
            catch (Exception) { }
            return null;
        }

        static byte[] Png(Bitmap image)
        {
            using (var ms = new MemoryStream())
            {
                var ratio = Math.Min(1.0, 640.0 / Math.Max(image.Width, image.Height));
                if (ratio == 1) image.Save(ms, ImageFormat.Png);
                else using (var mini = new Bitmap(image, Math.Max(1,(int)(image.Width * ratio)), Math.Max(1,(int)(image.Height * ratio))))
                    mini.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        internal static void Validate(string stagedPath)
        {
            string log;
            using (var model = File3dm.ReadWithLog(stagedPath, out log))
            {
                if (model == null || !String.IsNullOrWhiteSpace(log))
                    throw new InvalidDataException("Rhino 读取历史模型时报告异常，已停止恢复。请先独立打开检查。\n" + log);
            }
        }

        internal static bool SaveAsActive(RhinoDoc doc, string path)
        {
            using (var options = new FileWriteOptions {
                UpdateDocumentPath = true, SuppressAllInput = true, SuppressDialogBoxes = true,
                IncludeBitmapTable = true, IncludePreviewImage = true, IncludeHistory = true,
                IncludeRenderMeshes = true, WriteUserData = true, WriteSelectedObjectsOnly = false,
                CreateBackupFiles = true
            })
                return doc.WriteFile(path, options) && Archive.Same(doc.Path, path) && !doc.Modified;
        }

        // Switching opens a sibling work file, never writes the selected snapshot over
        // the previous work file. Edits not yet archived get a protected checkpoint.
        public static Archive ChangeBranch(RhinoDoc doc, Archive current, string name, Revision from)
        {
            CheckActive(doc, current.Model);
            if (doc.Worksession.ModelCount > 1 || !String.IsNullOrEmpty(doc.Worksession.FileName))
                throw new InvalidOperationException("请退出工作会话后再切换分支。");
            if (name == current.Branch) throw new InvalidOperationException("已经在此分支上。");
            using (current.Lock())
            {
                Archive target = null;
                if (from != null)
                {
                    current.CheckNewBranch(name);
                    if (!Archive.Matches(from.FilePath, from)) throw new InvalidDataException("起点版本校验失败。");
                    Validate(from.FilePath);
                }
                else
                {
                    target = current.Resolve(name);
                    if (target.Tip(target.Read()) == null) throw new IOException("未找到目标分支的历史版本。");
                    Validate(target.Model);
                }
                EnsureSaved(doc, current.Model);
                var tip = current.Tip(current.Read());
                if (!current.MatchesBase(tip))
                {
                    byte[] image = Preview(doc, current.Model);
                    using (var stream = Archive.OpenSaved(current.Model))
                        current.SaveLocked(stream, Kind.Protection, "切换到「" + name + "」前的进度", image, DateTime.UtcNow);
                }
                if (from != null) target = current.ForkLocked(from, name);
                CheckActive(doc, current.Model);
                if (doc.Modified) throw new IOException("模型有新修改，请先保存后再切换。");
                Writing = true;
                try
                {
                    bool already;
                    var opened = RhinoDoc.Open(target.Model, out already);
                    if (opened == null || !Archive.Same(opened.Path, target.Model))
                        throw new IOException("分支已保留，Rhino 未能打开工作文件。\n" + target.Model);
                    CheckActive(opened, target.Model);
                    return target;
                }
                finally { Writing = false; }
            }
        }

        // Runs from a modeless panel on the Rhino UI thread, outside a running command.
        // Validate before saving. For an unarchived design, verify a separate
        // recovery copy before opening another document. Neither step creates
        // a version. Only publish the new base after Rhino writes successfully.
        public static Revision Restore(RhinoDoc doc, Archive archive, Revision target)
        {
            string path = archive.Model;
            CheckActive(doc, path);
            if (target.Branch != archive.Branch) throw new IOException("请先切换到对应分支，再恢复该分支的版本。");
            if (doc.Worksession.ModelCount > 1 || !String.IsNullOrEmpty(doc.Worksession.FileName))
                throw new InvalidOperationException("工作会话中请使用「另存方案」，单独打开主模型后再恢复。");
            string staged = Path.Combine(Path.GetDirectoryName(path), ".rtm-restore-" + Guid.NewGuid().ToString("N") + ".3dm");
            using (archive.Lock())
            {
                var history = archive.Read();
                target = archive.RequireVersion(target,history);
                if (archive.Unreadable != 0) throw new IOException("存在无法读取的版本，已停止恢复。");
                var prior = archive.Tip(history);
                archive.CheckRecoveryFolder();
                Revision safety = null;
                bool restored = false;
                try
                {
                    Archive.Extract(target, staged);
                    Validate(staged);
                    EnsureSaved(doc, path);
                    Writing = true;
                    safety = archive.MatchesBase(prior) && Archive.Matches(prior.FilePath,prior)
                        ? prior : archive.ProtectLocked();
                    CheckActive(doc, path);
                    if (doc.Modified) throw new IOException("模型发生了新修改，已停止恢复。");
                    bool alreadyOpen;
                    var opened = RhinoDoc.Open(staged, out alreadyOpen);
                    if (opened == null || alreadyOpen) throw new IOException("Rhino 未能打开恢复副本。");
                    CheckActive(opened, staged);
                    if (!archive.MatchesBase(safety)) throw new IOException("原文件发生了外部修改，已停止写入。");
                    if (!SaveAsActive(opened, path)) throw new IOException("Rhino 无法将历史模型保存到原路径。");
                    restored = true;
                    CheckActive(opened, path);
                    archive.RecordPositionLocked(target);
                    archive.TrimRecoveryLocked();
                    return target;
                }
                catch (Exception ex)
                {
                    if (safety == null) throw;
                    string info = restored ? "已写回原模型，更新当前版本时出错。请先核对恢复位置。" : "未能完成恢复，请核对当前文档的路径。";
                    string source = safety.Number == 0 ? safety.FilePath : safety.Code;
                    throw new IOException(info + "\n之前的进度已保护在 " + source + "。\n" + ex.Message, ex);
                }
                finally
                {
                    Writing = false;
                    var current = RhinoDoc.ActiveDoc;
                    if (current != null && !Archive.Same(current.Path, staged))
                    {
                        try { File.Delete(staged); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }
        }
    }
}

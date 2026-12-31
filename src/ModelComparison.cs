using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Rhino;
using Rhino.DocObjects;
using Rhino.FileIO;
using Rhino.Geometry;

namespace RhinoTimeMachine
{
    internal enum Change { Added, Removed, Modified, Unchanged }

    // Own both File3dms for the whole preview. File3dmObject.Geometry can borrow
    // native storage from its parent file. Nothing here opens or edits a RhinoDoc.
    internal sealed class ModelComparison : IDisposable
    {
        // The overload that reads a File3dm without an active document arrived in 9.1.
        // Resolve it once per process, keeping the assembly loadable on Rhino 9.0.
        internal static readonly Func<ObjectAttributes, File3dm, System.Drawing.Color> FileColor = BindFileColor();

        static Func<ObjectAttributes, File3dm, System.Drawing.Color> BindFileColor()
        {
            var method = typeof(ObjectAttributes).GetMethod("DrawColor", new[] { typeof(File3dm) });
            if (method == null) return FileColor90;
            return (Func<ObjectAttributes, File3dm, System.Drawing.Color>)Delegate.CreateDelegate(
                typeof(Func<ObjectAttributes, File3dm, System.Drawing.Color>), method);
        }

        internal static System.Drawing.Color FileColor90(ObjectAttributes attributes, File3dm file)
        {
            if (attributes.ColorSource == ObjectColorSource.ColorFromObject) return attributes.ObjectColor;
            // Compare the archived layer and material tables, never the active RhinoDoc.
            var layer = file.AllLayers.FindIndex(attributes.LayerIndex);
            if (attributes.ColorSource != ObjectColorSource.ColorFromMaterial)
                return layer == null ? System.Drawing.Color.Black : layer.Color;

            int index = attributes.MaterialSource == ObjectMaterialSource.MaterialFromLayer
                ? (layer == null ? -1 : layer.RenderMaterialIndex) : attributes.MaterialIndex;
            var material = (index < 0 ? null : file.AllMaterials.FindIndex(index)) ?? Material.DefaultMaterial;
            return material.IsPhysicallyBased
                ? material.PhysicallyBased.BaseColor.AsSystemColor() : material.DiffuseColor;
        }

        internal sealed class Part
        {
            internal Guid Id;
            internal string Name;
            internal GeometryBase Geometry;
            internal BoundingBox Box;
            internal Transform Placement = Transform.Identity;
            internal Part[] Members;
            internal bool Proxy;
            internal uint Crc;
            internal object Appearance;

            internal bool SameShape(Part other)
            {
                if (Geometry == null || other.Geometry == null) return false;
                if (Members != null || other.Members != null)
                {
                    if (Members == null || other.Members == null || Placement != other.Placement ||
                        Members.Length != other.Members.Length) return false;
                    for (int i = 0; i < Members.Length; i++)
                        if (!Members[i].SameAs(other.Members[i])) return false;
                    return true;
                }
                if (Crc != other.Crc || !GeometryBase.GeometryEquals(Geometry, other.Geometry)) return false;
                var a = Geometry as Brep;
                var b = other.Geometry as Brep;
                if (a != null && b != null)
                {
                    if (a.Faces.Count != b.Faces.Count) return false;
                    for (int i=0; i<a.Faces.Count; i++)
                        if (!FaceComparison.SameAppearance(a.Faces[i],b.Faces[i])) return false;
                }
                return true;
            }

            internal bool SameAs(Part other)
            {
                return Name == other.Name && Appearance.Equals(other.Appearance) && SameShape(other);
            }
        }

        internal sealed class Pair
        {
            internal Part Before, After;
            internal Change Kind;
            internal List<Pair> Faces;
            internal int FaceCount;

            internal void Reverse()
            {
                var p = Before; Before = After; After = p;
                if (Kind == Change.Added) Kind = Change.Removed;
                else if (Kind == Change.Removed) Kind = Change.Added;
                if (Faces != null) foreach (var group in Faces) group.Reverse();
            }
        }

        sealed class Scene : IDisposable
        {
            readonly File3dm file;
            readonly Dictionary<Guid, File3dmObject> objects = new Dictionary<Guid, File3dmObject>();
            readonly Dictionary<Guid, Guid[]> definitions = new Dictionary<Guid, Guid[]>();
            readonly Dictionary<Guid, Part[]> contents = new Dictionary<Guid, Part[]>();
            readonly Dictionary<int, string> layers = new Dictionary<int, string>();
            readonly List<Brep> conversions = new List<Brep>();
            internal readonly Dictionary<Guid, Part> Parts = new Dictionary<Guid, Part>();
            internal int Proxies;
            internal double Tolerance { get { return file.Settings.ModelAbsoluteTolerance; } }

            internal Scene(Revision revision, UnitSystem units)
            {
                // Keep a read handle open across validation and parsing.
                using (Archive.OpenSaved(revision.FilePath))
                {
                    if (!Archive.Matches(revision.FilePath, revision))
                        throw new InvalidDataException(revision.Code + " 存档校验失败，请检查版本文件。");
                    file = File3dm.Read(revision.FilePath);
                }
                if (file == null) throw new InvalidDataException("无法读取 " + revision.Code + " 的模型。");
                try
                {
                    if (file.Settings.ModelUnitSystem != units)
                        throw new InvalidDataException(revision.Code + " 和当前模型的单位不同，无法在同一坐标系中对比。");
                    foreach (var def in file.AllInstanceDefinitions)
                        definitions[def.Id] = def.GetObjectIds();
                    foreach (var obj in file.Objects)
                        objects.Add(obj.Attributes.ObjectId, obj);
                    foreach (var entry in objects)
                    {
                        var a = entry.Value.Attributes;
                        if (a.IsInstanceDefinitionObject || a.Space == ActiveSpace.PageSpace) continue;
                        var part = ReadPart(entry.Value, new HashSet<Guid>());
                        Parts.Add(part.Id, part);
                        if (part.Proxy) Proxies++;
                    }
                }
                catch { Dispose(); throw; }
            }

            Part ReadPart(File3dmObject obj, HashSet<Guid> stack)
            {
                var a = obj.Attributes;
                string layer;
                if (!layers.TryGetValue(a.LayerIndex, out layer))
                {
                    var item = file.AllLayers.FindIndex(a.LayerIndex);
                    layer = item == null ? a.LayerIndex.ToString() : item.FullPath;
                    layers.Add(a.LayerIndex, layer);
                }
                var p = new Part {
                    Id = a.ObjectId, Name = a.Name ?? "", Geometry = obj.Geometry,
                    Appearance = new { layer, a.Mode, a.Visible, a.ColorSource, color = FileColor(a, file).ToArgb(),
                        a.MaterialSource, a.MaterialIndex, a.LinetypeSource, a.LinetypeIndex, a.LinetypePatternScale }
                };
                var g = p.Geometry;
                if (g == null) throw new InvalidDataException("存档包含无法读取的对象。");
                var instance = g as InstanceReferenceGeometry;
                if (instance != null)
                {
                    Guid id = instance.ParentIdefId;
                    Guid[] members;
                    if (stack.Count >= 64 || !stack.Add(id))
                        throw new InvalidDataException("块嵌套过深或存在循环引用。");
                    if (definitions.TryGetValue(id, out members) && members != null && members.Length > 0 &&
                        members.All(x => objects.ContainsKey(x)))
                    {
                        p.Placement = instance.Xform;
                        if (!contents.TryGetValue(id, out p.Members))
                        {
                            p.Members = members.OrderBy(x=>x).Select(x => ReadPart(objects[x],stack)).ToArray();
                            contents.Add(id, p.Members);
                        }
                        p.Box = BoundingBox.Empty;
                        foreach (var member in p.Members)
                        {
                            var box = member.Box;
                            box.Transform(p.Placement);
                            if (box.IsValid) p.Box.Union(box);
                            p.Proxy |= member.Proxy;
                        }
                        stack.Remove(id);
                        return p;
                    }
                    stack.Remove(id);
                }
                p.Box = g.GetBoundingBox(false);
                if (g is Surface)
                {
                    var extrusion = g as Extrusion;
                    var brep = extrusion != null ? extrusion.ToBrep(true) : Brep.TryConvertBrep(g);
                    if (brep != null) { conversions.Add(brep); p.Geometry = g = brep; }
                }
                p.Crc = g.DataCRC(0);
                p.Proxy = !(g is Brep || g is Curve || g is Mesh || g is SubD || g is Point ||
                    g is PointCloud || g is Hatch || g is TextDot || g is AnnotationBase);
                return p;
            }

            public void Dispose()
            {
                foreach (var g in conversions) g.Dispose();
                file.Dispose();
            }
        }

        Scene before, after;
        readonly List<Brep> fragments = new List<Brep>();
        double tolerance;
        internal Revision A, B;
        internal readonly List<Pair> Objects = new List<Pair>();
        internal bool Inferred;
        internal bool HasFaceDetails, FaceFallback;
        internal int ProxyCount { get { return before.Proxies + after.Proxies; } }
        internal int Count(Change kind) { return Objects.Count(x => x.Kind == kind); }

        internal ModelComparison(Revision a, Revision b, UnitSystem units)
        {
            if (a.Number == b.Number) throw new ArgumentException("请选择两个不同的版本。");
            A = a;
            B = b;
            try
            {
                before = new Scene(a, units);
                after = new Scene(b, units);
                tolerance = Math.Max(RhinoMath.ZeroTolerance,Math.Min(before.Tolerance,after.Tolerance));
                Match();
            }
            catch { Dispose(); throw; }
        }

        void Match()
        {
            var remaining = new Dictionary<Guid,Part>(after.Parts);
            var missing = new List<Part>();
            foreach (var x in before.Parts.Values)
            {
                Part y;
                if (remaining.TryGetValue(x.Id,out y))
                {
                    Matched(x,y);
                    remaining.Remove(y.Id);
                }
                else missing.Add(x);
            }

            // Some regenerated/imported files share no IDs. Pair equal shapes
            // first, then only uniquely named objects of the same geometry type.
            // Never infer a match in a normal history with surviving Rhino IDs.
            if (Objects.Count == 0 && missing.Count > 0 && remaining.Count > 0)
            {
                var shapes = remaining.Values.ToLookup(x => new { x.Name, x.Crc });
                var left = new List<Part>();
                foreach (var x in missing)
                {
                    var y = shapes[new { x.Name, x.Crc }].FirstOrDefault(p => remaining.ContainsKey(p.Id) && x.SameShape(p));
                    if (y == null) { left.Add(x); continue; }
                    Matched(x,y);
                    remaining.Remove(y.Id);
                }
                var names = remaining.Values.ToLookup(p=>p.Name);
                var unique = left.ToLookup(p=>p.Name);
                missing.Clear();
                foreach (var x in left)
                {
                    if (x.Name.Length > 0 && unique[x.Name].Count() == 1 && names[x.Name].Count() == 1 &&
                        names[x.Name].First().Geometry.ObjectType == x.Geometry.ObjectType)
                    {
                        var y = names[x.Name].First();
                        Matched(x,y);
                        remaining.Remove(y.Id);
                    }
                    else missing.Add(x);
                }
                Inferred = Objects.Count > 0;
            }
            foreach (var x in missing) Objects.Add(new Pair { Before=x, Kind=Change.Removed });
            foreach (var y in remaining.Values) Objects.Add(new Pair { After=y, Kind=Change.Added });
        }

        void Matched(Part x, Part y)
        {
            bool geometryChanged = !x.SameShape(y);
            bool attributesChanged = x.Name != y.Name || !x.Appearance.Equals(y.Appearance);
            var pair = new Pair { Before=x, After=y, Kind=geometryChanged || attributesChanged ? Change.Modified : Change.Unchanged };
            Objects.Add(pair);
            var a = x.Geometry as Brep;
            var b = y.Geometry as Brep;
            if (!geometryChanged || a == null || b == null || Math.Max(a.Faces.Count,b.Faces.Count) < 2) return;
            try
            {
                if (!a.IsValid || !b.IsValid) { FaceFallback = true; return; }
                var faces = new FaceComparison(a,b,tolerance);
                if (faces.Before.All(k=>k == Change.Removed) && faces.After.All(k=>k == Change.Added))
                {
                    // No correspondence survived a topology rebuild.
                    FaceFallback = true;
                    return;
                }
                if (faces.Before.All(k=>k == Change.Unchanged) && faces.After.All(k=>k == Change.Unchanged))
                {
                    // Face/edge reordering alone should not light up a solid.
                    if (!attributesChanged) pair.Kind = Change.Unchanged;
                    return;
                }
                if (faces.Before.All(k=>k == Change.Modified) && faces.After.All(k=>k == Change.Modified)) return;
                var groups = new List<Pair>();
                foreach (Change kind in Enum.GetValues(typeof(Change)))
                {
                    var oldIds = Indices(faces.Before,kind);
                    var newIds = Indices(faces.After,kind);
                    if (oldIds.Length == 0 && newIds.Length == 0) continue;
                    groups.Add(new Pair { Kind=kind, Before=Fragment(a,oldIds), After=Fragment(b,newIds),
                        FaceCount=Math.Max(oldIds.Length,newIds.Length) });
                }
                pair.Faces = groups;
                HasFaceDetails = true;
            }
            catch (InvalidOperationException) { FaceFallback = true; }
            catch (ArgumentException) { FaceFallback = true; }
        }

        static int[] Indices(Change[] kinds, Change kind)
        {
            return Enumerable.Range(0,kinds.Length).Where(i=>kinds[i] == kind).ToArray();
        }

        // Group faces once on the comparison worker. Keep original trims and
        // never allocate new Breps in the Rhino draw loop.
        Part Fragment(Brep source, int[] indices)
        {
            if (indices.Length == 0) return null;
            var piece = indices.Length == source.Faces.Count ? source : source.DuplicateSubBrep(indices);
            if (piece == null) throw new InvalidOperationException("无法提取对比面。");
            if (!ReferenceEquals(source,piece)) fragments.Add(piece);
            if (piece.Faces.Count != indices.Length) throw new InvalidOperationException("对比面数量不符。");
            return new Part { Geometry=piece, Box=piece.GetBoundingBox(true) };
        }

        internal void Reverse()
        {
            var temp = A; A = B; B = temp;
            foreach (var item in Objects) item.Reverse();
        }

        public void Dispose()
        {
            Objects.Clear();
            foreach (var piece in fragments) piece.Dispose();
            fragments.Clear();
            if (before != null) before.Dispose();
            if (after != null) after.Dispose();
            before = after = null;
        }
    }
}

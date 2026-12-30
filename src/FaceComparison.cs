using System;
using System.Collections.Generic;
using System.Linq;
using Rhino.Geometry;

namespace RhinoTimeMachine
{
    // A Brep face index is local to one snapshot. Build correspondences in
    // model space, then compare the underlying surfaces and the trims separately.
    internal sealed class FaceComparison
    {
        internal readonly Change[] Before, After;

        sealed class Face
        {
            internal readonly BrepFace Value;
            internal readonly int[] Edges;
            internal Face Match;
            internal bool SameSurface, SameBoundary;
            internal Face(BrepFace face)
            {
                Value = face;
                Edges = face.AdjacentEdges().Distinct().ToArray();
            }
        }

        sealed class Candidate
        {
            internal Face A, B;
            internal int Shared;
            internal bool SameSurface, SameBoundary, SameId;
        }

        internal FaceComparison(Brep a, Brep b, double tolerance)
        {
            var left = a.Faces.Select(f=>new Face(f)).ToArray();
            var right = b.Faces.Select(f=>new Face(f)).ToArray();
            var forward = EmptyMap(a.Edges.Count);
            var backward = EmptyMap(b.Edges.Count);
            MapEdges(a,b,forward,backward,tolerance);
            var candidates = new List<Candidate>();
            // Face IDs are optional and are normally empty in Rhino files.
            var ids = left.Where(x=>x.Value.Id != Guid.Empty).ToLookup(x=>x.Value.Id);
            foreach (var y in right)
            {
                var shared = new Dictionary<int,int>();
                foreach (int j in y.Edges)
                {
                    int i = backward[j];
                    if (i < 0) continue;
                    foreach (int index in a.Edges[i].AdjacentFaces().Distinct())
                    {
                        int n;
                        shared.TryGetValue(index,out n);
                        shared[index] = n+1;
                    }
                }
                var key = y.Value.Id;
                if (key != Guid.Empty && ids[key].Count() == 1)
                {
                    int index = ids[key].First().Value.FaceIndex;
                    if (!shared.ContainsKey(index)) shared.Add(index,0);
                }
                foreach (var item in shared)
                {
                    var x = left[item.Key];
                    bool sameId = key != Guid.Empty && x.Value.Id == key;
                    // A shared edge also belongs to the face on the other side.
                    // Do not mistake a neighbor for a replacement face.
                    bool sameSurface = SameSupport(x.Value,y.Value,tolerance);
                    if (!sameSurface && !sameId && item.Value < 2 &&
                        (x.Edges.Length > 1 || y.Edges.Length > 1)) continue;
                    candidates.Add(new Candidate {
                        A=x, B=y, Shared=item.Value, SameId=sameId, SameSurface=sameSurface,
                        SameBoundary=item.Value == x.Edges.Length && item.Value == y.Edges.Length &&
                            x.Value.Loops.Count == y.Value.Loops.Count
                    });
                }
            }
            foreach (var c in candidates.OrderByDescending(x=>x.SameId)
                .ThenByDescending(x=>x.SameBoundary && x.SameSurface)
                .ThenByDescending(x=>x.SameSurface).ThenByDescending(x=>x.Shared))
            {
                if (c.A.Match != null || c.B.Match != null) continue;
                c.A.Match = c.B;
                c.B.Match = c.A;
                c.A.SameSurface = c.B.SameSurface = c.SameSurface;
                c.A.SameBoundary = c.B.SameBoundary = c.SameBoundary;
            }

            // A relocated face can share no edges at all. With equal numbers
            // of unmatched faces the two sets represent the before/after edit.
            // No arbitrary index pairing is needed to render those two sets.
            Before = Enumerable.Repeat(left.Length == right.Length ? Change.Modified : Change.Removed,left.Length).ToArray();
            After = Enumerable.Repeat(left.Length == right.Length ? Change.Modified : Change.Added,right.Length).ToArray();
            foreach (var x in left)
            {
                var y = x.Match;
                if (y == null) continue;
                bool stable = x.SameSurface && SameAppearance(x.Value,y.Value) &&
                    (x.SameBoundary || (x.Edges.Length == y.Edges.Length &&
                    FollowsNeighbor(x,left,forward) && FollowsNeighbor(y,right,backward)));
                Before[x.Value.FaceIndex] = After[y.Value.FaceIndex] = stable ? Change.Unchanged : Change.Modified;
            }
        }

        internal static bool SameAppearance(BrepFace a, BrepFace b)
        {
            return a.PerFaceColor == b.PerFaceColor && a.MaterialChannelIndex == b.MaterialChannelIndex;
        }

        static int[] EmptyMap(int count) { return Enumerable.Repeat(-1,count).ToArray(); }

        static void MapEdges(Brep a, Brep b, int[] forward, int[] backward, double tolerance)
        {
            // Spatial lookup avoids comparing every pair of faces on large solids.
            using (var tree = new RTree())
            {
                for (int i = 0; i < a.Edges.Count; i++)
                    tree.Insert(a.Edges[i].GetBoundingBox(true).Center,i);
                for (int j = 0; j < b.Edges.Count; j++)
                {
                    var edge = b.Edges[j];
                    var center = edge.GetBoundingBox(true).Center;
                    tree.Search(new Sphere(center,tolerance*2),delegate(object s,RTreeEventArgs e) {
                        if (forward[e.Id] >= 0 || !SameEdge(a.Edges[e.Id],edge,tolerance)) return;
                        forward[e.Id] = j;
                        backward[j] = e.Id;
                        e.Cancel = true;
                    });
                }
            }
        }

        static bool SameEdge(BrepEdge a, BrepEdge b, double tol)
        {
            if (a.IsClosed != b.IsClosed) return false;
            if (!a.IsClosed)
            {
                var start = a.PointAtStart;
                var end = a.PointAtEnd;
                if (!(start.DistanceTo(b.PointAtStart) <= tol && end.DistanceTo(b.PointAtEnd) <= tol) &&
                    !(start.DistanceTo(b.PointAtEnd) <= tol && end.DistanceTo(b.PointAtStart) <= tol)) return false;
                if (a.IsLinear(tol*.25) && b.IsLinear(tol*.25)) return true;
            }
            if (Math.Abs(a.GetLength()-b.GetLength()) > tol*2) return false;
            if (GeometryBase.GeometryEquals(a,b)) return true;
            // Curve direction and seam position are not face edits.
            double max,u,v,min,s,t;
            return Curve.GetDistancesBetweenCurves(a,b,tol*.25,out max,out u,out v,out min,out s,out t) && max <= tol;
        }

        static bool Parallel(Vector3d a, Vector3d b)
        {
            return Vector3d.CrossProduct(a,b).Length <= 1e-8;
        }

        static bool SameSupport(BrepFace a,BrepFace b,double tol)
        {
            var first = a.UnderlyingSurface();
            var second = b.UnderlyingSurface();
            if (GeometryBase.GeometryEquals(first,second)) return true;
            // Moving a cap can extend the parameter domain of its side faces.
            // Check their supporting geometry independently of that domain.
            Plane p,q;
            if (a.TryGetPlane(out p,tol))
                return b.TryGetPlane(out q,tol) && Parallel(p.Normal,q.Normal) &&
                    Math.Abs(p.DistanceTo(q.Origin)) <= tol && Math.Abs(q.DistanceTo(p.Origin)) <= tol;
            Cylinder r,s;
            if (a.TryGetCylinder(out r,tol))
                return b.TryGetCylinder(out s,tol) && Parallel(r.Axis,s.Axis) &&
                    Math.Abs(r.Radius-s.Radius) <= tol && Vector3d.CrossProduct(r.Center-s.Center,r.Axis).Length <= tol;
            Sphere m,n;
            if (a.TryGetSphere(out m,tol))
                return b.TryGetSphere(out n,tol) && m.Center.DistanceTo(n.Center) <= tol && Math.Abs(m.Radius-n.Radius) <= tol;
            var nurbs = first as NurbsSurface;
            return nurbs != null && second is NurbsSurface && nurbs.EpsilonEquals((NurbsSurface)second,tol);
        }

        static bool FollowsNeighbor(Face face,Face[] faces,int[] map)
        {
            // A pull on one box face also stretches the four side trims. Keep
            // those sides gray only if a stationary edge anchors the face and
            // all changed outer edges touch an actually moving neighbor.
            if (!face.Edges.Any(i=>map[i] >= 0) || face.Value.Loops.Count != face.Match.Value.Loops.Count) return false;
            foreach (var loop in face.Value.Loops)
                if (loop.LoopType != BrepLoopType.Outer &&
                    loop.Trims.Any(t=>t.Edge != null && map[t.Edge.EdgeIndex] < 0)) return false;
            var moved = new HashSet<int>();
            var edges = face.Value.Brep.Edges;
            foreach (int i in face.Edges)
            {
                if (map[i] >= 0) continue;
                var edge = edges[i];
                if (!edge.AdjacentFaces().Any(k=>k != face.Value.FaceIndex && !faces[k].SameSurface)) continue;
                moved.Add(edge.StartVertex.VertexIndex);
                moved.Add(edge.EndVertex.VertexIndex);
            }
            return moved.Count != 0 && face.Edges.All(i=>map[i] >= 0 ||
                moved.Contains(edges[i].StartVertex.VertexIndex) || moved.Contains(edges[i].EndVertex.VertexIndex));
        }
    }
}

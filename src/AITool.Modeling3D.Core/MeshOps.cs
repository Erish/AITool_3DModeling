using System.Numerics;

namespace AITool.Modeling3D.Core;

/// <summary>Mesh editing operations (Blender/Maya-style modeling tools).</summary>
public static class MeshOps
{
    /// <summary>
    /// Extrudes the given faces along their normals by <paramref name="distance"/>
    /// meters (local space). Returns the indices of the new cap faces.
    /// Side walls are created only on the selection boundary:
    /// edges shared by two selected faces get no internal wall.
    /// </summary>
    public static List<int> ExtrudeFaces(MeshObject mesh, IReadOnlyCollection<int> faceIndices,
        float distance)
    {
        var caps = new List<int>();
        var startVertexCount = mesh.Vertices.Count;
        var selected = faceIndices.Where(i => i >= 0 && i < mesh.Faces.Count)
            .Distinct().OrderByDescending(i => i).ToList();
        // Edges shared by two selected faces are internal to the
        // extruded region; walls belong only on boundary edges.
        var selectedEdgeUse = new Dictionary<(int, int), int>();
        foreach (var faceIndex in selected)
        {
            var f = mesh.Faces[faceIndex];
            for (var i = 0; i < f.Length; i++)
            {
                var edge = NormalizeEdge(f[i], f[(i + 1) % f.Length]);
                selectedEdgeUse[edge] =
                    selectedEdgeUse.GetValueOrDefault(edge) + 1;
            }
        }
        foreach (var faceIndex in selected)
        {
            var face = mesh.Faces[faceIndex];
            var normal = mesh.FaceNormalLocal(faceIndex);
            var offset = normal * distance;
            var newVerts = new int[face.Length];
            for (var i = 0; i < face.Length; i++)
            {
                if (distance == 0)
                {
                    // Caps start on the originals and are dragged;
                    // duplicates here are intentional.
                    newVerts[i] = mesh.Vertices.Count;
                    mesh.Vertices.Add(mesh.Vertices[face[i]]);
                    if (mesh.Uvs.Count > face[i])
                        mesh.Uvs.Add(mesh.Uvs[face[i]]);
                }
                else
                {
                    newVerts[i] = AddVertexReusing(mesh,
                        mesh.Vertices[face[i]] + offset, face[i]);
                }
            }
            // Side walls. Winding chosen so normals point away from the prism.
            for (var i = 0; i < face.Length; i++)
            {
                var j = (i + 1) % face.Length;
                if (selectedEdgeUse.GetValueOrDefault(
                        NormalizeEdge(face[i], face[j])) > 1)
                    continue;
                var wall = new[]
                    { face[i], face[j], newVerts[j], newVerts[i] };
                if (distance == 0) mesh.Faces.Add(wall);
                else TryAddFace(mesh, wall);
            }
            mesh.Faces[faceIndex] = newVerts;
            caps.Add(faceIndex);
        }
        // At distance 0 the caps sit on the original vertices and
        // are about to be dragged, so merging is left to confirm.
        return distance == 0
            ? caps
            : MergeCoincidentCreated(mesh, caps, startVertexCount);
    }

    /// <summary>
    /// Extrudes edges, creating one quad face per edge. Vertices
    /// shared by several selected edges map to a single new
    /// vertex, so generated faces share (merge) that vertex.
    /// New vertices start on the originals, ready to be dragged.
    /// Returns the new edges (the extruded copies).
    /// </summary>
    public static List<(int A, int B)> ExtrudeEdges(MeshObject mesh,
        IReadOnlyCollection<(int A, int B)> edges)
    {
        var newVertex = new Dictionary<int, int>();
        int Map(int v)
        {
            if (newVertex.TryGetValue(v, out var mapped)) return mapped;
            mapped = mesh.Vertices.Count;
            mesh.Vertices.Add(mesh.Vertices[v]);
            if (mesh.Uvs.Count > v) mesh.Uvs.Add(mesh.Uvs[v]);
            newVertex[v] = mapped;
            return mapped;
        }
        var created = new List<(int A, int B)>();
        foreach (var (a, b) in edges.Distinct())
        {
            if (a < 0 || b < 0 || a >= mesh.Vertices.Count ||
                b >= mesh.Vertices.Count || a == b)
                continue;
            var na = Map(a);
            var nb = Map(b);
            // Orient like the adjacent face's directed edge so the
            // new face's normal continues the surface.
            var directed = (a, b);
            foreach (var face in mesh.Faces)
                for (var i = 0; i < face.Length; i++)
                    if (face[i] == b &&
                        face[(i + 1) % face.Length] == a)
                        directed = (b, a);
            var (from, to) = directed;
            var nFrom = from == a ? na : nb;
            var nTo = to == a ? na : nb;
            mesh.Faces.Add(new[] { to, from, nFrom, nTo });
            created.Add(NormalizeEdge(na, nb));
        }
        return created;
    }

    private static (long, long, long) PositionKey(Vector3 v) =>
        ((long)Math.Round(v.X * 100000),
         (long)Math.Round(v.Y * 100000),
         (long)Math.Round(v.Z * 100000));

    /// <summary>
    /// Returns the existing vertex at the same coordinates when
    /// one is already there, instead of creating a duplicate that
    /// would need merging (and spawn unneeded faces) later.
    /// </summary>
    private static int AddVertexReusing(MeshObject mesh,
        Vector3 point, int uvSource)
    {
        var key = PositionKey(point);
        for (var i = 0; i < mesh.Vertices.Count; i++)
            if (PositionKey(mesh.Vertices[i]) == key) return i;
        var index = mesh.Vertices.Count;
        mesh.Vertices.Add(point);
        if (mesh.Uvs.Count > uvSource)
            mesh.Uvs.Add(mesh.Uvs[uvSource]);
        return index;
    }

    /// <summary>
    /// Adds a face only when it has at least 3 distinct vertices
    /// and no existing face uses the same vertex set.
    /// </summary>
    private static bool TryAddFace(MeshObject mesh, int[] face)
    {
        var cleaned = face.Distinct().ToArray();
        if (cleaned.Length < 3) return false;
        var signature = string.Join(",", cleaned.OrderBy(v => v));
        foreach (var existing in mesh.Faces)
            if (string.Join(",", existing.Distinct()
                    .OrderBy(v => v)) == signature)
                return false;
        mesh.Faces.Add(cleaned);
        return true;
    }

    private sealed record StripFace(int FaceIndex, (int A, int B) Entry,
        (int A, int B) Opposite, bool HasNext);

    private static (int A, int B) NormalizeEdge(int a, int b) =>
        a < b ? (a, b) : (b, a);

    private static bool FaceHasEdge(int[] face, (int A, int B) edge)
    {
        for (var i = 0; i < face.Length; i++)
        {
            var j = (i + 1) % face.Length;
            if (NormalizeEdge(face[i], face[j]) == edge) return true;
        }
        return false;
    }

    /// <summary>Quad faces that contain <paramref name="edge"/> itself.</summary>
    private static List<StripFace> EntryFaces(MeshObject mesh,
        (int A, int B) edge)
    {
        var result = new List<StripFace>();
        for (var i = 0; i < mesh.Faces.Count; i++)
        {
            var face = mesh.Faces[i];
            if (face.Length != 4 || !FaceHasEdge(face, edge)) continue;
            var start = -1;
            for (var j = 0; j < 4; j++)
                if (NormalizeEdge(face[j], face[(j + 1) % 4]) == edge)
                    start = j;
            var opposite = NormalizeEdge(face[(start + 2) % 4],
                face[(start + 3) % 4]);
            result.Add(new StripFace(i, edge, opposite, false));
        }
        return result;
    }

    /// <summary>
    /// Walks the quad strip through <paramref name="edge"/> in both
    /// directions (Maya/Blender edge-loop traversal). Stops at boundaries,
    /// non-quad faces, or when the loop closes.
    /// </summary>
    private static List<StripFace> CollectStrip(MeshObject mesh, (int A, int B) edge)
    {
        var strip = new List<StripFace>();
        var visited = new HashSet<int>();
        var startFaces = Enumerable.Range(0, mesh.Faces.Count)
            .Where(i => FaceHasEdge(mesh.Faces[i], edge)).ToList();
        foreach (var startFace in startFaces)
        {
            var currentEdge = edge;
            var currentFace = startFace;
            while (true)
            {
                var face = mesh.Faces[currentFace];
                if (face.Length != 4 || !visited.Add(currentFace)) break;
                // Rotate so the entry edge is v0-v1; opposite is v3-v2.
                var start = -1;
                for (var i = 0; i < 4; i++)
                {
                    if (NormalizeEdge(face[i], face[(i + 1) % 4]) == currentEdge)
                    {
                        start = i;
                        break;
                    }
                }
                if (start < 0) break;
                var v2 = face[(start + 2) % 4];
                var v3 = face[(start + 3) % 4];
                var opposite = NormalizeEdge(v2, v3);
                var nextFace = -1;
                if (opposite != edge)
                {
                    for (var i = 0; i < mesh.Faces.Count; i++)
                    {
                        if (i != currentFace && FaceHasEdge(mesh.Faces[i], opposite))
                        {
                            nextFace = i;
                            break;
                        }
                    }
                }
                var hasNext = nextFace >= 0 && mesh.Faces[nextFace].Length == 4 &&
                              !visited.Contains(nextFace);
                strip.Add(new StripFace(currentFace, currentEdge, opposite, hasNext));
                if (!hasNext) break;
                currentEdge = opposite;
                currentFace = nextFace;
            }
        }
        return strip;
    }

    /// <summary>
    /// Inserts an edge loop through the quad strip containing
    /// <paramref name="edge"/> (loop cut). <paramref name="fraction"/> is
    /// the position across each quad from the entry edge (0.5 = middle).
    /// Returns the new loop edges. Empty when the edge is not in any quad.
    /// </summary>
    public static List<(int A, int B)> InsertEdgeLoop(MeshObject mesh,
        (int A, int B) edge, float fraction = 0.5f)
    {
        var newEdges = new List<(int A, int B)>();
        var t = Math.Clamp(fraction, 0.01f, 0.99f);
        var strip = CollectStrip(mesh, NormalizeEdge(edge.A, edge.B));
        if (strip.Count == 0) return newEdges;
        var stripFaces = strip.Select(f => f.FaceIndex).ToHashSet();

        // Points on the entry/opposite edges of each strip quad; the loop
        // crosses the selected edge at fraction t from edge.A to edge.B.
        var pointByEdge = new Dictionary<(int, int), (int Vertex, float FromMin)>();
        var insertions = new List<(int FaceIndex, int Vertex, float FromMin,
            (int, int) Edge)>();
        (int Vertex, float FromMin) PointOnEdge(int from, int to, float s)
        {
            var normalized = NormalizeEdge(from, to);
            if (pointByEdge.TryGetValue(normalized, out var existing))
                return existing;
            var fromMin = from < to ? s : 1f - s;
            var index = mesh.Vertices.Count;
            mesh.Vertices.Add(mesh.Vertices[from] +
                (mesh.Vertices[to] - mesh.Vertices[from]) * s);
            if (mesh.Uvs.Count > Math.Max(from, to))
                mesh.Uvs.Add(mesh.Uvs[from] + (mesh.Uvs[to] - mesh.Uvs[from]) * s);
            pointByEdge[normalized] = (index, fromMin);
            for (var i = 0; i < mesh.Faces.Count; i++)
            {
                if (stripFaces.Contains(i)) continue;
                if (FaceHasEdge(mesh.Faces[i], normalized))
                    insertions.Add((i, index, fromMin, normalized));
            }
            return (index, fromMin);
        }

        foreach (var stripFace in strip)
        {
            var face = mesh.Faces[stripFace.FaceIndex];
            var start = -1;
            for (var i = 0; i < 4; i++)
            {
                if (NormalizeEdge(face[i], face[(i + 1) % 4]) == stripFace.Entry)
                {
                    start = i;
                    break;
                }
            }
            var v0 = face[start];
            var v1 = face[(start + 1) % 4];
            var v2 = face[(start + 2) % 4];
            var v3 = face[(start + 3) % 4];

            int entryPoint;
            float s;
            if (pointByEdge.TryGetValue(stripFace.Entry, out var known))
            {
                entryPoint = known.Vertex;
                s = v0 < v1 ? known.FromMin : 1f - known.FromMin;
            }
            else
            {
                // Entry is the selected edge: t measured from edge.A.
                s = v0 == edge.A ? t : 1f - t;
                entryPoint = PointOnEdge(v0, v1, s).Vertex;
            }
            var oppositePoint = PointOnEdge(v3, v2, s).Vertex;
            newEdges.Add(NormalizeEdge(entryPoint, oppositePoint));
            mesh.Faces[stripFace.FaceIndex] =
                new[] { v0, entryPoint, oppositePoint, v3 };
            mesh.Faces.Add(new[] { entryPoint, v1, v2, oppositePoint });
        }

        foreach (var group in insertions.GroupBy(x => x.FaceIndex))
        {
            var face = mesh.Faces[group.Key].ToList();
            foreach (var item in group)
            {
                for (var i = 0; i < face.Count; i++)
                {
                    var j = (i + 1) % face.Count;
                    if (NormalizeEdge(face[i], face[j]) != item.Edge) continue;
                    face.Insert(i + 1, item.Vertex);
                    break;
                }
            }
            mesh.Faces[group.Key] = face.ToArray();
        }
        return newEdges;
    }

    /// <summary>
    /// Offsets an edge: inserts a new edge on both sides of
    /// <paramref name="edge"/> itself (the clicked edge is the center),
    /// at <paramref name="amount"/> (0..0.5) of each adjacent quad's
    /// width. Returns the new edges.
    /// </summary>
    public static List<(int A, int B)> OffsetEdgeLoop(MeshObject mesh,
        (int A, int B) edge, float amount = 0.2f) =>
        OffsetEdges(mesh, new[] { edge }, amount);

    /// <summary>
    /// Offsets several edges at once with the same amount (linked):
    /// each selected edge is the center of a symmetric pair of new
    /// edges in its adjacent faces. All cuts are computed from the
    /// original geometry and applied simultaneously, so adjacent
    /// selected edges work too. Returns the new edges.
    /// </summary>
    public static List<(int A, int B)> OffsetEdges(MeshObject mesh,
        IReadOnlyCollection<(int A, int B)> edges, float amount = 0.2f)
    {
        var t = Math.Clamp(amount, 0.01f, 0.49f);
        var selected = edges.Select(e => NormalizeEdge(e.A, e.B))
            .ToHashSet();
        var created = new List<(int A, int B)>();
        var originalFaces = mesh.Faces.ToList();

        // Boundary points on polygon edges, shared between faces.
        var pointCache = new Dictionary<(int, int, float), int>();
        int PointOnEdge(int from, int to)
        {
            var key = from < to ? (from, to, t) : (to, from, 1f - t);
            if (pointCache.TryGetValue(key, out var existing))
                return existing;
            var index = mesh.Vertices.Count;
            mesh.Vertices.Add(mesh.Vertices[from] +
                (mesh.Vertices[to] - mesh.Vertices[from]) * t);
            if (mesh.Uvs.Count > Math.Max(from, to))
                mesh.Uvs.Add(mesh.Uvs[from] +
                    (mesh.Uvs[to] - mesh.Uvs[from]) * t);
            pointCache[key] = index;
            return index;
        }

        // Cut segment per selected edge per adjacent original face:
        // endpoints lie on the edges next to the selected edge.
        var cutsByFace = new Dictionary<int, List<(int P, int Q)>>();
        var allBoundaryPoints =
            new List<(int From, int To, int Point, float T)>();
        for (var fi = 0; fi < originalFaces.Count; fi++)
        {
            var face = originalFaces[fi];
            if (face.Length < 4) continue;
            var n = face.Length;
            for (var i = 0; i < n; i++)
            {
                if (!selected.Contains(NormalizeEdge(face[i],
                        face[(i + 1) % n])))
                    continue;
                var v0 = face[i];
                var v1 = face[(i + 1) % n];
                var prev = face[(i - 1 + n) % n];
                var next = face[(i + 2) % n];
                var p = PointOnEdge(v0, prev);
                var q = PointOnEdge(v1, next);
                if (!cutsByFace.TryGetValue(fi, out var cuts))
                    cutsByFace[fi] = cuts = new List<(int, int)>();
                cuts.Add((p, q));
                if (!allBoundaryPoints.Contains((v0, prev, p, t)))
                    allBoundaryPoints.Add((v0, prev, p, t));
                if (!allBoundaryPoints.Contains((v1, next, q, t)))
                    allBoundaryPoints.Add((v1, next, q, t));
            }
        }
        if (cutsByFace.Count == 0) return created;

        // Subdivide each cut face; insert boundary points into
        // neighboring faces that are not subdivided.
        var insertions = new Dictionary<int,
            List<(int From, int To, int Point, float T)>>();
        {
            foreach (var bp in allBoundaryPoints)
            {
                var side = NormalizeEdge(bp.From, bp.To);
                for (var i = 0; i < originalFaces.Count; i++)
                {
                    if (cutsByFace.ContainsKey(i)) continue;
                    if (!FaceHasEdge(originalFaces[i], side)) continue;
                    if (!insertions.TryGetValue(i, out var list))
                        insertions[i] = list =
                            new List<(int, int, int, float)>();
                    if (!list.Contains(bp)) list.Add(bp);
                }
            }
        }

        foreach (var (fi, cuts) in cutsByFace)
        {
            var faceEdges = Enumerable.Range(0, originalFaces[fi].Length)
                .Select(i => NormalizeEdge(originalFaces[fi][i],
                    originalFaces[fi][(i + 1) % originalFaces[fi].Length]))
                .ToHashSet();
            var (pieces, cutSegments) = SubdivideFace(mesh,
                originalFaces[fi],
                allBoundaryPoints.Where(bp => faceEdges.Contains(
                    NormalizeEdge(bp.From, bp.To))).ToList(), cuts);
            // Generated edges end at intersection vertices: report the
            // actual split segments, not the full crossing cuts.
            created.AddRange(cutSegments);
            if (pieces.Count == 0) continue;
            mesh.Faces[fi] = pieces[0];
            for (var i = 1; i < pieces.Count; i++)
                mesh.Faces.Add(pieces[i]);
        }

        foreach (var (fi, bps) in insertions)
        {
            var face = mesh.Faces[fi].ToList();
            foreach (var group in bps.GroupBy(
                         x => NormalizeEdge(x.From, x.To)))
            {
                var items = group.ToList();
                for (var i = 0; i < face.Count; i++)
                {
                    var j = (i + 1) % face.Count;
                    if (NormalizeEdge(face[i], face[j]) != group.Key)
                        continue;
                    var ordered = items
                        .OrderBy(x => face[i] == x.From ? x.T : 1f - x.T)
                        .Select(x => x.Point).ToList();
                    face.InsertRange(i + 1, ordered);
                    break;
                }
            }
            mesh.Faces[fi] = face.ToArray();
        }
        return created.Distinct().ToList();
    }

    /// <summary>
    /// Splits one polygon by cut segments whose endpoints lie on its
    /// boundary. Works in the face plane: builds the planar graph
    /// (boundary + cuts, split at intersections) and extracts the
    /// interior faces by half-edge traversal.
    /// </summary>
    private static (List<int[]> Pieces, List<(int A, int B)> CutSegments)
        SubdivideFace(MeshObject mesh, int[] face,
        List<(int From, int To, int Point, float T)> boundaryPoints,
        List<(int P, int Q)> cuts)
    {
        // Face plane basis.
        var origin = mesh.Vertices[face[0]];
        var normal = Vector3.Zero;
        for (var i = 0; i < face.Length; i++)
        {
            var a = mesh.Vertices[face[i]];
            var b = mesh.Vertices[face[(i + 1) % face.Length]];
            normal += Vector3.Cross(a, b);
        }
        if (normal.LengthSquared() < 1e-12f)
            return (new List<int[]>(), new List<(int, int)>());
        normal = Vector3.Normalize(normal);
        var axisU = Vector3.Normalize(
            mesh.Vertices[face[1]] - origin);
        var axisV = Vector3.Cross(normal, axisU);
        Vector2 To2D(Vector3 p)
        {
            var d = p - origin;
            return new Vector2(Vector3.Dot(d, axisU),
                Vector3.Dot(d, axisV));
        }

        // Boundary cycle with inserted points in order.
        var boundary = new List<int>();
        var n = face.Length;
        for (var i = 0; i < n; i++)
        {
            boundary.Add(face[i]);
            var from = face[i];
            var to = face[(i + 1) % n];
            var onEdge = boundaryPoints
                .Where(bp => NormalizeEdge(bp.From, bp.To) ==
                             NormalizeEdge(from, to))
                .OrderBy(bp => bp.From == from ? bp.T : 1f - bp.T)
                .Select(bp => bp.Point)
                .Distinct();
            boundary.AddRange(onEdge);
        }

        var pos2D = new Dictionary<int, Vector2>();
        foreach (var v in boundary.Concat(cuts.SelectMany(c =>
                     new[] { c.P, c.Q })))
            pos2D[v] = To2D(mesh.Vertices[v]);

        // Segments: boundary cycle + cuts, split at cut intersections.
        var segments = new List<(int A, int B)>();
        for (var i = 0; i < boundary.Count; i++)
            segments.Add((boundary[i],
                boundary[(i + 1) % boundary.Count]));
        var cutSegments = cuts.ToList();
        for (var i = 0; i < cutSegments.Count; i++)
        {
            for (var j = i + 1; j < cutSegments.Count; j++)
            {
                var (a, b) = cutSegments[i];
                var (c, d) = cutSegments[j];
                if (a == c || a == d || b == c || b == d) continue;
                if (!SegmentIntersection(pos2D[a], pos2D[b],
                        pos2D[c], pos2D[d], out var hit))
                    continue;
                var index = mesh.Vertices.Count;
                mesh.Vertices.Add(origin + axisU * hit.X + axisV * hit.Y);
                if (mesh.Uvs.Count > 0)
                    mesh.Uvs.Add(mesh.Uvs[a]);
                pos2D[index] = hit;
                cutSegments[i] = (a, index);
                cutSegments.Add((index, b));
                cutSegments[j] = (c, index);
                cutSegments.Add((index, d));
            }
        }
        segments.AddRange(cutSegments);

        // Half-edge traversal: keep the face on the left.
        var outgoing = new Dictionary<int, List<int>>();
        foreach (var (a, b) in segments)
        {
            if (!outgoing.TryGetValue(a, out var la))
                outgoing[a] = la = new List<int>();
            if (!la.Contains(b)) la.Add(b);
            if (!outgoing.TryGetValue(b, out var lb))
                outgoing[b] = lb = new List<int>();
            if (!lb.Contains(a)) lb.Add(a);
        }
        foreach (var (v, list) in outgoing)
            list.Sort((x, y) =>
                Math.Atan2(pos2D[x].Y - pos2D[v].Y,
                        pos2D[x].X - pos2D[v].X)
                    .CompareTo(Math.Atan2(pos2D[y].Y - pos2D[v].Y,
                        pos2D[y].X - pos2D[v].X)));

        var visited = new HashSet<(int, int)>();
        var pieces = new List<int[]>();
        foreach (var (a, b) in segments)
        {
            foreach (var start in new[] { (a, b), (b, a) })
            {
                if (!visited.Add(start)) continue;
                var cycle = new List<int>();
                var current = start;
                var guard = 0;
                while (guard++ < 1000)
                {
                    cycle.Add(current.Item1);
                    var outs = outgoing[current.Item2];
                    var backIndex = outs.IndexOf(current.Item1);
                    var nextVertex = outs[(backIndex - 1 + outs.Count)
                                          % outs.Count];
                    current = (current.Item2, nextVertex);
                    if (current == start) break;
                    visited.Add(current);
                }
                if (cycle.Count < 3) continue;
                var area = 0.0;
                for (var i = 0; i < cycle.Count; i++)
                {
                    var p = pos2D[cycle[i]];
                    var q = pos2D[cycle[(i + 1) % cycle.Count]];
                    area += p.X * q.Y - q.X * p.Y;
                }
                if (area > 1e-9) pieces.Add(cycle.ToArray());
            }
        }
        return (pieces, cutSegments
            .Select(c => NormalizeEdge(c.P, c.Q)).Distinct().ToList());
    }

    private static bool SegmentIntersection(Vector2 a, Vector2 b,
        Vector2 c, Vector2 d, out Vector2 hit)
    {
        hit = Vector2.Zero;
        var r = b - a;
        var s = d - c;
        var denom = r.X * s.Y - r.Y * s.X;
        if (Math.Abs(denom) < 1e-12f) return false;
        var qp = c - a;
        var t = (qp.X * s.Y - qp.Y * s.X) / denom;
        var u = (qp.X * r.Y - qp.Y * r.X) / denom;
        if (t <= 0.001f || t >= 0.999f || u <= 0.001f || u >= 0.999f)
            return false;
        hit = a + r * t;
        return true;
    }

    // ---------- loop selection (Blender Alt+click) ----------

    private static List<(int A, int B)> AllEdges(MeshObject mesh)
    {
        var edges = new HashSet<(int, int)>();
        foreach (var face in mesh.Faces)
            for (var i = 0; i < face.Length; i++)
                edges.Add(NormalizeEdge(face[i], face[(i + 1) % face.Length]));
        return edges.ToList();
    }

    /// <summary>
    /// Edge loop containing the edge: the chain continuing through
    /// shared faces, choosing the straightest continuation at each
    /// vertex. With <paramref name="ring"/>, the edge ring instead:
    /// parallel edges connected across quad faces.
    /// </summary>
    public static List<(int A, int B)> EdgeLoopSelect(MeshObject mesh,
        (int A, int B) edge, bool ring = false)
    {
        edge = NormalizeEdge(edge.A, edge.B);
        var result = new HashSet<(int, int)> { edge };
        if (ring)
        {
            var queue = new Queue<(int, int)>();
            queue.Enqueue(edge);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                foreach (var face in mesh.Faces)
                {
                    if (face.Length != 4) continue;
                    for (var i = 0; i < 4; i++)
                    {
                        if (NormalizeEdge(face[i], face[(i + 1) % 4]) !=
                            current)
                            continue;
                        var opposite = NormalizeEdge(face[(i + 2) % 4],
                            face[(i + 3) % 4]);
                        if (result.Add(opposite)) queue.Enqueue(opposite);
                    }
                }
            }
            return result.ToList();
        }

        // Blender-style topological edge loop: the chain of edges
        // connected end-to-end in a topologically straight line.
        // Walk along a strip of quad faces containing the edge:
        // cross to the neighboring face over the face edge at the
        // current vertex, and the next loop edge is that face's
        // other edge at the vertex. Stops at poles (vertices with
        // more than four edges), triangles, and boundaries.
        var startFace = -1;
        for (var i = 0; i < mesh.Faces.Count; i++)
        {
            if (mesh.Faces[i].Length == 4 &&
                FaceHasEdge(mesh.Faces[i], edge))
            {
                startFace = i;
                break;
            }
        }
        if (startFace < 0) return result.ToList();
        var allEdges = AllEdges(mesh);
        int Valence(int vertex) =>
            allEdges.Count(e => e.A == vertex || e.B == vertex);
        foreach (var startVertex in new[] { edge.A, edge.B })
        {
            var currentEdge = edge;
            var vertex = startVertex;
            var face = startFace;
            for (var guard = 0; guard < 10000; guard++)
            {
                if (Valence(vertex) > 4) break;
                var currentFace = mesh.Faces[face];
                if (currentFace.Length != 4) break;
                // Face edge at the vertex other than the loop edge.
                (int A, int B)? sideEdge = null;
                for (var i = 0; i < 4; i++)
                {
                    var candidate = NormalizeEdge(currentFace[i],
                        currentFace[(i + 1) % 4]);
                    if (candidate != currentEdge &&
                        (candidate.A == vertex || candidate.B == vertex))
                        sideEdge = candidate;
                }
                if (sideEdge is not { } shared) break;
                var neighbor = -1;
                for (var i = 0; i < mesh.Faces.Count; i++)
                {
                    if (i != face && mesh.Faces[i].Length == 4 &&
                        FaceHasEdge(mesh.Faces[i], shared))
                    {
                        neighbor = i;
                        break;
                    }
                }
                if (neighbor < 0) break;
                var neighborFace = mesh.Faces[neighbor];
                (int A, int B)? nextEdge = null;
                for (var i = 0; i < 4; i++)
                {
                    var candidate = NormalizeEdge(neighborFace[i],
                        neighborFace[(i + 1) % 4]);
                    if (candidate != shared &&
                        (candidate.A == vertex || candidate.B == vertex))
                        nextEdge = candidate;
                }
                if (nextEdge is not { } next) break;
                if (!result.Add(next)) break;
                vertex = next.A == vertex ? next.B : next.A;
                currentEdge = next;
                face = neighbor;
            }
        }
        return result.ToList();
    }

    /// <summary>
    /// Face loop strip starting at the face, crossing the face edge
    /// at <paramref name="edgeIndex"/> (and the opposite edge of
    /// each quad) in both directions.
    /// </summary>
    public static List<int> FaceLoopSelect(MeshObject mesh, int faceIndex,
        int edgeIndex)
    {
        var result = new HashSet<int> { faceIndex };
        if (faceIndex < 0 || faceIndex >= mesh.Faces.Count)
            return result.ToList();
        int NeighborAcross(int face, (int A, int B) edge)
        {
            for (var i = 0; i < mesh.Faces.Count; i++)
            {
                if (i == face) continue;
                if (FaceHasEdge(mesh.Faces[i], edge)) return i;
            }
            return -1;
        }
        foreach (var direction in new[] { 0, 2 })
        {
            var face = faceIndex;
            var index = (edgeIndex + direction) % mesh.Faces[face].Length;
            for (var guard = 0; guard < 10000; guard++)
            {
                var current = mesh.Faces[face];
                if (current.Length != 4) break;
                var edge = NormalizeEdge(current[index],
                    current[(index + 1) % 4]);
                var neighbor = NeighborAcross(face, edge);
                if (neighbor < 0 || !result.Add(neighbor)) break;
                var neighborFace = mesh.Faces[neighbor];
                if (neighborFace.Length != 4) break;
                var sharedIndex = -1;
                for (var i = 0; i < 4; i++)
                {
                    if (NormalizeEdge(neighborFace[i],
                            neighborFace[(i + 1) % 4]) == edge)
                        sharedIndex = i;
                }
                if (sharedIndex < 0) break;
                face = neighbor;
                index = (sharedIndex + 2) % 4;
            }
        }
        return result.ToList();
    }

    /// <summary>
    /// Vertex loop through the vertex: straightest continuation in
    /// both directions. With <paramref name="alternate"/>, the
    /// next-straightest initial direction pair is used instead.
    /// </summary>
    public static List<int> VertexLoopSelect(MeshObject mesh, int vertex,
        bool alternate = false)
    {
        var result = new HashSet<int> { vertex };
        var allEdges = AllEdges(mesh);
        List<int> Neighbors(int v) => allEdges
            .Where(e => e.A == v || e.B == v)
            .Select(e => e.A == v ? e.B : e.A).ToList();
        Vector3 Direction(int from, int to)
        {
            var d = mesh.Vertices[to] - mesh.Vertices[from];
            return d.LengthSquared() < 1e-12f
                ? Vector3.Zero : Vector3.Normalize(d);
        }
        var neighbors = Neighbors(vertex);
        if (neighbors.Count == 0) return result.ToList();
        var pairs = new List<(float Dot, int First, int Second)>();
        for (var i = 0; i < neighbors.Count; i++)
            for (var j = i + 1; j < neighbors.Count; j++)
                pairs.Add((Vector3.Dot(Direction(vertex, neighbors[i]),
                    Direction(vertex, neighbors[j])),
                    neighbors[i], neighbors[j]));
        pairs.Sort((a, b) => a.Dot.CompareTo(b.Dot));
        var starts = new List<int>();
        if (pairs.Count > 0)
        {
            var pair = pairs[alternate && pairs.Count > 1 ? 1 : 0];
            starts.Add(pair.First);
            starts.Add(pair.Second);
        }
        else
        {
            starts.Add(neighbors[0]);
        }
        foreach (var start in starts)
        {
            var previous = vertex;
            var current = start;
            for (var guard = 0; guard < 10000; guard++)
            {
                if (!result.Add(current)) break;
                var direction = Direction(previous, current);
                int? best = null;
                var bestDot = -2f;
                foreach (var next in Neighbors(current))
                {
                    if (next == previous) continue;
                    var dot = Vector3.Dot(direction,
                        Direction(current, next));
                    if (dot > bestDot)
                    {
                        bestDot = dot;
                        best = next;
                    }
                }
                // Stop at boundaries instead of turning along them.
                if (best is not { } nextVertex || bestDot < 0.5f) break;
                previous = current;
                current = nextVertex;
            }
        }
        return result.ToList();
    }

    /// <summary>
    /// Blender-style face fill (Make Face): creates a face from the
    /// selected edges when they form a cycle, otherwise from the
    /// selected vertices ordered around their centroid. Returns
    /// the new face index, or -1 when no face could be created
    /// (fewer than three vertices, or the face already exists).
    /// Winding matches adjacent faces sharing an edge when
    /// possible, otherwise faces upward.
    /// </summary>
    public static int MakeFace(MeshObject mesh,
        IReadOnlyCollection<int> selectedVertices,
        IReadOnlyCollection<(int A, int B)> selectedEdges)
    {
        List<int>? cycle = null;
        if (selectedEdges.Count >= 3)
        {
            var adjacency = new Dictionary<int, List<int>>();
            foreach (var (a, b) in selectedEdges)
            {
                if (!adjacency.TryGetValue(a, out var listA))
                    adjacency[a] = listA = new List<int>();
                if (!adjacency.TryGetValue(b, out var listB))
                    adjacency[b] = listB = new List<int>();
                listA.Add(b);
                listB.Add(a);
            }
            if (adjacency.Values.All(list => list.Count == 2))
            {
                cycle = new List<int>();
                var start = adjacency.Keys.First();
                var previous = -1;
                var current = start;
                for (var guard = 0; guard <= adjacency.Count; guard++)
                {
                    cycle.Add(current);
                    var next = adjacency[current]
                        .FirstOrDefault(v => v != previous, -1);
                    if (next < 0) break;
                    previous = current;
                    current = next;
                    if (current == start) break;
                }
                if (cycle.Count != adjacency.Count) cycle = null;
            }
        }
        if (cycle == null)
        {
            var vertices = selectedVertices
                .Where(v => v >= 0 && v < mesh.Vertices.Count)
                .Distinct().ToList();
            if (vertices.Count < 3) return -1;
            var centroid = Vector3.Zero;
            foreach (var v in vertices) centroid += mesh.Vertices[v];
            centroid /= vertices.Count;
            // Best-fit plane basis from the two most spread axes.
            var axisU = Vector3.Zero;
            var bestSpread = -1f;
            foreach (var v in vertices)
            {
                var offset = mesh.Vertices[v] - centroid;
                if (offset.LengthSquared() > bestSpread)
                {
                    bestSpread = offset.LengthSquared();
                    axisU = offset;
                }
            }
            if (axisU.LengthSquared() < 1e-12f) return -1;
            axisU = Vector3.Normalize(axisU);
            var normal = Vector3.Zero;
            var bestCross = -1f;
            foreach (var v in vertices)
            {
                var cross = Vector3.Cross(axisU,
                    mesh.Vertices[v] - centroid);
                if (cross.LengthSquared() > bestCross)
                {
                    bestCross = cross.LengthSquared();
                    normal = cross;
                }
            }
            if (normal.LengthSquared() < 1e-12f) return -1;
            normal = Vector3.Normalize(normal);
            var axisV = Vector3.Cross(normal, axisU);
            cycle = vertices
                .OrderBy(v =>
                {
                    var offset = mesh.Vertices[v] - centroid;
                    return MathF.Atan2(Vector3.Dot(offset, axisV),
                        Vector3.Dot(offset, axisU));
                })
                .ToList();
        }
        if (cycle.Count < 3) return -1;
        var cycleSet = cycle.ToHashSet();
        foreach (var face in mesh.Faces)
        {
            if (face.Length == cycle.Count &&
                face.All(cycleSet.Contains))
                return -1;
        }
        // Orient: match an adjacent face sharing an edge (shared
        // edge must run in opposite directions), else face upward.
        var flip = false;
        var oriented = false;
        for (var i = 0; i < cycle.Count && !oriented; i++)
        {
            var a = cycle[i];
            var b = cycle[(i + 1) % cycle.Count];
            foreach (var face in mesh.Faces)
            {
                for (var j = 0; j < face.Length; j++)
                {
                    var fa = face[j];
                    var fb = face[(j + 1) % face.Length];
                    if (fa == a && fb == b)
                    {
                        flip = true;
                        oriented = true;
                    }
                    else if (fa == b && fb == a)
                    {
                        flip = false;
                        oriented = true;
                    }
                }
                if (oriented) break;
            }
        }
        if (!oriented)
        {
            var newell = Vector3.Zero;
            for (var i = 0; i < cycle.Count; i++)
            {
                var p = mesh.Vertices[cycle[i]];
                var q = mesh.Vertices[cycle[(i + 1) % cycle.Count]];
                newell += Vector3.Cross(p, q);
            }
            flip = newell.Y < 0;
        }
        if (flip) cycle.Reverse();
        mesh.Faces.Add(cycle.ToArray());
        return mesh.Faces.Count - 1;
    }

    /// <summary>
    /// Blender-style knife cut: splits faces along a polyline whose
    /// points lie on the mesh surface (local coordinates). Each
    /// polyline segment is clipped against every face it crosses;
    /// boundary crossings are shared between neighboring faces so
    /// the mesh stays manifold. Returns the new cut edges.
    /// </summary>
    public static List<(int A, int B)> KnifeCut(MeshObject mesh,
        IReadOnlyList<Vector3> points)
    {
        var created = new List<(int A, int B)>();
        if (points.Count < 2) return created;
        var originalFaces = mesh.Faces.ToList();

        // Vertices shared by quantized position (a crossing on a
        // shared edge is found from both adjacent faces).
        var pointCache = new Dictionary<(long, long, long), int>();
        foreach (var (index, vertex) in mesh.Vertices.Select(
                     (v, i) => (i, v)))
            pointCache.TryAdd(Quantize(vertex), index);
        int VertexAt(Vector3 position)
        {
            var key = Quantize(position);
            if (pointCache.TryGetValue(key, out var existing))
                return existing;
            var index = mesh.Vertices.Count;
            mesh.Vertices.Add(position);
            if (mesh.Uvs.Count > 0) mesh.Uvs.Add(Vector2.Zero);
            pointCache[key] = index;
            return index;
        }
        static (long, long, long) Quantize(Vector3 p) => (
            (long)Math.Round(p.X * 100000),
            (long)Math.Round(p.Y * 100000),
            (long)Math.Round(p.Z * 100000));

        var cutsByFace = new Dictionary<int, List<(int P, int Q)>>();
        var allBoundaryPoints =
            new List<(int From, int To, int Point, float T)>();

        for (var fi = 0; fi < originalFaces.Count; fi++)
        {
            var face = originalFaces[fi];
            if (face.Length < 3) continue;
            var origin = mesh.Vertices[face[0]];
            var normal = Vector3.Zero;
            for (var i = 0; i < face.Length; i++)
                normal += Vector3.Cross(mesh.Vertices[face[i]],
                    mesh.Vertices[face[(i + 1) % face.Length]]);
            if (normal.LengthSquared() < 1e-12f) continue;
            normal = Vector3.Normalize(normal);
            var axisU = Vector3.Normalize(mesh.Vertices[face[1]] - origin);
            var axisV = Vector3.Cross(normal, axisU);
            Vector2 To2D(Vector3 p)
            {
                var d = p - origin;
                return new Vector2(Vector3.Dot(d, axisU),
                    Vector3.Dot(d, axisV));
            }
            Vector3 To3D(Vector2 p) => origin + axisU * p.X + axisV * p.Y;
            var polygon = face.Select(v => To2D(mesh.Vertices[v])).ToList();

            bool Inside(Vector2 p)
            {
                // Boundary counts as inside.
                for (var i = 0; i < polygon.Count; i++)
                {
                    var a = polygon[i];
                    var b = polygon[(i + 1) % polygon.Count];
                    var ab = b - a;
                    var t = ab.LengthSquared() < 1e-12f ? 0
                        : Math.Clamp(Vector2.Dot(p - a, ab) /
                                     ab.LengthSquared(), 0f, 1f);
                    if (Vector2.Distance(p, a + ab * t) < 1e-5f)
                        return true;
                }
                var inside = false;
                for (var i = 0; i < polygon.Count; i++)
                {
                    var a = polygon[i];
                    var b = polygon[(i + 1) % polygon.Count];
                    if ((a.Y > p.Y) != (b.Y > p.Y) &&
                        p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X)
                        inside = !inside;
                }
                return inside;
            }

            void RegisterBoundary(int vertex, Vector2 p2)
            {
                for (var i = 0; i < face.Length; i++)
                {
                    var from = face[i];
                    var to = face[(i + 1) % face.Length];
                    if (vertex == from || vertex == to) continue;
                    var a = polygon[i];
                    var b = polygon[(i + 1) % polygon.Count];
                    var ab = b - a;
                    if (ab.LengthSquared() < 1e-12f) continue;
                    var t = Vector2.Dot(p2 - a, ab) / ab.LengthSquared();
                    if (t <= 0.001f || t >= 0.999f) continue;
                    if (Vector2.Distance(p2, a + ab * t) > 1e-5f) continue;
                    var entry = (from, to, vertex, t);
                    if (!allBoundaryPoints.Contains(entry))
                        allBoundaryPoints.Add(entry);
                }
            }

            for (var s = 0; s + 1 < points.Count; s++)
            {
                // Project the segment onto the face plane; skip when
                // it floats far from the plane at both ends on the
                // same side (it cannot cross this face).
                var d0 = Vector3.Dot(points[s] - origin, normal);
                var d1 = Vector3.Dot(points[s + 1] - origin, normal);
                if (Math.Abs(d0) > 1e-4f && Math.Abs(d1) > 1e-4f &&
                    Math.Sign(d0) == Math.Sign(d1))
                    continue;
                var a2 = To2D(points[s] - normal * d0);
                var b2 = To2D(points[s + 1] - normal * d1);
                if (Vector2.Distance(a2, b2) < 1e-7f) continue;

                // Parameters where the segment crosses polygon edges.
                var parameters = new List<float> { 0f, 1f };
                for (var i = 0; i < polygon.Count; i++)
                {
                    var c = polygon[i];
                    var d = polygon[(i + 1) % polygon.Count];
                    var r = b2 - a2;
                    var edge = d - c;
                    var denom = r.X * edge.Y - r.Y * edge.X;
                    if (Math.Abs(denom) < 1e-12f) continue;
                    var qp = c - a2;
                    var t = (qp.X * edge.Y - qp.Y * edge.X) / denom;
                    var u = (qp.X * r.Y - qp.Y * r.X) / denom;
                    if (t > 0.0001f && t < 0.9999f &&
                        u >= -0.0001f && u <= 1.0001f)
                        parameters.Add(t);
                }
                parameters.Sort();
                for (var k = 0; k + 1 < parameters.Count; k++)
                {
                    var t0 = parameters[k];
                    var t1 = parameters[k + 1];
                    if (t1 - t0 < 1e-6f) continue;
                    var mid = a2 + (b2 - a2) * ((t0 + t1) / 2f);
                    if (!Inside(mid)) continue;
                    var p2 = a2 + (b2 - a2) * t0;
                    var q2 = a2 + (b2 - a2) * t1;
                    // Skip cuts lying along a face boundary edge
                    // (projection of a segment on a neighboring face).
                    var alongBoundary = false;
                    for (var i = 0; i < polygon.Count; i++)
                    {
                        var ea = polygon[i];
                        var eb = polygon[(i + 1) % polygon.Count];
                        var edge = eb - ea;
                        if (edge.LengthSquared() < 1e-12f) continue;
                        float DistToEdge(Vector2 pt)
                        {
                            var t = Math.Clamp(
                                Vector2.Dot(pt - ea, edge) /
                                edge.LengthSquared(), 0f, 1f);
                            return Vector2.Distance(pt, ea + edge * t);
                        }
                        if (DistToEdge(p2) < 1e-5f &&
                            DistToEdge(q2) < 1e-5f)
                        {
                            alongBoundary = true;
                            break;
                        }
                    }
                    if (alongBoundary) continue;
                    var p = VertexAt(To3D(p2));
                    var q = VertexAt(To3D(q2));
                    if (p == q) continue;
                    RegisterBoundary(p, p2);
                    RegisterBoundary(q, q2);
                    if (!cutsByFace.TryGetValue(fi, out var cuts))
                        cutsByFace[fi] = cuts = new List<(int, int)>();
                    var cut = NormalizeEdge(p, q);
                    if (!cuts.Contains(cut)) cuts.Add(cut);
                }
            }
        }
        if (cutsByFace.Count == 0) return created;

        var insertions = new Dictionary<int,
            List<(int From, int To, int Point, float T)>>();
        foreach (var bp in allBoundaryPoints)
        {
            var side = NormalizeEdge(bp.From, bp.To);
            for (var i = 0; i < originalFaces.Count; i++)
            {
                if (cutsByFace.ContainsKey(i)) continue;
                if (!FaceHasEdge(originalFaces[i], side)) continue;
                if (!insertions.TryGetValue(i, out var list))
                    insertions[i] = list =
                        new List<(int, int, int, float)>();
                if (!list.Contains(bp)) list.Add(bp);
            }
        }

        foreach (var (fi, cuts) in cutsByFace)
        {
            var faceEdges = Enumerable.Range(0, originalFaces[fi].Length)
                .Select(i => NormalizeEdge(originalFaces[fi][i],
                    originalFaces[fi][(i + 1) % originalFaces[fi].Length]))
                .ToHashSet();
            var (pieces, cutSegments) = SubdivideFace(mesh,
                originalFaces[fi],
                allBoundaryPoints.Where(bp => faceEdges.Contains(
                    NormalizeEdge(bp.From, bp.To))).ToList(), cuts);
            created.AddRange(cutSegments);
            if (pieces.Count == 0) continue;
            mesh.Faces[fi] = pieces[0];
            for (var i = 1; i < pieces.Count; i++)
                mesh.Faces.Add(pieces[i]);
        }

        foreach (var (fi, bps) in insertions)
        {
            var face = mesh.Faces[fi].ToList();
            foreach (var group in bps.GroupBy(
                         x => NormalizeEdge(x.From, x.To)))
            {
                var items = group.ToList();
                for (var i = 0; i < face.Count; i++)
                {
                    var j = (i + 1) % face.Count;
                    if (NormalizeEdge(face[i], face[j]) != group.Key)
                        continue;
                    var ordered = items
                        .OrderBy(x => face[i] == x.From ? x.T : 1f - x.T)
                        .Select(x => x.Point).ToList();
                    face.InsertRange(i + 1, ordered);
                    break;
                }
            }
            mesh.Faces[fi] = face.ToArray();
        }
        return created.Distinct().ToList();
    }

    /// <summary>
    /// Bevels selected edges: offset cuts on both sides, the strip
    /// next to each edge is replaced by <paramref name="segments"/>
    /// rows across the corner. <paramref name="width"/> is in local
    /// units; <paramref name="profile"/> 0 = flat chamfer,
    /// 1 = round arc. Returns the new bevel edges.
    /// </summary>
    public static List<(int A, int B)> BevelEdges(MeshObject mesh,
        IReadOnlyCollection<(int A, int B)> edges, float width = 0.05f,
        int segments = 2, float profile = 0.5f)
    {
        // One edge at a time: each bevel re-derives its strips from
        // the current geometry, so adjacent/ring selections work.
        var created = new List<(int A, int B)>();
        foreach (var edge in edges)
            created.AddRange(BevelSingleEdge(mesh, edge, width,
                segments, profile));
        // Corner integration can orphan original endpoint vertices;
        // remove vertices no face uses and remap the result.
        var remap = PruneUnusedVertices(mesh);
        return created
            .Where(e => remap.ContainsKey(e.A) && remap.ContainsKey(e.B))
            .Select(e => NormalizeEdge(remap[e.A], remap[e.B]))
            .Distinct().ToList();
    }

    /// <summary>
    /// Point across a bevel at parameter s: profile 0 = flat,
    /// 1 = arc bulging away from the original edge (inverted).
    /// </summary>
    private static Vector3 BevelProfilePoint(Vector3 pa, Vector3 pb,
        Vector3 center, float s, float profile)
    {
        var flat = pa + (pb - pa) * s;
        var ra = pa - center;
        var rb = pb - center;
        var dir = ra + (rb - ra) * s;
        if (dir.LengthSquared() < 1e-12f) return flat;
        var round = center + Vector3.Normalize(dir) *
            (ra.Length() + (rb.Length() - ra.Length()) * s);
        return flat - (round - flat) * profile;
    }

    /// <summary>
    /// Preview segments for a bevel: one line per segment row plus
    /// the profile lines at both ends, reflecting segments/profile.
    /// </summary>
    public static List<(Vector3 A, Vector3 B)> BevelPreview(
        MeshObject mesh, IReadOnlyCollection<(int A, int B)> edges,
        float width, int segments = 2, float profile = 0.5f)
    {
        segments = Math.Clamp(segments, 1, 16);
        var selected = edges.Select(e => NormalizeEdge(e.A, e.B))
            .ToHashSet();
        var fractions = new List<float>();
        foreach (var face in mesh.Faces)
        {
            var n = face.Length;
            for (var i = 0; i < n; i++)
            {
                if (!selected.Contains(NormalizeEdge(face[i],
                        face[(i + 1) % n])))
                    continue;
                var v0 = mesh.Vertices[face[i]];
                var v1 = mesh.Vertices[face[(i + 1) % n]];
                var prev = mesh.Vertices[face[(i - 1 + n) % n]];
                var next = mesh.Vertices[face[(i + 2) % n]];
                var faceWidth = ((prev - v0).Length() +
                                 (next - v1).Length()) / 2f;
                if (faceWidth > 1e-6f) fractions.Add(width / faceWidth);
            }
        }
        var result = new List<(Vector3, Vector3)>();
        if (fractions.Count == 0) return result;
        var t = Math.Clamp(fractions.Average(), 0.01f, 0.49f);
        foreach (var edge in selected)
        {
            var sides = EdgeOffsetPreview(mesh, edge, t);
            if (sides.Count != 2) continue;
            var a0 = mesh.Vertices[edge.A];
            var a1 = mesh.Vertices[edge.B];
            (Vector3 Near, Vector3 Far) Orient((Vector3 A, Vector3 B) seg) =>
                (seg.A - a0).LengthSquared() <=
                (seg.B - a0).LengthSquared()
                    ? (seg.A, seg.B) : (seg.B, seg.A);
            var sideA = Orient(sides[0]);
            var sideB = Orient(sides[1]);
            var nearPoints = new List<Vector3>();
            var farPoints = new List<Vector3>();
            for (var i = 0; i <= segments; i++)
            {
                var s = (float)i / segments;
                var near = BevelProfilePoint(sideA.Near, sideB.Near,
                    a0, s, profile);
                var far = BevelProfilePoint(sideA.Far, sideB.Far,
                    a1, s, profile);
                nearPoints.Add(near);
                farPoints.Add(far);
                result.Add((near, far));
            }
            for (var i = 0; i < segments; i++)
            {
                result.Add((nearPoints[i], nearPoints[i + 1]));
                result.Add((farPoints[i], farPoints[i + 1]));
            }
        }
        return result;
    }

    /// <summary>Removes vertices no face references; returns old->new.</summary>
    private static Dictionary<int, int> PruneUnusedVertices(
        MeshObject mesh)
    {
        var used = mesh.Faces.SelectMany(f => f).ToHashSet();
        var remap = new Dictionary<int, int>();
        var vertices = new List<Vector3>();
        var uvs = new List<Vector2>();
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            if (!used.Contains(i)) continue;
            remap[i] = vertices.Count;
            vertices.Add(mesh.Vertices[i]);
            if (i < mesh.Uvs.Count) uvs.Add(mesh.Uvs[i]);
        }
        if (remap.Count == mesh.Vertices.Count) return remap;
        mesh.Vertices.Clear();
        mesh.Vertices.AddRange(vertices);
        if (mesh.Uvs.Count > 0)
        {
            mesh.Uvs.Clear();
            mesh.Uvs.AddRange(uvs);
        }
        for (var i = 0; i < mesh.Faces.Count; i++)
            mesh.Faces[i] = mesh.Faces[i].Select(v => remap[v]).ToArray();
        return remap;
    }

    private static List<(int A, int B)> BevelSingleEdge(MeshObject mesh,
        (int A, int B) singleEdge, float width, int segments,
        float profile)
    {
        var edges = new[] { singleEdge };
        var selected = edges.Select(e => NormalizeEdge(e.A, e.B))
            .ToHashSet();
        segments = Math.Clamp(segments, 1, 16);
        profile = Math.Clamp(profile, 0f, 1f);
        if (selected.Count == 0) return new List<(int, int)>();

        // Width -> offset fraction from adjacent face widths.
        var fractions = new List<float>();
        foreach (var face in mesh.Faces)
        {
            var n = face.Length;
            for (var i = 0; i < n; i++)
            {
                if (!selected.Contains(NormalizeEdge(face[i],
                        face[(i + 1) % n])))
                    continue;
                var v0 = mesh.Vertices[face[i]];
                var v1 = mesh.Vertices[face[(i + 1) % n]];
                var prev = mesh.Vertices[face[(i - 1 + n) % n]];
                var next = mesh.Vertices[face[(i + 2) % n]];
                var faceWidth = ((prev - v0).Length() +
                                 (next - v1).Length()) / 2f;
                if (faceWidth > 1e-6f) fractions.Add(width / faceWidth);
            }
        }
        if (fractions.Count == 0) return new List<(int, int)>();
        var t = Math.Clamp(fractions.Average(), 0.01f, 0.49f);

        var originalVertexCount = mesh.Vertices.Count;
        OffsetEdges(mesh, selected, t);

        var created = new List<(int A, int B)>();
        var jobs = new List<( (int A, int B) Edge, List<int[]> Strips,
            List<List<int>> Chains, List<float> Merged,
            List<List<int>> ChainPoints )>();
        foreach (var edge in selected)
        {
            var a0 = mesh.Vertices[edge.A];
            var a1 = mesh.Vertices[edge.B];
            var axis = a1 - a0;
            float ParamOf(Vector3 v) => axis.LengthSquared() < 1e-12f
                ? 0
                : Vector3.Dot(v - a0, axis) / axis.LengthSquared();
            bool OnSegment(int v)
            {
                var p = mesh.Vertices[v];
                var param = ParamOf(p);
                if (param < -1e-4f || param > 1.0001f) return false;
                return (p - (a0 + axis * Math.Clamp(param, 0f, 1f)))
                    .Length() < 1e-4f;
            }
            // Strip faces: a boundary edge lying on the selected edge
            // and centroid within the bevel width of it. (Adjacent
            // selected edges split the edge, so strip pieces may only
            // contain part of it.)
            var strips = mesh.Faces.Where(f =>
            {
                var hasSegmentEdge = false;
                for (var i = 0; i < f.Length; i++)
                    if (OnSegment(f[i]) &&
                        OnSegment(f[(i + 1) % f.Length]) &&
                        f[i] != f[(i + 1) % f.Length])
                        hasSegmentEdge = true;
                if (!hasSegmentEdge) return false;
                var centroid = f.Aggregate(Vector3.Zero,
                    (sum, v) => sum + mesh.Vertices[v]) / f.Length;
                var param = Math.Clamp(ParamOf(centroid), 0f, 1f);
                return (centroid - (a0 + axis * param)).Length() <
                       width * 1.6f + 1e-4f;
            }).ToList();
            if (strips.Count == 0) continue;

            // Group strip pieces by side of the edge; merge each
            // side's offset points into one chain ordered along it.
            var sideChains = new List<List<int>>();
            var sideDirs = new List<Vector3>();
            foreach (var strip in strips)
            {
                var centroid = strip.Aggregate(Vector3.Zero,
                    (sum, v) => sum + mesh.Vertices[v]) / strip.Length;
                var dir = centroid - (a0 + axis *
                    Math.Clamp(ParamOf(centroid), 0f, 1f));
                var side = sideDirs.FindIndex(d =>
                    Vector3.Dot(d, dir) > 0);
                if (side < 0)
                {
                    sideDirs.Add(dir);
                    sideChains.Add(new List<int>());
                    side = sideChains.Count - 1;
                }
                foreach (var v in strip)
                    if (!OnSegment(v) &&
                        !sideChains[side].Contains(v))
                        sideChains[side].Add(v);
            }
            if (sideChains.Count != 2) continue;
            var chains = sideChains.Select(chain => chain
                .OrderBy(v => ParamOf(mesh.Vertices[v])).ToList())
                .ToList();

            float Param(int v) => ParamOf(mesh.Vertices[v]);
            var parameters = chains.SelectMany(c => c.Select(Param))
                .Select(p => Math.Clamp(p, 0f, 1f))
                .OrderBy(p => p).ToList();
            var merged = new List<float>();
            foreach (var p in parameters)
                if (merged.Count == 0 || p - merged[^1] > 1e-4f)
                    merged.Add(p);
            if (merged.Count < 2) continue;
            var chainPoints = chains
                .Select(c => ResampleChain(mesh, c, merged, Param))
                .ToList();
            jobs.Add((edge, strips, chains, merged, chainPoints));
        }
        foreach (var job in jobs)
            foreach (var strip in job.Strips) mesh.Faces.Remove(strip);
        foreach (var (edge, _, _, merged, chainPoints) in jobs)
        {
            var a0 = mesh.Vertices[edge.A];
            var a1 = mesh.Vertices[edge.B];
            var axis = a1 - a0;
            var rows = new List<List<int>>();
            rows.Add(chainPoints[0]);
            for (var sIdx = 1; sIdx < segments; sIdx++)
            {
                var s = (float)sIdx / segments;
                var row = new List<int>();
                for (var i = 0; i < merged.Count; i++)
                {
                    var pa = mesh.Vertices[chainPoints[0][i]];
                    var pb = mesh.Vertices[chainPoints[1][i]];
                    var center = a0 + axis * merged[i];
                    var flat = pa + (pb - pa) * s;
                    var ra = pa - center;
                    var rb = pb - center;
                    var dir = ra + (rb - ra) * s;
                    var round = dir.LengthSquared() < 1e-12f ? flat
                        : center + Vector3.Normalize(dir) *
                          (ra.Length() + (rb.Length() - ra.Length()) * s);
                    var index = mesh.Vertices.Count;
                    mesh.Vertices.Add(BevelProfilePoint(pa, pb, center,
                        s, profile));
                    if (mesh.Uvs.Count > Math.Max(chainPoints[0][i],
                            chainPoints[1][i]))
                        mesh.Uvs.Add(mesh.Uvs[chainPoints[0][i]] +
                            (mesh.Uvs[chainPoints[1][i]] -
                             mesh.Uvs[chainPoints[0][i]]) * s);
                    row.Add(index);
                }
                rows.Add(row);
            }
            rows.Add(chainPoints[1]);

            for (var r = 0; r < rows.Count - 1; r++)
            {
                for (var i = 0; i < merged.Count - 1; i++)
                {
                    var quad = new[]
                    {
                        rows[r][i], rows[r][i + 1],
                        rows[r + 1][i + 1], rows[r + 1][i],
                    };
                    var mid = quad.Aggregate(Vector3.Zero,
                        (sum, v) => sum + mesh.Vertices[v]) / 4f;
                    var edgeMid = a0 + axis *
                        ((merged[i] + merged[i + 1]) / 2f);
                    var normal = Vector3.Cross(
                        mesh.Vertices[quad[1]] - mesh.Vertices[quad[0]],
                        mesh.Vertices[quad[3]] - mesh.Vertices[quad[0]]);
                    if (Vector3.Dot(normal, mid - edgeMid) < 0)
                        Array.Reverse(quad);
                    mesh.Faces.Add(quad);
                    for (var k = 0; k < 4; k++)
                        created.Add(NormalizeEdge(quad[k],
                            quad[(k + 1) % 4]));
                }
            }

            // Integrate bevel vertices into other faces that use the
            // changed endpoint vertices: faces around each endpoint
            // get the same profile vertices spliced into their
            // boundary so they connect to the bevel surface.
            foreach (var (endVertex, column) in new[]
                     { (edge.A, 0), (edge.B, merged.Count - 1) })
            {
                var profilePoints = rows.Select(row => row[column])
                    .ToList();
                var integrated = false;
                for (var fi = 0; fi < mesh.Faces.Count; fi++)
                {
                    var face = mesh.Faces[fi].ToList();
                    var at = face.IndexOf(endVertex);
                    if (at < 0 || face.Count < 3) continue;
                    // Skip bevel surface faces themselves.
                    if (profilePoints.Count(p => face.Contains(p)) >= 2 &&
                        face.All(v => v >= originalVertexCount ||
                                      v == endVertex))
                        continue;
                    var prev = face[(at - 1 + face.Count) % face.Count];
                    var next = face[(at + 1) % face.Count];
                    var prevInserted = prev >= originalVertexCount;
                    var nextInserted = next >= originalVertexCount;
                    if (prevInserted && nextInserted)
                    {
                        // Corner cut: replace the endpoint with the
                        // profile sequence from prev side to next side.
                        var sequence = profilePoints.ToList();
                        if ((mesh.Vertices[sequence[0]] -
                             mesh.Vertices[prev]).LengthSquared() >
                            (mesh.Vertices[sequence[^1]] -
                             mesh.Vertices[prev]).LengthSquared())
                            sequence.Reverse();
                        sequence = sequence
                            .Where(v => v != prev && v != next).ToList();
                        face.RemoveAt(at);
                        face.InsertRange(at, sequence);
                        mesh.Faces[fi] = face.ToArray();
                        integrated = true;
                    }
                    else if (prevInserted || nextInserted)
                    {
                        // Splice profile vertices between the endpoint
                        // and the inserted neighbor.
                        var neighbor = prevInserted ? prev : next;
                        var sequence = profilePoints
                            .Where(v => v != neighbor).ToList();
                        if ((mesh.Vertices[sequence[0]] -
                             mesh.Vertices[endVertex]).LengthSquared() >
                            (mesh.Vertices[sequence[^1]] -
                             mesh.Vertices[endVertex]).LengthSquared())
                            sequence.Reverse();
                        var insertAt = nextInserted ? at + 1 : at;
                        face.InsertRange(insertAt, sequence);
                        mesh.Faces[fi] = face.ToArray();
                        integrated = true;
                    }
                }
                if (integrated) continue;

                // Fallback end cap to the original endpoint.
                var cap = profilePoints.Append(endVertex).ToList();
                if (cap.Distinct().Count() < 3) continue;
                var centroid = cap.Aggregate(Vector3.Zero,
                    (sum, v) => sum + mesh.Vertices[v]) / cap.Count;
                var outward = centroid - (a0 + axis *
                    (endVertex == edge.A ? 0f : 1f));
                for (var i = 1; i < cap.Count - 1; i++)
                {
                    var tri = new[] { cap[0], cap[i], cap[i + 1] };
                    var normal = Vector3.Cross(
                        mesh.Vertices[tri[1]] - mesh.Vertices[tri[0]],
                        mesh.Vertices[tri[2]] - mesh.Vertices[tri[0]]);
                    if (Vector3.Dot(normal, outward) < 0)
                        Array.Reverse(tri);
                    mesh.Faces.Add(tri);
                }
            }
        }

        FillBoundaryLoops(mesh);
        return created.Distinct().ToList();
    }

    /// <summary>
    /// Boundary path of a strip face opposite the selected edge,
    /// ordered from the edge.A side to the edge.B side.
    /// </summary>
    private static List<int> OffsetChain(int[] face, (int A, int B) edge)
    {
        var n = face.Length;
        var start = -1;
        for (var i = 0; i < n; i++)
            if (NormalizeEdge(face[i], face[(i + 1) % n]) == edge)
                start = i;
        if (start < 0) return new List<int>();
        // Face order: ... prev, X, Y, next ... where {X,Y} = edge.
        // Chain runs from the vertex after Y around to before X.
        var chain = new List<int>();
        for (var i = 2; i < n; i++)
            chain.Add(face[(start + i) % n]);
        if (face[start] != edge.A) chain.Reverse();
        return chain;
    }

    private static List<int> ResampleChain(MeshObject mesh,
        List<int> chain, List<float> parameters, Func<int, float> param)
    {
        var result = new List<int>();
        foreach (var p in parameters)
        {
            var exact = chain.FirstOrDefault(v =>
                Math.Abs(param(v) - p) < 1e-4f, -1);
            if (exact >= 0)
            {
                result.Add(exact);
                continue;
            }
            var placed = -1;
            for (var i = 0; i < chain.Count - 1; i++)
            {
                var pa = param(chain[i]);
                var pb = param(chain[i + 1]);
                if (p < Math.Min(pa, pb) || p > Math.Max(pa, pb))
                    continue;
                var s = Math.Abs(pb - pa) < 1e-9f ? 0
                    : (p - pa) / (pb - pa);
                placed = mesh.Vertices.Count;
                mesh.Vertices.Add(mesh.Vertices[chain[i]] +
                    (mesh.Vertices[chain[i + 1]] -
                     mesh.Vertices[chain[i]]) * s);
                if (mesh.Uvs.Count > Math.Max(chain[i], chain[i + 1]))
                    mesh.Uvs.Add(mesh.Uvs[chain[i]] +
                        (mesh.Uvs[chain[i + 1]] - mesh.Uvs[chain[i]]) * s);
                InsertIntoFaces(mesh, chain[i], chain[i + 1], placed);
                break;
            }
            result.Add(placed >= 0 ? placed : chain[^1]);
        }
        return result;
    }

    private static void InsertIntoFaces(MeshObject mesh, int a, int b,
        int point)
    {
        var edge = NormalizeEdge(a, b);
        for (var fi = 0; fi < mesh.Faces.Count; fi++)
        {
            var face = mesh.Faces[fi].ToList();
            if (face.Contains(point)) continue;
            for (var i = 0; i < face.Count; i++)
            {
                var j = (i + 1) % face.Count;
                if (NormalizeEdge(face[i], face[j]) != edge) continue;
                face.Insert(i + 1, point);
                mesh.Faces[fi] = face.ToArray();
                break;
            }
        }
    }

    private static int NextBoundaryVertex(MeshObject mesh, int previous,
        int current, List<int> candidates)
    {
        // Vertex normal from incident faces; pick the outgoing edge
        // just clockwise from the reverse incoming direction.
        var normal = Vector3.Zero;
        foreach (var face in mesh.Faces)
        {
            if (!face.Contains(current)) continue;
            for (var i = 0; i < face.Length; i++)
                normal += Vector3.Cross(mesh.Vertices[face[i]],
                    mesh.Vertices[face[(i + 1) % face.Length]]);
        }
        if (normal.LengthSquared() < 1e-12f) return candidates[0];
        normal = Vector3.Normalize(normal);
        var reference = Math.Abs(normal.Y) < 0.9f
            ? Vector3.UnitY : Vector3.UnitX;
        var axisU = Vector3.Normalize(Vector3.Cross(normal, reference));
        var axisV = Vector3.Cross(normal, axisU);
        double Angle(int v)
        {
            var d = mesh.Vertices[v] - mesh.Vertices[current];
            return Math.Atan2(Vector3.Dot(d, axisV),
                Vector3.Dot(d, axisU));
        }
        var back = Angle(previous);
        return candidates
            .OrderBy(v =>
            {
                var delta = back - Angle(v);
                while (delta <= 0) delta += Math.PI * 2;
                return delta;
            })
            .First();
    }

    /// <summary>Fills remaining boundary loops (bevel end caps).</summary>
    private static void FillBoundaryLoops(MeshObject mesh)
    {
        var counts = new Dictionary<(int, int), int>();
        foreach (var face in mesh.Faces)
            for (var i = 0; i < face.Length; i++)
            {
                var e = NormalizeEdge(face[i],
                    face[(i + 1) % face.Length]);
                counts[e] = counts.GetValueOrDefault(e) + 1;
            }
        var boundary = new Dictionary<int, List<int>>();
        foreach (var face in mesh.Faces)
            for (var i = 0; i < face.Length; i++)
            {
                var a = face[i];
                var b = face[(i + 1) % face.Length];
                if (counts[NormalizeEdge(a, b)] != 1) continue;
                if (!boundary.TryGetValue(a, out var list))
                    boundary[a] = list = new List<int>();
                list.Add(b);
            }
        var used = new HashSet<(int, int)>();
        foreach (var (start, nexts) in boundary.ToList())
        {
            foreach (var next in nexts)
            {
                if (!used.Add((start, next))) continue;
                var loop = new List<int> { start };
                var previous = start;
                var current = next;
                var guard = 0;
                while (current != start && guard++ < 10000)
                {
                    loop.Add(current);
                    if (!boundary.TryGetValue(current, out var outs))
                        break;
                    var candidates = outs
                        .Where(o => !used.Contains((current, o)))
                        .ToList();
                    if (candidates.Count == 0) break;
                    var following = candidates.Count == 1
                        ? candidates[0]
                        : NextBoundaryVertex(mesh, previous, current,
                            candidates);
                    used.Add((current, following));
                    previous = current;
                    current = following;
                }
                if (current != start || loop.Count < 3) continue;
                loop.Reverse();
                if (loop.Count == 3)
                {
                    mesh.Faces.Add(loop.ToArray());
                }
                else
                {
                    var center = mesh.Vertices.Count;
                    mesh.Vertices.Add(loop.Aggregate(Vector3.Zero,
                        (sum, v) => sum + mesh.Vertices[v]) / loop.Count);
                    if (mesh.Uvs.Count > 0) mesh.Uvs.Add(mesh.Uvs[loop[0]]);
                    for (var i = 0; i < loop.Count; i++)
                        mesh.Faces.Add(new[]
                        {
                            loop[i], loop[(i + 1) % loop.Count], center,
                        });
                }
            }
        }
    }

    /// <summary>
    /// Connects selected vertices with new edges: any face containing two
    /// selected vertices that are not already joined by an edge of that
    /// face is split along the line between them, repeatedly, until no
    /// such pair remains. Returns the created edges.
    /// </summary>
    public static List<(int A, int B)> ConnectVertices(MeshObject mesh,
        IReadOnlyCollection<int> selected)
    {
        var created = new List<(int A, int B)>();
        var selectedSet = selected.ToHashSet();
        if (selectedSet.Count < 2) return created;

        var changed = true;
        while (changed)
        {
            changed = false;
            for (var faceIndex = 0; faceIndex < mesh.Faces.Count; faceIndex++)
            {
                var face = mesh.Faces[faceIndex];
                if (face.Length < 4) continue;
                var positions = new List<int>();
                for (var i = 0; i < face.Length; i++)
                {
                    if (selectedSet.Contains(face[i])) positions.Add(i);
                }
                if (positions.Count < 2) continue;

                // Find a non-adjacent selected pair in this face.
                var splitI = -1;
                var splitJ = -1;
                for (var a = 0; a < positions.Count && splitI < 0; a++)
                {
                    for (var b = a + 1; b < positions.Count; b++)
                    {
                        var i = positions[a];
                        var j = positions[b];
                        var adjacent = j == i + 1 ||
                            (i == 0 && j == face.Length - 1);
                        if (!adjacent)
                        {
                            splitI = i;
                            splitJ = j;
                            break;
                        }
                    }
                }
                if (splitI < 0) continue;

                var first = new List<int>();
                for (var i = splitI; i <= splitJ; i++) first.Add(face[i]);
                var second = new List<int>();
                for (var i = splitJ; i < face.Length; i++) second.Add(face[i]);
                for (var i = 0; i <= splitI; i++) second.Add(face[i]);
                mesh.Faces[faceIndex] = first.ToArray();
                mesh.Faces.Add(second.ToArray());
                created.Add(NormalizeEdge(face[splitI], face[splitJ]));
                changed = true;
                break;
            }
        }
        return created;
    }

    /// <summary>
    /// Preview segments (local space) for a loop inserted through
    /// <paramref name="edge"/> at <paramref name="fraction"/> along it,
    /// without modifying the mesh.
    /// </summary>
    public static List<(Vector3 A, Vector3 B)> EdgeLoopPreview(MeshObject mesh,
        (int A, int B) edge, float fraction)
    {
        var segments = new List<(Vector3, Vector3)>();
        var pointByEdge = new Dictionary<(int, int), float>();
        var t = Math.Clamp(fraction, 0.01f, 0.99f);
        foreach (var stripFace in CollectStrip(mesh, NormalizeEdge(edge.A, edge.B)))
        {
            var face = mesh.Faces[stripFace.FaceIndex];
            var start = -1;
            for (var i = 0; i < 4; i++)
            {
                if (NormalizeEdge(face[i], face[(i + 1) % 4]) == stripFace.Entry)
                {
                    start = i;
                    break;
                }
            }
            if (start < 0) continue;
            var v0 = face[start];
            var v1 = face[(start + 1) % 4];
            var v2 = face[(start + 2) % 4];
            var v3 = face[(start + 3) % 4];
            float s;
            var entryKey = stripFace.Entry;
            if (pointByEdge.TryGetValue(entryKey, out var known))
            {
                s = v0 < v1 ? known : 1f - known;
            }
            else
            {
                s = v0 == edge.A ? t : 1f - t;
                pointByEdge[entryKey] = v0 < v1 ? s : 1f - s;
            }
            var oppositeKey = stripFace.Opposite;
            if (!pointByEdge.ContainsKey(oppositeKey))
                pointByEdge[oppositeKey] = v3 < v2 ? s : 1f - s;
            var entryPoint = mesh.Vertices[v0] +
                (mesh.Vertices[v1] - mesh.Vertices[v0]) * s;
            var oppositePoint = mesh.Vertices[v3] +
                (mesh.Vertices[v2] - mesh.Vertices[v3]) * s;
            segments.Add((entryPoint, oppositePoint));
        }
        return segments;
    }

    /// <summary>
    /// Preview segments (local space) for offset loops on both sides of
    /// the loop through <paramref name="edge"/>, without modifying the mesh.
    /// </summary>
    public static List<(Vector3 A, Vector3 B)> EdgeOffsetPreview(MeshObject mesh,
        (int A, int B) edge, float amount)
    {
        var segments = new List<(Vector3, Vector3)>();
        var t = Math.Clamp(amount, 0.01f, 0.49f);
        var normalized = NormalizeEdge(edge.A, edge.B);
        foreach (var face in mesh.Faces)
        {
            if (face.Length < 4) continue;
            var start = -1;
            for (var i = 0; i < face.Length; i++)
                if (NormalizeEdge(face[i],
                        face[(i + 1) % face.Length]) == normalized)
                    start = i;
            if (start < 0) continue;
            var n = face.Length;
            var v0 = mesh.Vertices[face[start]];
            var v1 = mesh.Vertices[face[(start + 1) % n]];
            var next = mesh.Vertices[face[(start + 2) % n]];
            var prev = mesh.Vertices[face[(start - 1 + n) % n]];
            segments.Add((v0 + (prev - v0) * t, v1 + (next - v1) * t));
        }
        return segments;
    }

    /// <summary>
    /// Preview segments for several offset edges at once; where
    /// generated edges cross inside a face they are split at the
    /// intersection point, matching the confirmed result.
    /// </summary>
    public static List<(Vector3 A, Vector3 B)> EdgeOffsetPreviewMulti(
        MeshObject mesh, IReadOnlyCollection<(int A, int B)> edges,
        float amount)
    {
        var t = Math.Clamp(amount, 0.01f, 0.49f);
        var selected = edges.Select(e => NormalizeEdge(e.A, e.B))
            .ToHashSet();
        var result = new List<(Vector3, Vector3)>();
        foreach (var face in mesh.Faces)
        {
            if (face.Length < 4) continue;
            var n = face.Length;
            var segments = new List<(Vector3, Vector3)>();
            for (var i = 0; i < n; i++)
            {
                if (!selected.Contains(NormalizeEdge(face[i],
                        face[(i + 1) % n])))
                    continue;
                var v0 = mesh.Vertices[face[i]];
                var v1 = mesh.Vertices[face[(i + 1) % n]];
                var next = mesh.Vertices[face[(i + 2) % n]];
                var prev = mesh.Vertices[face[(i - 1 + n) % n]];
                segments.Add((v0 + (prev - v0) * t,
                    v1 + (next - v1) * t));
            }
            // Split crossing segments at their intersection.
            for (var i = 0; i < segments.Count; i++)
            {
                for (var j = i + 1; j < segments.Count; j++)
                {
                    var (a, b) = segments[i];
                    var (c, d) = segments[j];
                    if (!SegmentIntersection3D(a, b, c, d, out var hit))
                        continue;
                    segments[i] = (a, hit);
                    segments.Add((hit, b));
                    segments[j] = (c, hit);
                    segments.Add((hit, d));
                }
            }
            result.AddRange(segments);
        }
        return result;
    }

    private static bool SegmentIntersection3D(Vector3 a, Vector3 b,
        Vector3 c, Vector3 d, out Vector3 hit)
    {
        hit = Vector3.Zero;
        var r = b - a;
        var s = d - c;
        var normal = Vector3.Cross(r, s);
        if (normal.LengthSquared() < 1e-12f) return false;
        // Project onto the plane perpendicular to the dominant axis.
        var drop = Math.Abs(normal.X) >= Math.Abs(normal.Y) &&
                   Math.Abs(normal.X) >= Math.Abs(normal.Z) ? 0
            : Math.Abs(normal.Y) >= Math.Abs(normal.Z) ? 1 : 2;
        Vector2 P(Vector3 v) => drop switch
        {
            0 => new Vector2(v.Y, v.Z),
            1 => new Vector2(v.X, v.Z),
            _ => new Vector2(v.X, v.Y),
        };
        if (!SegmentIntersection(P(a), P(b), P(c), P(d), out var hit2))
            return false;
        var lengthSq = r.LengthSquared();
        var t = lengthSq < 1e-12f ? 0
            : Vector3.Dot(new Vector3(
                  drop == 0 ? a.X : hit2.X,
                  drop == 1 ? a.Y : drop == 0 ? hit2.X : hit2.Y,
                  drop == 2 ? a.Z : hit2.Y) - a, r) / lengthSq;
        hit = a + r * Math.Clamp(t, 0f, 1f);
        return true;
    }

    private static List<(int A, int B)> SplitStrip(MeshObject mesh,
        (int A, int B) edge, float[] fractions, bool offsetMode)
    {
        var newEdges = new List<(int A, int B)>();
        var strip = offsetMode
            ? EntryFaces(mesh, NormalizeEdge(edge.A, edge.B))
            : CollectStrip(mesh, NormalizeEdge(edge.A, edge.B));
        if (strip.Count == 0) return newEdges;
        var stripFaces = strip.Select(f => f.FaceIndex).ToHashSet();

        // Points on side edges, shared between the strip face and the
        // neighboring face across that edge.
        var pointCache = new Dictionary<(int, int, float), int>();
        var insertions = new List<(int FaceIndex, int From, int To, int Vertex, float T)>();
        int PointOnEdge(int from, int to, float t)
        {
            var key = from < to ? (from, to, t) : (to, from, 1f - t);
            if (pointCache.TryGetValue(key, out var existing)) return existing;
            var index = mesh.Vertices.Count;
            mesh.Vertices.Add(mesh.Vertices[from] +
                (mesh.Vertices[to] - mesh.Vertices[from]) * t);
            if (mesh.Uvs.Count > Math.Max(from, to))
                mesh.Uvs.Add(mesh.Uvs[from] + (mesh.Uvs[to] - mesh.Uvs[from]) * t);
            pointCache[key] = index;
            // Record insertion into neighboring non-strip faces sharing
            // this edge so they stay manifold (no T-junctions).
            var normalized = NormalizeEdge(from, to);
            for (var i = 0; i < mesh.Faces.Count; i++)
            {
                if (stripFaces.Contains(i)) continue;
                if (FaceHasEdge(mesh.Faces[i], normalized))
                    insertions.Add((i, from, to, index, t));
            }
            return index;
        }

        foreach (var stripFace in strip)
        {
            var face = mesh.Faces[stripFace.FaceIndex];
            var start = -1;
            for (var i = 0; i < 4; i++)
            {
                if (NormalizeEdge(face[i], face[(i + 1) % 4]) == stripFace.Entry)
                {
                    start = i;
                    break;
                }
            }
            var v0 = face[start];
            var v1 = face[(start + 1) % 4];
            var v2 = face[(start + 2) % 4];
            var v3 = face[(start + 3) % 4];

            var cuts = fractions;
            var left = cuts.Select(t => PointOnEdge(v0, v3, t)).ToList();
            var right = cuts.Select(t => PointOnEdge(v1, v2, t)).ToList();
            for (var i = 0; i < cuts.Length; i++)
                newEdges.Add(NormalizeEdge(left[i], right[i]));

            var pieces = new List<int[]>
            {
                new[] { v0, v1, right[0], left[0] },
            };
            for (var i = 1; i < cuts.Length; i++)
                pieces.Add(new[] { left[i - 1], right[i - 1], right[i], left[i] });
            pieces.Add(new[] { left[^1], right[^1], v2, v3 });
            mesh.Faces[stripFace.FaceIndex] = pieces[0];
            for (var i = 1; i < pieces.Count; i++) mesh.Faces.Add(pieces[i]);
        }

        // Insert side-edge points into neighboring faces, ordered along
        // each edge as that face traverses it.
        foreach (var group in insertions.GroupBy(x => x.FaceIndex))
        {
            var face = mesh.Faces[group.Key].ToList();
            foreach (var edgeGroup in group.GroupBy(x => NormalizeEdge(x.From, x.To)))
            {
                var items = edgeGroup.ToList();
                for (var i = 0; i < face.Count; i++)
                {
                    var j = (i + 1) % face.Count;
                    if (NormalizeEdge(face[i], face[j]) != edgeGroup.Key) continue;
                    var ordered = items
                        .OrderBy(x => face[i] == x.From ? x.T : 1f - x.T)
                        .Select(x => x.Vertex).ToList();
                    face.InsertRange(i + 1, ordered);
                    break;
                }
            }
            mesh.Faces[group.Key] = face.ToArray();
        }
        return newEdges;
    }

    /// <summary>
    /// Insets the given faces toward their centers.
    /// <paramref name="amount"/> is 0..0.95 (fraction toward the center).
    /// Returns the indices of the new inner faces.
    /// </summary>
    public static List<int> InsetFaces(MeshObject mesh, IReadOnlyCollection<int> faceIndices,
        float amount)
    {
        amount = Math.Clamp(amount, 0.01f, 0.95f);
        var inner = new List<int>();
        var selected = faceIndices.Where(i => i >= 0 && i < mesh.Faces.Count)
            .Distinct().OrderByDescending(i => i).ToList();
        // Edges shared by two selected faces are internal to the
        // extruded region; walls belong only on boundary edges.
        var selectedEdgeUse = new Dictionary<(int, int), int>();
        foreach (var faceIndex in selected)
        {
            var f = mesh.Faces[faceIndex];
            for (var i = 0; i < f.Length; i++)
            {
                var edge = NormalizeEdge(f[i], f[(i + 1) % f.Length]);
                selectedEdgeUse[edge] =
                    selectedEdgeUse.GetValueOrDefault(edge) + 1;
            }
        }
        foreach (var faceIndex in selected)
        {
            var face = mesh.Faces[faceIndex];
            var center = mesh.FaceCenterLocal(faceIndex);
            var newVerts = new int[face.Length];
            for (var i = 0; i < face.Length; i++)
            {
                newVerts[i] = mesh.Vertices.Count;
                mesh.Vertices.Add(Vector3.Lerp(mesh.Vertices[face[i]], center, amount));
                if (mesh.Uvs.Count > face[i]) mesh.Uvs.Add(mesh.Uvs[face[i]]);
            }
            for (var i = 0; i < face.Length; i++)
            {
                var j = (i + 1) % face.Length;
                mesh.Faces.Add(new[] { face[i], face[j], newVerts[j], newVerts[i] });
            }
            mesh.Faces[faceIndex] = newVerts;
            inner.Add(faceIndex);
        }
        return inner;
    }

    /// <summary>
    /// Inner polygon points for insetting one face by a thickness
    /// (edge offset in the face plane) plus a depth along the face
    /// normal, Blender style. Thickness is clamped so the inner
    /// polygon does not invert.
    /// </summary>
    public static List<Vector3> InsetFacePoints(MeshObject mesh,
        int faceIndex, float thickness, float depth)
    {
        var face = mesh.Faces[faceIndex];
        var center = mesh.FaceCenterLocal(faceIndex);
        var normal = Vector3.Zero;
        for (var i = 0; i < face.Length; i++)
        {
            var p = mesh.Vertices[face[i]];
            var q = mesh.Vertices[face[(i + 1) % face.Length]];
            normal += Vector3.Cross(p, q);
        }
        normal = normal.LengthSquared() < 1e-12f
            ? Vector3.UnitY : Vector3.Normalize(normal);
        // Clamp thickness to 45% of the smallest center-to-edge
        // distance so offset lines do not cross the center.
        var maxThickness = float.MaxValue;
        for (var i = 0; i < face.Length; i++)
        {
            var a = mesh.Vertices[face[i]];
            var b = mesh.Vertices[face[(i + 1) % face.Length]];
            var edge = b - a;
            var distance = edge.LengthSquared() < 1e-12f
                ? 0
                : Vector3.Cross(edge, center - a).Length() /
                  edge.Length();
            maxThickness = MathF.Min(maxThickness, distance);
        }
        // Negative thickness is outset (border grows outward).
        thickness = Math.Clamp(thickness, -2f,
            MathF.Max(0, maxThickness * 0.9f));
        // Offset each edge inward; inner vertex = intersection of
        // the two adjacent offset lines in the face plane.
        var points = new List<Vector3>();
        for (var i = 0; i < face.Length; i++)
        {
            var prev = mesh.Vertices[face[(i - 1 + face.Length) %
                                          face.Length]];
            var current = mesh.Vertices[face[i]];
            var next = mesh.Vertices[face[(i + 1) % face.Length]];
            Vector3 Inward(Vector3 from, Vector3 to)
            {
                var direction = to - from;
                if (direction.LengthSquared() < 1e-12f)
                    return Vector3.Zero;
                direction = Vector3.Normalize(direction);
                // Inward is to the left of the edge direction for
                // outward-wound faces: cross(normal, direction)
                // points... verify against the center.
                var inward = Vector3.Cross(normal, direction);
                var midpoint = (from + to) / 2f;
                if (Vector3.Dot(inward, center - midpoint) < 0)
                    inward = -inward;
                return Vector3.Normalize(inward);
            }
            var inwardPrev = Inward(prev, current);
            var inwardNext = Inward(current, next);
            var bisector = inwardPrev + inwardNext;
            Vector3 point;
            if (bisector.LengthSquared() < 1e-12f)
            {
                point = current + inwardNext * thickness;
            }
            else
            {
                bisector = Vector3.Normalize(bisector);
                var cosHalf = MathF.Max(0.2f,
                    Vector3.Dot(bisector, inwardNext));
                point = current + bisector * (thickness / cosHalf);
            }
            points.Add(point + normal * depth);
        }
        return points;
    }

    /// <summary>
    /// Blender-style inset faces. Individual: each selected face
    /// gets its own inner face. Region (individual=false): the
    /// selected faces inset as one region, rim faces around the
    /// region boundary. Returns the inner face indices.
    /// </summary>
    public static List<int> InsetFacesBlender(MeshObject mesh,
        IReadOnlyCollection<int> faceIndices, float thickness,
        float depth, bool individual, bool outset = false,
        bool boundary = true)
    {
        if (outset) thickness = -thickness;
        // Mesh-boundary edges (used by a single face overall); with
        // boundary=false they are not inset (Blender Boundary off).
        var totalEdgeUse = new Dictionary<(int, int), int>();
        foreach (var face in mesh.Faces)
            for (var i = 0; i < face.Length; i++)
            {
                var edge = NormalizeEdge(face[i],
                    face[(i + 1) % face.Length]);
                totalEdgeUse[edge] =
                    totalEdgeUse.GetValueOrDefault(edge) + 1;
            }
        bool IsMeshBoundary(int a, int b) => !boundary &&
            totalEdgeUse.GetValueOrDefault(NormalizeEdge(a, b)) == 1;
        var selected = faceIndices
            .Where(i => i >= 0 && i < mesh.Faces.Count)
            .Distinct().ToList();
        var startVertexCount = mesh.Vertices.Count;
        var inner = new List<int>();
        if (selected.Count == 0 || thickness == 0 && depth == 0)
            return inner;
        if (individual || selected.Count == 1)
        {
            foreach (var faceIndex in selected
                         .OrderByDescending(i => i))
            {
                var face = mesh.Faces[faceIndex];
                var points = InsetFacePoints(mesh, faceIndex,
                    thickness, depth);
                var newVerts = new int[face.Length];
                for (var i = 0; i < face.Length; i++)
                {
                    var prev = face[(i - 1 + face.Length) % face.Length];
                    var next = face[(i + 1) % face.Length];
                    if (IsMeshBoundary(prev, face[i]) &&
                        IsMeshBoundary(face[i], next))
                    {
                        newVerts[i] = face[i];
                        continue;
                    }
                    newVerts[i] = AddVertexReusing(mesh,
                        points[i], face[i]);
                }
                for (var i = 0; i < face.Length; i++)
                {
                    var j = (i + 1) % face.Length;
                    if (IsMeshBoundary(face[i], face[j])) continue;
                    TryAddFace(mesh, new[]
                        { face[i], face[j], newVerts[j], newVerts[i] });
                }
                mesh.Faces[faceIndex] = newVerts;
                inner.Add(faceIndex);
            }
            return MergeCoincidentCreated(mesh, inner, startVertexCount);
        }

        // Region inset: boundary edges belong to exactly one
        // selected face. Offset boundary vertices inward using
        // each selected face's inset points, averaged.
        var selectedSet = selected.ToHashSet();
        var edgeUse = new Dictionary<(int, int), int>();
        foreach (var faceIndex in selected)
        {
            var face = mesh.Faces[faceIndex];
            for (var i = 0; i < face.Length; i++)
            {
                var edge = NormalizeEdge(face[i],
                    face[(i + 1) % face.Length]);
                edgeUse[edge] = edgeUse.GetValueOrDefault(edge) + 1;
            }
        }
        bool IsBoundary(int a, int b) =>
            edgeUse.GetValueOrDefault(NormalizeEdge(a, b)) == 1 &&
            !IsMeshBoundary(a, b);
        var offsetSum = new Dictionary<int, (Vector3 Sum, int Count)>();
        foreach (var faceIndex in selected)
        {
            var face = mesh.Faces[faceIndex];
            var points = InsetFacePoints(mesh, faceIndex,
                thickness, depth);
            for (var i = 0; i < face.Length; i++)
            {
                var prev = face[(i - 1 + face.Length) % face.Length];
                var next = face[(i + 1) % face.Length];
                if (!IsBoundary(prev, face[i]) &&
                    !IsBoundary(face[i], next))
                    continue;
                offsetSum.TryGetValue(face[i], out var entry);
                offsetSum[face[i]] =
                    (entry.Sum + points[i], entry.Count + 1);
            }
        }
        var offsetVertex = new Dictionary<int, int>();
        foreach (var (vertex, entry) in offsetSum)
            offsetVertex[vertex] = AddVertexReusing(mesh,
                entry.Sum / entry.Count, vertex);
        var rimFaces = new List<int[]>();
        foreach (var faceIndex in selected)
        {
            var face = mesh.Faces[faceIndex];
            for (var i = 0; i < face.Length; i++)
            {
                var j = (i + 1) % face.Length;
                if (!IsBoundary(face[i], face[j])) continue;
                rimFaces.Add(new[]
                {
                    face[i], face[j],
                    offsetVertex[face[j]], offsetVertex[face[i]],
                });
            }
        }
        foreach (var faceIndex in selected)
        {
            var face = mesh.Faces[faceIndex];
            mesh.Faces[faceIndex] = face
                .Select(v => offsetVertex.GetValueOrDefault(v, v))
                .ToArray();
            inner.Add(faceIndex);
        }
        foreach (var rim in rimFaces) TryAddFace(mesh, rim);
        return MergeCoincidentCreated(mesh, inner, startVertexCount);
    }

    /// <summary>
    /// Merges newly created vertices (index >= startVertexCount)
    /// that land on the same
    /// coordinates (each other or existing vertices), then drops
    /// faces that became degenerate or duplicates so no unneeded
    /// faces remain. Returns remapped inner face indices.
    /// </summary>
    public static List<int> MergeCoincidentCreated(MeshObject mesh,
        List<int> inner, int startVertexCount)
    {
        var innerFaces = inner
            .Where(i => i >= 0 && i < mesh.Faces.Count)
            .Select(i => mesh.Faces[i]).ToList();
        (long, long, long) Key(Vector3 v) =>
            ((long)Math.Round(v.X * 100000),
             (long)Math.Round(v.Y * 100000),
             (long)Math.Round(v.Z * 100000));
        var byPosition = new Dictionary<(long, long, long), int>();
        for (var i = 0; i < startVertexCount; i++)
            byPosition.TryAdd(Key(mesh.Vertices[i]), i);
        var remap = new int[mesh.Vertices.Count];
        for (var i = 0; i < remap.Length; i++) remap[i] = i;
        for (var i = startVertexCount; i < mesh.Vertices.Count; i++)
        {
            var key = Key(mesh.Vertices[i]);
            if (byPosition.TryGetValue(key, out var existing))
                remap[i] = existing;
            else
                byPosition[key] = i;
        }
        // Compact vertices, dropping merged-away and unused new ones.
        var used = new HashSet<int>();
        foreach (var face in mesh.Faces)
            foreach (var v in face) used.Add(remap[v]);
        var compact = new int[mesh.Vertices.Count];
        var vertices = new List<Vector3>();
        var uvs = new List<Vector2>();
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            if (remap[i] != i || !used.Contains(i))
            {
                compact[i] = -1;
                continue;
            }
            compact[i] = vertices.Count;
            vertices.Add(mesh.Vertices[i]);
            uvs.Add(i < mesh.Uvs.Count ? mesh.Uvs[i] : Vector2.Zero);
        }
        int Map(int v) => compact[remap[v]];
        var faces = new List<int[]>();
        var slots = new List<int>();
        var seen = new HashSet<string>();
        var keptInner = new List<int>();
        for (var i = 0; i < mesh.Faces.Count; i++)
        {
            var mapped = mesh.Faces[i].Select(Map)
                .Where(v => v >= 0).ToList();
            // Remove consecutive duplicates (incl. wrap-around).
            var cleaned = new List<int>();
            foreach (var v in mapped)
                if (cleaned.Count == 0 || cleaned[^1] != v)
                    cleaned.Add(v);
            if (cleaned.Count > 1 && cleaned[0] == cleaned[^1])
                cleaned.RemoveAt(cleaned.Count - 1);
            if (cleaned.Distinct().Count() < 3) continue;
            var face = cleaned.ToArray();
            var signature = string.Join(",",
                face.OrderBy(v => v));
            if (!seen.Add(signature)) continue;
            if (innerFaces.Contains(mesh.Faces[i]))
                keptInner.Add(faces.Count);
            faces.Add(face);
            slots.Add(i < mesh.FaceMaterialSlots.Count
                ? mesh.FaceMaterialSlots[i] : 0);
        }
        mesh.Vertices.Clear();
        mesh.Vertices.AddRange(vertices);
        mesh.Uvs.Clear();
        mesh.Uvs.AddRange(uvs);
        mesh.Faces.Clear();
        mesh.Faces.AddRange(faces);
        mesh.FaceMaterialSlots.Clear();
        mesh.FaceMaterialSlots.AddRange(slots);
        return keptInner;
    }

    /// <summary>
    /// Subdivides every face once (edge midpoints + face center).
    /// Quads become 4 quads, triangles become 3 quads.
    /// </summary>
    public static void Subdivide(MeshObject mesh)
    {
        var midpointCache = new Dictionary<(int, int), int>();
        int Midpoint(int a, int b)
        {
            var key = a < b ? (a, b) : (b, a);
            if (midpointCache.TryGetValue(key, out var existing)) return existing;
            var index = mesh.Vertices.Count;
            mesh.Vertices.Add((mesh.Vertices[a] + mesh.Vertices[b]) * 0.5f);
            if (mesh.Uvs.Count > a && mesh.Uvs.Count > b)
                mesh.Uvs.Add((mesh.Uvs[a] + mesh.Uvs[b]) * 0.5f);
            midpointCache[key] = index;
            return index;
        }

        var newFaces = new List<int[]>();
        foreach (var face in mesh.Faces)
        {
            if (face.Length < 3) continue;
            var centerIndex = mesh.Vertices.Count;
            var center = Vector3.Zero;
            foreach (var i in face) center += mesh.Vertices[i];
            mesh.Vertices.Add(center / face.Length);
            if (mesh.Uvs.Count >= mesh.Vertices.Count - 1 && face.All(i => i < mesh.Uvs.Count))
            {
                var uv = Vector2.Zero;
                foreach (var i in face) uv += mesh.Uvs[i];
                mesh.Uvs.Add(uv / face.Length);
            }

            for (var i = 0; i < face.Length; i++)
            {
                var prev = face[(i - 1 + face.Length) % face.Length];
                var current = face[i];
                var next = face[(i + 1) % face.Length];
                newFaces.Add(new[]
                {
                    current,
                    Midpoint(current, next),
                    centerIndex,
                    Midpoint(prev, current),
                });
            }
        }
        mesh.Faces = newFaces;
    }

    public static void DeleteFaces(MeshObject mesh, IReadOnlyCollection<int> faceIndices)
    {
        var remove = new HashSet<int>(faceIndices);
        mesh.FaceMaterialSlots = mesh.Faces
            .Select((_, i) => mesh.FaceSlot(i))
            .Where((_, i) => !remove.Contains(i)).ToList();
        mesh.Faces = mesh.Faces.Where((_, i) => !remove.Contains(i)).ToList();
    }

    /// <summary>Deletes vertices and every face that uses them, remapping indices.</summary>
    public static void DeleteVertices(MeshObject mesh, IReadOnlyCollection<int> vertexIndices)
    {
        var remove = new HashSet<int>(vertexIndices);
        var remap = new Dictionary<int, int>();
        var vertices = new List<Vector3>();
        var uvs = new List<Vector2>();
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            if (remove.Contains(i)) continue;
            remap[i] = vertices.Count;
            vertices.Add(mesh.Vertices[i]);
            if (i < mesh.Uvs.Count) uvs.Add(mesh.Uvs[i]);
        }
        mesh.Vertices = vertices;
        mesh.Uvs = uvs;
        mesh.FaceMaterialSlots = mesh.Faces
            .Select((f, i) => (Face: f, Slot: mesh.FaceSlot(i)))
            .Where(x => x.Face.All(i => remap.ContainsKey(i)))
            .Select(x => x.Slot).ToList();
        mesh.Faces = mesh.Faces
            .Where(f => f.All(i => remap.ContainsKey(i)))
            .Select(f => f.Select(i => remap[i]).ToArray())
            .ToList();
    }

    public static void FlipNormals(MeshObject mesh)
    {
        for (var i = 0; i < mesh.Faces.Count; i++)
            Array.Reverse(mesh.Faces[i]);
    }

    public static void Triangulate(MeshObject mesh)
    {
        var faces = new List<int[]>();
        var slots = new List<int>();
        for (var faceIndex = 0; faceIndex < mesh.Faces.Count; faceIndex++)
        {
            var face = mesh.Faces[faceIndex];
            for (var i = 1; i + 1 < face.Length; i++)
            {
                faces.Add(new[] { face[0], face[i], face[i + 1] });
                slots.Add(mesh.FaceSlot(faceIndex));
            }
        }
        mesh.Faces = faces;
        mesh.FaceMaterialSlots = slots;
    }

    /// <summary>Merges vertices closer than <paramref name="threshold"/> meters.
    /// Returns how many vertices were removed.</summary>
    public static int MergeByDistance(MeshObject mesh, float threshold)
    {
        var remap = new int[mesh.Vertices.Count];
        var kept = new List<Vector3>();
        var keptUvs = new List<Vector2>();
        var thresholdSq = threshold * threshold;
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            var found = -1;
            for (var j = 0; j < kept.Count; j++)
            {
                if (Vector3.DistanceSquared(kept[j], mesh.Vertices[i]) <= thresholdSq)
                {
                    found = j;
                    break;
                }
            }
            if (found >= 0)
            {
                remap[i] = found;
            }
            else
            {
                remap[i] = kept.Count;
                kept.Add(mesh.Vertices[i]);
                if (i < mesh.Uvs.Count) keptUvs.Add(mesh.Uvs[i]);
            }
        }
        var removed = mesh.Vertices.Count - kept.Count;
        mesh.Vertices = kept;
        if (keptUvs.Count == kept.Count) mesh.Uvs = keptUvs;
        var faces = new List<int[]>();
        foreach (var face in mesh.Faces)
        {
            var mapped = new List<int>();
            foreach (var i in face)
            {
                var m = remap[i];
                if (mapped.Count == 0 || mapped[^1] != m) mapped.Add(m);
            }
            if (mapped.Count > 1 && mapped[0] == mapped[^1]) mapped.RemoveAt(mapped.Count - 1);
            if (mapped.Count >= 3 && mapped.Distinct().Count() >= 3)
                faces.Add(mapped.ToArray());
        }
        mesh.Faces = faces;
        return removed;
    }

    /// <summary>Mirrors the mesh across a local axis plane through the origin.</summary>
    public static void Mirror(MeshObject mesh, Axis axis)
    {
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            var v = mesh.Vertices[i];
            mesh.Vertices[i] = axis switch
            {
                Axis.X => new Vector3(-v.X, v.Y, v.Z),
                Axis.Y => new Vector3(v.X, -v.Y, v.Z),
                Axis.Z => new Vector3(v.X, v.Y, -v.Z),
                _ => v,
            };
        }
        FlipNormals(mesh); // mirroring reverses handedness
    }

    /// <summary>
    /// Combines several objects into one, baking world transforms into vertices.
    /// The result has an identity transform.
    /// </summary>
    public static MeshObject Combine(IReadOnlyList<MeshObject> objects, string name)
    {
        var result = new MeshObject { Name = name };
        if (objects.Count > 0)
        {
            result.Material = objects[0].Material.Clone();
            result.SmoothShading = objects[0].SmoothShading;
        }
        foreach (var obj in objects)
        {
            var slotOffset = result.MaterialSlots.Count;
            result.MaterialSlots.AddRange(obj.MaterialSlots);
            var offset = result.Vertices.Count;
            var matrix = obj.WorldMatrix();
            var flip = obj.Scale.X * obj.Scale.Y * obj.Scale.Z < 0;
            foreach (var v in obj.Vertices)
                result.Vertices.Add(Vector3.Transform(v, matrix));
            if (obj.Uvs.Count == obj.Vertices.Count)
                result.Uvs.AddRange(obj.Uvs);
            for (var faceIndex = 0; faceIndex < obj.Faces.Count; faceIndex++)
            {
                var mapped = obj.Faces[faceIndex]
                    .Select(i => i + offset).ToArray();
                if (flip) Array.Reverse(mapped);
                result.Faces.Add(mapped);
                result.FaceMaterialSlots.Add(slotOffset + obj.FaceSlot(faceIndex));
            }
        }
        if (result.Uvs.Count != result.Vertices.Count) result.Uvs.Clear();
        return result;
    }

    /// <summary>
    /// Splits the selected faces of <paramref name="mesh"/> into a new object
    /// with the same transform. Returns null when nothing was selected.
    /// </summary>
    public static MeshObject? SeparateFaces(MeshObject mesh, IReadOnlyCollection<int> faceIndices,
        string name)
    {
        var selected = faceIndices.Where(i => i >= 0 && i < mesh.Faces.Count)
            .Distinct().ToList();
        if (selected.Count == 0) return null;
        var result = new MeshObject
        {
            Name = name,
            Position = mesh.Position,
            RotationDegrees = mesh.RotationDegrees,
            Scale = mesh.Scale,
            Material = mesh.Material.Clone(),
            MaterialSlots = new List<Guid>(mesh.MaterialSlots),
            SmoothShading = mesh.SmoothShading,
        };
        var remap = new Dictionary<int, int>();
        foreach (var faceIndex in selected)
        {
            var face = mesh.Faces[faceIndex];
            var mapped = new int[face.Length];
            for (var i = 0; i < face.Length; i++)
            {
                if (!remap.TryGetValue(face[i], out var index))
                {
                    index = result.Vertices.Count;
                    remap[face[i]] = index;
                    result.Vertices.Add(mesh.Vertices[face[i]]);
                    if (face[i] < mesh.Uvs.Count) result.Uvs.Add(mesh.Uvs[face[i]]);
                }
                mapped[i] = remap[face[i]];
            }
            result.Faces.Add(mapped);
            result.FaceMaterialSlots.Add(mesh.FaceSlot(faceIndex));
        }
        DeleteFaces(mesh, selected);
        return result;
    }

    /// <summary>Moves the origin to the geometry center, keeping world placement.</summary>
    public static void CenterOrigin(MeshObject mesh)
    {
        if (mesh.Vertices.Count == 0) return;
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var v in mesh.Vertices)
        {
            min = Vector3.Min(min, v);
            max = Vector3.Max(max, v);
        }
        var center = (min + max) * 0.5f;
        for (var i = 0; i < mesh.Vertices.Count; i++)
            mesh.Vertices[i] -= center;
        var matrix = mesh.WorldMatrix();
        matrix.Translation = Vector3.Zero;
        mesh.Position += Vector3.Transform(center, matrix);
    }
}

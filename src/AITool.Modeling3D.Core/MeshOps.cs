using System.Numerics;

namespace AITool.Modeling3D.Core;

/// <summary>Mesh editing operations (Blender/Maya-style modeling tools).</summary>
public static class MeshOps
{
    /// <summary>
    /// Extrudes the given faces along their normals by <paramref name="distance"/>
    /// meters (local space). Returns the indices of the new cap faces.
    /// Adjacent selected faces are extruded independently (seams between them).
    /// </summary>
    public static List<int> ExtrudeFaces(MeshObject mesh, IReadOnlyCollection<int> faceIndices,
        float distance)
    {
        var caps = new List<int>();
        var selected = faceIndices.Where(i => i >= 0 && i < mesh.Faces.Count)
            .Distinct().OrderByDescending(i => i).ToList();
        foreach (var faceIndex in selected)
        {
            var face = mesh.Faces[faceIndex];
            var normal = mesh.FaceNormalLocal(faceIndex);
            var offset = normal * distance;
            var newVerts = new int[face.Length];
            for (var i = 0; i < face.Length; i++)
            {
                newVerts[i] = mesh.Vertices.Count;
                mesh.Vertices.Add(mesh.Vertices[face[i]] + offset);
                if (mesh.Uvs.Count > face[i]) mesh.Uvs.Add(mesh.Uvs[face[i]]);
            }
            // Side walls. Winding chosen so normals point away from the prism.
            for (var i = 0; i < face.Length; i++)
            {
                var j = (i + 1) % face.Length;
                mesh.Faces.Add(new[] { face[i], face[j], newVerts[j], newVerts[i] });
            }
            mesh.Faces[faceIndex] = newVerts;
            caps.Add(faceIndex);
        }
        return caps;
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

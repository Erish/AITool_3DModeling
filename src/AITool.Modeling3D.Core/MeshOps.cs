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
        foreach (var face in mesh.Faces)
        {
            for (var i = 1; i + 1 < face.Length; i++)
                faces.Add(new[] { face[0], face[i], face[i + 1] });
        }
        mesh.Faces = faces;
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
            var offset = result.Vertices.Count;
            var matrix = obj.WorldMatrix();
            var flip = obj.Scale.X * obj.Scale.Y * obj.Scale.Z < 0;
            foreach (var v in obj.Vertices)
                result.Vertices.Add(Vector3.Transform(v, matrix));
            if (obj.Uvs.Count == obj.Vertices.Count)
                result.Uvs.AddRange(obj.Uvs);
            foreach (var face in obj.Faces)
            {
                var mapped = face.Select(i => i + offset).ToArray();
                if (flip) Array.Reverse(mapped);
                result.Faces.Add(mapped);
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

using System.Numerics;

namespace AITool.Modeling3D.Core;

/// <summary>Primitive mesh generators. All primitives are centered on the origin
/// (Unity axes: Y-up) with outward-facing winding.</summary>
public static class Primitives
{
    public static MeshObject Cube(string name = "Cube", float size = 1f)
    {
        var h = size / 2f;
        var mesh = new MeshObject { Name = name };
        // 0..3 = z=-h ring, 4..7 = z=+h ring; order: (-,-), (+,-), (+,+), (-,+)
        mesh.Vertices.AddRange(new[]
        {
            new Vector3(-h, -h, -h), new Vector3(h, -h, -h),
            new Vector3(h, h, -h), new Vector3(-h, h, -h),
            new Vector3(-h, -h, h), new Vector3(h, -h, h),
            new Vector3(h, h, h), new Vector3(-h, h, h),
        });
        mesh.Faces.AddRange(new[]
        {
            new[] { 0, 3, 2, 1 }, // front (-Z)
            new[] { 5, 6, 7, 4 }, // back (+Z)
            new[] { 1, 2, 6, 5 }, // right (+X)
            new[] { 4, 7, 3, 0 }, // left (-X)
            new[] { 3, 7, 6, 2 }, // top (+Y)
            new[] { 4, 0, 1, 5 }, // bottom (-Y)
        });
        AddBoxUvs(mesh);
        return mesh;
    }

    public static MeshObject Plane(string name = "Plane", float size = 2f, int subdivisions = 1)
    {
        subdivisions = Math.Max(1, subdivisions);
        var mesh = new MeshObject { Name = name };
        var h = size / 2f;
        for (var j = 0; j <= subdivisions; j++)
        for (var i = 0; i <= subdivisions; i++)
        {
            var x = -h + size * i / subdivisions;
            var z = -h + size * j / subdivisions;
            mesh.Vertices.Add(new Vector3(x, 0, z));
            mesh.Uvs.Add(new Vector2((float)i / subdivisions, (float)j / subdivisions));
        }
        var row = subdivisions + 1;
        for (var j = 0; j < subdivisions; j++)
        for (var i = 0; i < subdivisions; i++)
        {
            var a = j * row + i;
            // Winding so the normal points +Y.
            mesh.Faces.Add(new[] { a, a + row, a + row + 1, a + 1 });
        }
        return mesh;
    }

    public static MeshObject Sphere(string name = "Sphere", float radius = 0.5f,
        int segments = 24, int rings = 16)
    {
        segments = Math.Max(3, segments);
        rings = Math.Max(2, rings);
        var mesh = new MeshObject { Name = name, SmoothShading = true };
        for (var j = 0; j <= rings; j++)
        {
            var phi = MathF.PI * j / rings; // 0 at +Y pole
            for (var i = 0; i <= segments; i++)
            {
                var theta = 2f * MathF.PI * i / segments;
                var x = radius * MathF.Sin(phi) * MathF.Sin(theta);
                var y = radius * MathF.Cos(phi);
                var z = radius * MathF.Sin(phi) * MathF.Cos(theta);
                mesh.Vertices.Add(new Vector3(x, y, z));
                mesh.Uvs.Add(new Vector2((float)i / segments, 1f - (float)j / rings));
            }
        }
        var row = segments + 1;
        for (var j = 0; j < rings; j++)
        for (var i = 0; i < segments; i++)
        {
            var a = j * row + i;
            var b = a + 1;
            var c = a + row;
            var d = c + 1;
            if (j == 0) mesh.Faces.Add(new[] { a, c, d });
            else if (j == rings - 1) mesh.Faces.Add(new[] { a, c, b });
            else mesh.Faces.Add(new[] { a, c, d, b });
        }
        return WeldCoincident(mesh);
    }

    public static MeshObject Cylinder(string name = "Cylinder", float radius = 0.5f,
        float height = 1f, int segments = 24)
    {
        segments = Math.Max(3, segments);
        var mesh = new MeshObject { Name = name, SmoothShading = false };
        var h = height / 2f;
        // Side rings: bottom (y=-h), top (y=+h). Angle from +Z toward +X.
        for (var ring = 0; ring < 2; ring++)
        {
            var y = ring == 0 ? -h : h;
            for (var i = 0; i <= segments; i++)
            {
                var theta = 2f * MathF.PI * i / segments;
                mesh.Vertices.Add(new Vector3(
                    radius * MathF.Sin(theta), y, radius * MathF.Cos(theta)));
                mesh.Uvs.Add(new Vector2((float)i / segments, ring));
            }
        }
        var row = segments + 1;
        for (var i = 0; i < segments; i++)
        {
            var a = i;
            var b = i + 1;
            var c = row + i;
            var d = row + i + 1;
            mesh.Faces.Add(new[] { a, b, d, c });
        }
        // Caps share the side ring vertices so the mesh is connected.
        AddCap(mesh, -h, segments, ringStart: 0, top: false);
        AddCap(mesh, h, segments, ringStart: row, top: true);
        return WeldCoincident(mesh);
    }

    public static MeshObject Cone(string name = "Cone", float radius = 0.5f,
        float height = 1f, int segments = 24)
    {
        segments = Math.Max(3, segments);
        var mesh = new MeshObject { Name = name, SmoothShading = true };
        var h = height / 2f;
        for (var i = 0; i <= segments; i++)
        {
            var theta = 2f * MathF.PI * i / segments;
            mesh.Vertices.Add(new Vector3(
                radius * MathF.Sin(theta), -h, radius * MathF.Cos(theta)));
            mesh.Uvs.Add(new Vector2((float)i / segments, 0));
        }
        var apex = mesh.Vertices.Count;
        mesh.Vertices.Add(new Vector3(0, h, 0));
        mesh.Uvs.Add(new Vector2(0.5f, 1));
        for (var i = 0; i < segments; i++)
            mesh.Faces.Add(new[] { i, i + 1, apex });
        AddCap(mesh, -h, segments, ringStart: 0, top: false);
        return WeldCoincident(mesh);
    }

    public static MeshObject Torus(string name = "Torus", float majorRadius = 0.4f,
        float minorRadius = 0.15f, int majorSegments = 32, int minorSegments = 16)
    {
        majorSegments = Math.Max(3, majorSegments);
        minorSegments = Math.Max(3, minorSegments);
        var mesh = new MeshObject { Name = name, SmoothShading = true };
        for (var j = 0; j <= majorSegments; j++)
        {
            var theta = 2f * MathF.PI * j / majorSegments;
            var center = new Vector3(
                majorRadius * MathF.Sin(theta), 0, majorRadius * MathF.Cos(theta));
            var radial = new Vector3(MathF.Sin(theta), 0, MathF.Cos(theta));
            for (var i = 0; i <= minorSegments; i++)
            {
                var phi = 2f * MathF.PI * i / minorSegments;
                var offset = radial * (minorRadius * MathF.Cos(phi))
                    + Vector3.UnitY * (minorRadius * MathF.Sin(phi));
                mesh.Vertices.Add(center + offset);
                mesh.Uvs.Add(new Vector2(
                    (float)j / majorSegments, (float)i / minorSegments));
            }
        }
        var row = minorSegments + 1;
        for (var j = 0; j < majorSegments; j++)
        for (var i = 0; i < minorSegments; i++)
        {
            var a = j * row + i;
            var b = a + 1;
            var c = a + row;
            var d = c + 1;
            mesh.Faces.Add(new[] { a, c, d, b });
        }
        return WeldCoincident(mesh);
    }

    public static MeshObject Pyramid(string name = "Pyramid", float size = 1f, float height = 1f)
    {
        var h = size / 2f;
        var mesh = new MeshObject { Name = name };
        mesh.Vertices.AddRange(new[]
        {
            new Vector3(-h, 0, -h), new Vector3(h, 0, -h),
            new Vector3(h, 0, h), new Vector3(-h, 0, h),
            new Vector3(0, height, 0),
        });
        mesh.Faces.AddRange(new[]
        {
            new[] { 0, 4, 1 }, // front
            new[] { 1, 4, 2 }, // right
            new[] { 2, 4, 3 }, // back
            new[] { 3, 4, 0 }, // left
            new[] { 0, 1, 2, 3 }, // bottom (normal -Y)
        });
        mesh.Position = new Vector3(0, -height / 2f, 0);
        AddBoxUvs(mesh);
        return mesh;
    }

    public static MeshObject Capsule(string name = "Capsule", float radius = 0.35f,
        float height = 1.4f, int segments = 24, int rings = 8)
    {
        // Lathe profile: bottom hemisphere, straight section, top hemisphere.
        segments = Math.Max(3, segments);
        rings = Math.Max(2, rings);
        var mesh = new MeshObject { Name = name, SmoothShading = true };
        var straight = Math.Max(0f, height - 2f * radius);
        var profile = new List<(float Radius, float Y)>();
        for (var j = 0; j <= rings; j++)
        {
            var phi = MathF.PI - MathF.PI / 2f * j / rings; // bottom pole -> equator
            profile.Add((radius * MathF.Sin(phi),
                -straight / 2f + radius * MathF.Cos(phi)));
        }
        for (var j = 1; j <= rings; j++)
        {
            var phi = MathF.PI / 2f - MathF.PI / 2f * j / rings; // equator -> top pole
            profile.Add((radius * MathF.Sin(phi),
                straight / 2f + radius * MathF.Cos(phi)));
        }
        for (var j = 0; j < profile.Count; j++)
        {
            var (r, y) = profile[j];
            for (var i = 0; i <= segments; i++)
            {
                var theta = 2f * MathF.PI * i / segments;
                mesh.Vertices.Add(new Vector3(r * MathF.Sin(theta), y, r * MathF.Cos(theta)));
                mesh.Uvs.Add(new Vector2(
                    (float)i / segments, (float)j / (profile.Count - 1)));
            }
        }
        var row = segments + 1;
        for (var j = 0; j < profile.Count - 1; j++)
        for (var i = 0; i < segments; i++)
        {
            var a = j * row + i;
            var b = a + 1;
            var c = a + row;
            var d = c + 1;
            if (j == 0) mesh.Faces.Add(new[] { a, d, c });
            else if (j == profile.Count - 2) mesh.Faces.Add(new[] { a, b, c });
            else mesh.Faces.Add(new[] { a, b, d, c });
        }
        return WeldCoincident(mesh);
    }

    /// <summary>
    /// Merges coincident vertices (lathe seams and poles) so the
    /// primitive is one connected mesh; degenerate faces are dropped.
    /// The first vertex's UV wins (per-vertex UVs cannot split seams).
    /// </summary>
    private static MeshObject WeldCoincident(MeshObject mesh)
    {
        var map = new Dictionary<(long, long, long), int>();
        var remap = new int[mesh.Vertices.Count];
        var vertices = new List<Vector3>();
        var uvs = new List<Vector2>();
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            var v = mesh.Vertices[i];
            var key = ((long)Math.Round(v.X * 100000),
                (long)Math.Round(v.Y * 100000),
                (long)Math.Round(v.Z * 100000));
            if (map.TryGetValue(key, out var existing))
            {
                remap[i] = existing;
            }
            else
            {
                remap[i] = vertices.Count;
                map[key] = vertices.Count;
                vertices.Add(v);
                uvs.Add(i < mesh.Uvs.Count ? mesh.Uvs[i] : Vector2.Zero);
            }
        }
        var faces = new List<int[]>();
        foreach (var face in mesh.Faces)
        {
            var mapped = face.Select(i => remap[i]).Distinct().ToArray();
            if (mapped.Length >= 3) faces.Add(mapped);
        }
        mesh.Vertices.Clear();
        mesh.Vertices.AddRange(vertices);
        mesh.Uvs.Clear();
        mesh.Uvs.AddRange(uvs);
        mesh.Faces.Clear();
        mesh.Faces.AddRange(faces);
        return mesh;
    }

    /// <summary>
    /// Fan cap around an existing side ring (ringStart..ringStart+segments),
    /// sharing those vertices so cap and side stay connected.
    /// </summary>
    private static void AddCap(MeshObject mesh, float y, int segments,
        int ringStart, bool top)
    {
        var center = mesh.Vertices.Count;
        mesh.Vertices.Add(new Vector3(0, y, 0));
        mesh.Uvs.Add(new Vector2(0.5f, 0.5f));
        for (var i = 0; i < segments; i++)
        {
            var a = ringStart + i;
            var b = ringStart + i + 1;
            mesh.Faces.Add(top ? new[] { center, a, b } : new[] { center, b, a });
        }
    }

    private static void AddBoxUvs(MeshObject mesh)
    {
        mesh.Uvs.Clear();
        foreach (var v in mesh.Vertices)
            mesh.Uvs.Add(new Vector2(v.X + 0.5f, v.Y + 0.5f));
    }
}

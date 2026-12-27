using System.Numerics;

namespace AITool.Modeling3D.Core;

/// <summary>
/// UV operations for the UV editor. UVs are per-vertex (parallel to
/// <see cref="MeshObject.Vertices"/>), so a shared vertex has one UV.
/// </summary>
public static class UvOps
{
    /// <summary>Pads/truncates the UV list to match the vertex count.</summary>
    public static void EnsureUvs(MeshObject mesh)
    {
        while (mesh.Uvs.Count < mesh.Vertices.Count)
            mesh.Uvs.Add(Vector2.Zero);
        if (mesh.Uvs.Count > mesh.Vertices.Count)
            mesh.Uvs.RemoveRange(mesh.Vertices.Count,
                mesh.Uvs.Count - mesh.Vertices.Count);
    }

    /// <summary>
    /// Box (triplanar) projection: each vertex takes the two axes facing
    /// away from its averaged normal's dominant axis, then the result is
    /// normalized into 0..1.
    /// </summary>
    public static void BoxProject(MeshObject mesh)
    {
        EnsureUvs(mesh);
        var normals = VertexNormals(mesh);
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            var v = mesh.Vertices[i];
            var n = normals[i];
            var ax = MathF.Abs(n.X);
            var ay = MathF.Abs(n.Y);
            var az = MathF.Abs(n.Z);
            mesh.Uvs[i] = ax >= ay && ax >= az
                ? new Vector2(v.Z, v.Y)
                : ay >= az
                    ? new Vector2(v.X, v.Z)
                    : new Vector2(v.X, v.Y);
        }
        Normalize(mesh);
    }

    /// <summary>Planar projection from above (XZ plane), normalized.</summary>
    public static void PlanarProjectTop(MeshObject mesh)
    {
        EnsureUvs(mesh);
        for (var i = 0; i < mesh.Vertices.Count; i++)
            mesh.Uvs[i] = new Vector2(mesh.Vertices[i].X, mesh.Vertices[i].Z);
        Normalize(mesh);
    }

    /// <summary>Planar projection from the front (XY plane), normalized.</summary>
    public static void PlanarProjectFront(MeshObject mesh)
    {
        EnsureUvs(mesh);
        for (var i = 0; i < mesh.Vertices.Count; i++)
            mesh.Uvs[i] = new Vector2(mesh.Vertices[i].X, mesh.Vertices[i].Y);
        Normalize(mesh);
    }

    /// <summary>
    /// Scales UVs uniformly so they fit inside 0..1 (aspect preserved,
    /// centered). Degenerate (zero-area) layouts are left as-is.
    /// </summary>
    public static void Normalize(MeshObject mesh)
    {
        EnsureUvs(mesh);
        if (mesh.Uvs.Count == 0) return;
        var min = mesh.Uvs[0];
        var max = mesh.Uvs[0];
        foreach (var uv in mesh.Uvs)
        {
            min = Vector2.Min(min, uv);
            max = Vector2.Max(max, uv);
        }
        var size = max - min;
        var extent = MathF.Max(size.X, size.Y);
        if (extent <= 1e-6f) return;
        var scale = 1f / extent;
        var offset = new Vector2(
            (1f - size.X * scale) * 0.5f,
            (1f - size.Y * scale) * 0.5f);
        for (var i = 0; i < mesh.Uvs.Count; i++)
            mesh.Uvs[i] = (mesh.Uvs[i] - min) * scale + offset;
    }

    /// <summary>Rotates the given UVs around their centroid.</summary>
    public static void Rotate(MeshObject mesh, IEnumerable<int> indices,
        float degrees)
    {
        EnsureUvs(mesh);
        var list = indices.Where(i => i >= 0 && i < mesh.Uvs.Count).ToList();
        if (list.Count == 0) return;
        var center = Vector2.Zero;
        foreach (var i in list) center += mesh.Uvs[i];
        center /= list.Count;
        var rad = degrees * MathF.PI / 180f;
        var cos = MathF.Cos(rad);
        var sin = MathF.Sin(rad);
        foreach (var i in list)
        {
            var d = mesh.Uvs[i] - center;
            mesh.Uvs[i] = center + new Vector2(
                d.X * cos - d.Y * sin,
                d.X * sin + d.Y * cos);
        }
    }

    /// <summary>Scales the given UVs around their centroid.</summary>
    public static void Scale(MeshObject mesh, IEnumerable<int> indices,
        float factor)
    {
        EnsureUvs(mesh);
        var list = indices.Where(i => i >= 0 && i < mesh.Uvs.Count).ToList();
        if (list.Count == 0) return;
        var center = Vector2.Zero;
        foreach (var i in list) center += mesh.Uvs[i];
        center /= list.Count;
        foreach (var i in list)
            mesh.Uvs[i] = center + (mesh.Uvs[i] - center) * factor;
    }

    private static Vector3[] VertexNormals(MeshObject mesh)
    {
        var normals = new Vector3[mesh.Vertices.Count];
        foreach (var face in mesh.Faces)
        {
            if (face.Length < 3) continue;
            var a = mesh.Vertices[face[0]];
            var b = mesh.Vertices[face[1]];
            var c = mesh.Vertices[face[2]];
            var n = Vector3.Cross(b - a, c - a);
            foreach (var index in face)
                if (index >= 0 && index < normals.Length)
                    normals[index] += n;
        }
        for (var i = 0; i < normals.Length; i++)
        {
            normals[i] = normals[i].LengthSquared() > 1e-12f
                ? Vector3.Normalize(normals[i])
                : Vector3.UnitY;
        }
        return normals;
    }
}

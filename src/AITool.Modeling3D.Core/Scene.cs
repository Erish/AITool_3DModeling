using System.Numerics;

namespace AITool.Modeling3D.Core;

/// <summary>
/// Coordinate system: Unity (left-handed, Y-up).
/// +X = right, +Y = up, +Z = forward (away from the default camera,
/// which sits at -Z looking toward +Z). Units are meters.
/// Face winding is ordered so that cross(v1-v0, v2-v0) points outward.
/// </summary>
public enum ComponentMode
{
    Object, // Maya: F8
    Vertex, // Maya: F9
    Edge,   // Maya: F10
    Face,   // Maya: F11
}

public enum Axis
{
    None,
    X,
    Y,
    Z,
}

public sealed class MaterialDef
{
    public string Name { get; set; } = "Material";
    public double R { get; set; } = 0.8;
    public double G { get; set; } = 0.8;
    public double B { get; set; } = 0.8;

    public MaterialDef Clone() => new() { Name = Name, R = R, G = G, B = B };
}

public sealed class MeshObject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Mesh";

    /// <summary>Position in meters (Unity axes).</summary>
    public Vector3 Position { get; set; } = Vector3.Zero;

    /// <summary>Euler angles in degrees, Unity order (applied Z, then X, then Y).</summary>
    public Vector3 RotationDegrees { get; set; } = Vector3.Zero;

    public Vector3 Scale { get; set; } = Vector3.One;

    public List<Vector3> Vertices { get; set; } = new();

    /// <summary>Polygon faces (triangles, quads or n-gons) as vertex indices.</summary>
    public List<int[]> Faces { get; set; } = new();

    /// <summary>Per-vertex UVs; empty when the mesh has none.</summary>
    public List<Vector2> Uvs { get; set; } = new();

    public MaterialDef Material { get; set; } = new();
    public bool Visible { get; set; } = true;
    public bool SmoothShading { get; set; }

    /// <summary>Edit lock: locked objects cannot be transformed or mesh-edited.</summary>
    public bool Locked { get; set; }

    /// <summary>Non-destructive modifier stack, evaluated in order.</summary>
    public List<MeshModifier> Modifiers { get; set; } = new();

    public MeshObject Clone() => new()
    {
        Id = Id,
        Name = Name,
        Position = Position,
        RotationDegrees = RotationDegrees,
        Scale = Scale,
        Vertices = new List<Vector3>(Vertices),
        Faces = Faces.Select(f => (int[])f.Clone()).ToList(),
        Uvs = new List<Vector2>(Uvs),
        Material = Material.Clone(),
        Visible = Visible,
        SmoothShading = SmoothShading,
        Locked = Locked,
        Modifiers = Modifiers.Select(m => m.Clone()).ToList(),
    };

    /// <summary>Local-to-world matrix (row-vector convention, as in System.Numerics).</summary>
    public Matrix4x4 WorldMatrix()
    {
        var rad = RotationDegrees * (MathF.PI / 180f);
        return Matrix4x4.CreateScale(Scale)
            * Matrix4x4.CreateRotationZ(rad.Z)
            * Matrix4x4.CreateRotationX(rad.X)
            * Matrix4x4.CreateRotationY(rad.Y)
            * Matrix4x4.CreateTranslation(Position);
    }

    public Vector3 TransformPoint(Vector3 local) =>
        Vector3.Transform(local, WorldMatrix());

    /// <summary>Transforms a direction (rotation + scale, normalized).</summary>
    public Vector3 TransformDirection(Vector3 local)
    {
        var m = WorldMatrix();
        m.Translation = Vector3.Zero;
        var v = Vector3.Transform(local, m);
        return v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.UnitY;
    }

    public Vector3 FaceNormalLocal(int faceIndex)
    {
        var face = Faces[faceIndex];
        if (face.Length < 3) return Vector3.UnitY;
        // Newell's method: robust for n-gons.
        var n = Vector3.Zero;
        for (var i = 0; i < face.Length; i++)
        {
            var a = Vertices[face[i]];
            var b = Vertices[face[(i + 1) % face.Length]];
            n.X += (a.Y - b.Y) * (a.Z + b.Z);
            n.Y += (a.Z - b.Z) * (a.X + b.X);
            n.Z += (a.X - b.X) * (a.Y + b.Y);
        }
        return n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
    }

    public Vector3 FaceCenterLocal(int faceIndex)
    {
        var face = Faces[faceIndex];
        var sum = Vector3.Zero;
        foreach (var i in face) sum += Vertices[i];
        return face.Length > 0 ? sum / face.Length : Vector3.Zero;
    }

    /// <summary>Area-weighted vertex normals in local space.</summary>
    public Vector3[] VertexNormalsLocal()
    {
        var normals = new Vector3[Vertices.Count];
        for (var f = 0; f < Faces.Count; f++)
        {
            var face = Faces[f];
            if (face.Length < 3) continue;
            var n = Vector3.Cross(
                Vertices[face[1]] - Vertices[face[0]],
                Vertices[face[2]] - Vertices[face[0]]);
            foreach (var i in face) normals[i] += n;
        }
        for (var i = 0; i < normals.Length; i++)
            normals[i] = normals[i].LengthSquared() > 1e-12f
                ? Vector3.Normalize(normals[i])
                : Vector3.UnitY;
        return normals;
    }

    public (Vector3 Min, Vector3 Max) BoundsWorld()
    {
        var evaluated = ModifierEvaluation.Evaluate(this);
        if (evaluated.Vertices.Count == 0) return (Position, Position);
        var m = WorldMatrix();
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var v in evaluated.Vertices)
        {
            var w = Vector3.Transform(v, m);
            min = Vector3.Min(min, w);
            max = Vector3.Max(max, w);
        }
        return (min, max);
    }

    public Vector3 CenterWorld()
    {
        var (min, max) = BoundsWorld();
        return (min + max) * 0.5f;
    }

    /// <summary>Unique undirected edges as (min, max) vertex index pairs.</summary>
    public List<(int A, int B)> GetEdges()
    {
        var set = new HashSet<(int, int)>();
        var edges = new List<(int, int)>();
        foreach (var face in Faces)
        {
            for (var i = 0; i < face.Length; i++)
            {
                var a = face[i];
                var b = face[(i + 1) % face.Length];
                var key = a < b ? (a, b) : (b, a);
                if (set.Add(key)) edges.Add(key);
            }
        }
        return edges;
    }

    /// <summary>Evaluated triangle count (modifiers included).</summary>
    public int TriangleCount => ModifierEvaluation.Evaluate(this).TriangleCount;
}

public sealed class SceneDocument
{
    public string Name { get; set; } = "Untitled";
    public List<MeshObject> Objects { get; set; } = new();

    public SceneDocument Clone() => new()
    {
        Name = Name,
        Objects = Objects.Select(o => o.Clone()).ToList(),
    };

    public MeshObject? Find(Guid id) => Objects.FirstOrDefault(o => o.Id == id);

    public string UniqueName(string baseName)
    {
        if (Objects.All(o => o.Name != baseName)) return baseName;
        for (var i = 1; ; i++)
        {
            var candidate = $"{baseName}{i}";
            if (Objects.All(o => o.Name != candidate)) return candidate;
        }
    }
}

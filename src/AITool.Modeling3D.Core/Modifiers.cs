using System.Numerics;

namespace AITool.Modeling3D.Core;

/// <summary>
/// Non-destructive modifier stack (Blender-style). Modifiers are evaluated
/// in order on top of the base mesh; editing always works on the base mesh,
/// while rendering, polygon counts and FBX export use the evaluated mesh.
/// </summary>
public abstract class MeshModifier
{
    public string Name { get; set; } = "Modifier";
    public bool Enabled { get; set; } = true;

    public abstract string TypeId { get; }
    public abstract MeshModifier Clone();

    /// <summary>Applies this modifier to a mesh, returning the result.</summary>
    public abstract EvaluatedMesh Apply(EvaluatedMesh input);
}

/// <summary>Geometry after modifier evaluation (local space).</summary>
public sealed class EvaluatedMesh
{
    public List<Vector3> Vertices { get; set; } = new();
    public List<int[]> Faces { get; set; } = new();
    public List<Vector2> Uvs { get; set; } = new();

    /// <summary>Per-face material slot index (parallel to Faces).</summary>
    public List<int> FaceMaterialSlots { get; set; } = new();

    public int TriangleCount => Faces.Sum(f => Math.Max(0, f.Length - 2));

    public EvaluatedMesh Clone() => new()
    {
        Vertices = new List<Vector3>(Vertices),
        Faces = Faces.Select(f => (int[])f.Clone()).ToList(),
        Uvs = new List<Vector2>(Uvs),
        FaceMaterialSlots = new List<int>(FaceMaterialSlots),
    };

    public Vector3 FaceNormal(int faceIndex)
    {
        var face = Faces[faceIndex];
        if (face.Length < 3) return Vector3.UnitY;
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

    /// <summary>Area-weighted vertex normals in local space.</summary>
    public Vector3[] VertexNormals()
    {
        var normals = new Vector3[Vertices.Count];
        foreach (var face in Faces)
        {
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
}

/// <summary>
/// Mirror modifier: reflects the mesh across the plane through the object
/// origin perpendicular to the chosen local axis (Blender's default mirror
/// setup), merging vertices that land on the plane.
/// </summary>
public sealed class MirrorModifier : MeshModifier
{
    public MirrorModifier() => Name = "ミラー";

    public override string TypeId => "mirror";

    /// <summary>Mirror axis (local space). The plane passes the origin.</summary>
    public Axis MirrorAxis { get; set; } = Axis.X;

    /// <summary>Weld mirrored vertices that coincide with originals.</summary>
    public bool Merge { get; set; } = true;

    /// <summary>Merge distance in meters.</summary>
    public float MergeDistance { get; set; } = 0.001f;

    public override MeshModifier Clone() => new MirrorModifier
    {
        Name = Name,
        Enabled = Enabled,
        MirrorAxis = MirrorAxis,
        Merge = Merge,
        MergeDistance = MergeDistance,
    };

    public override EvaluatedMesh Apply(EvaluatedMesh input)
    {
        var result = input.Clone();
        var offset = result.Vertices.Count;
        var axis = MirrorAxis == Axis.None ? Axis.X : MirrorAxis;

        Vector3 Reflect(Vector3 v) => axis switch
        {
            Axis.Y => new Vector3(v.X, -v.Y, v.Z),
            Axis.Z => new Vector3(v.X, v.Y, -v.Z),
            _ => new Vector3(-v.X, v.Y, v.Z),
        };

        foreach (var v in input.Vertices) result.Vertices.Add(Reflect(v));
        for (var i = 0; i < input.Vertices.Count; i++)
            result.Uvs.Add(i < input.Uvs.Count ? input.Uvs[i] : Vector2.Zero);
        for (var i = 0; i < input.Faces.Count; i++)
        {
            // Reflection flips handedness: reverse winding so the
            // mirrored faces keep outward normals.
            var mirrored = input.Faces[i]
                .Select(v => v + offset).Reverse().ToArray();
            result.Faces.Add(mirrored);
            result.FaceMaterialSlots.Add(
                i < input.FaceMaterialSlots.Count
                    ? input.FaceMaterialSlots[i] : 0);
        }

        if (Merge && MergeDistance > 0)
            Weld(result, MergeDistance);
        return result;
    }

    private static void Weld(EvaluatedMesh mesh, float distance)
    {
        var remap = new int[mesh.Vertices.Count];
        var kept = new List<Vector3>();
        var keptUvs = new List<Vector2>();
        var cell = Math.Max(distance, 1e-6f);
        var buckets = new Dictionary<(int, int, int), List<int>>();
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            var v = mesh.Vertices[i];
            var key = ((int)MathF.Floor(v.X / cell),
                       (int)MathF.Floor(v.Y / cell),
                       (int)MathF.Floor(v.Z / cell));
            var found = -1;
            for (var dx = -1; dx <= 1 && found < 0; dx++)
            for (var dy = -1; dy <= 1 && found < 0; dy++)
            for (var dz = -1; dz <= 1 && found < 0; dz++)
            {
                if (!buckets.TryGetValue(
                        (key.Item1 + dx, key.Item2 + dy, key.Item3 + dz),
                        out var bucket)) continue;
                foreach (var candidate in bucket)
                {
                    if (Vector3.DistanceSquared(kept[candidate], v) <=
                        distance * distance)
                    {
                        found = candidate;
                        break;
                    }
                }
            }
            if (found < 0)
            {
                found = kept.Count;
                kept.Add(v);
                keptUvs.Add(i < mesh.Uvs.Count ? mesh.Uvs[i] : Vector2.Zero);
                if (!buckets.TryGetValue(key, out var bucket))
                    buckets[key] = bucket = new List<int>();
                bucket.Add(found);
            }
            remap[i] = found;
        }

        mesh.Vertices = kept;
        mesh.Uvs = keptUvs;
        var faces = new List<int[]>();
        var slots = new List<int>();
        for (var faceIndex = 0; faceIndex < mesh.Faces.Count; faceIndex++)
        {
            var face = mesh.Faces[faceIndex];
            var mapped = new List<int>();
            foreach (var i in face)
            {
                var m = remap[i];
                if (mapped.Count == 0 || mapped[^1] != m) mapped.Add(m);
            }
            if (mapped.Count > 1 && mapped[0] == mapped[^1])
                mapped.RemoveAt(mapped.Count - 1);
            if (mapped.Count >= 3)
            {
                faces.Add(mapped.ToArray());
                slots.Add(faceIndex < mesh.FaceMaterialSlots.Count
                    ? mesh.FaceMaterialSlots[faceIndex] : 0);
            }
        }
        mesh.Faces = faces;
        mesh.FaceMaterialSlots = slots;
    }
}

/// <summary>
/// Smooth modifier (Blender's Smooth): Laplacian smoothing moving each
/// vertex toward the average of its edge neighbors.
/// </summary>
public sealed class SmoothModifier : MeshModifier
{
    public SmoothModifier() => Name = "スムージング";

    public override string TypeId => "smooth";

    /// <summary>Smoothing strength per iteration (0..1).</summary>
    public float Factor { get; set; } = 0.5f;

    public int Iterations { get; set; } = 1;

    public bool AxisX { get; set; } = true;
    public bool AxisY { get; set; } = true;
    public bool AxisZ { get; set; } = true;

    public override MeshModifier Clone() => new SmoothModifier
    {
        Name = Name,
        Enabled = Enabled,
        Factor = Factor,
        Iterations = Iterations,
        AxisX = AxisX,
        AxisY = AxisY,
        AxisZ = AxisZ,
    };

    public override EvaluatedMesh Apply(EvaluatedMesh input)
    {
        var result = input.Clone();
        var factor = Math.Clamp(Factor, 0f, 1f);
        var iterations = Math.Clamp(Iterations, 0, 1000);
        if (factor <= 0 || iterations == 0) return result;

        var neighbors = new List<HashSet<int>>();
        for (var i = 0; i < result.Vertices.Count; i++)
            neighbors.Add(new HashSet<int>());
        foreach (var (a, b) in result.GetEdges())
        {
            if (a < neighbors.Count && b < neighbors.Count)
            {
                neighbors[a].Add(b);
                neighbors[b].Add(a);
            }
        }

        for (var iteration = 0; iteration < iterations; iteration++)
        {
            var next = new List<Vector3>(result.Vertices);
            for (var i = 0; i < result.Vertices.Count; i++)
            {
                if (neighbors[i].Count == 0) continue;
                var average = Vector3.Zero;
                foreach (var neighbor in neighbors[i])
                    average += result.Vertices[neighbor];
                average /= neighbors[i].Count;
                var moved = Vector3.Lerp(result.Vertices[i], average, factor);
                next[i] = new Vector3(
                    AxisX ? moved.X : result.Vertices[i].X,
                    AxisY ? moved.Y : result.Vertices[i].Y,
                    AxisZ ? moved.Z : result.Vertices[i].Z);
            }
            result.Vertices = next;
        }
        return result;
    }
}

public static class ModifierEvaluation
{
    /// <summary>Evaluates the object's modifier stack over its base mesh.</summary>
    public static EvaluatedMesh Evaluate(MeshObject obj)
    {
        var mesh = new EvaluatedMesh
        {
            Vertices = new List<Vector3>(obj.Vertices),
            Faces = obj.Faces.Select(f => (int[])f.Clone()).ToList(),
            Uvs = new List<Vector2>(obj.Uvs),
            FaceMaterialSlots = obj.Faces
                .Select((_, i) => obj.FaceSlot(i)).ToList(),
        };
        foreach (var modifier in obj.Modifiers)
        {
            if (modifier.Enabled) mesh = modifier.Apply(mesh);
        }
        return mesh;
    }

    /// <summary>Bakes one modifier into the base mesh and removes it.</summary>
    public static void ApplyToBase(MeshObject obj, MeshModifier modifier)
    {
        var index = obj.Modifiers.IndexOf(modifier);
        if (index < 0) return;
        // Evaluate up to and including this modifier, then bake.
        var mesh = new EvaluatedMesh
        {
            Vertices = new List<Vector3>(obj.Vertices),
            Faces = obj.Faces.Select(f => (int[])f.Clone()).ToList(),
            Uvs = new List<Vector2>(obj.Uvs),
            FaceMaterialSlots = obj.Faces
                .Select((_, i) => obj.FaceSlot(i)).ToList(),
        };
        for (var i = 0; i <= index; i++)
        {
            if (obj.Modifiers[i].Enabled || i == index)
                mesh = obj.Modifiers[i].Apply(mesh);
        }
        obj.Vertices = mesh.Vertices;
        obj.Faces = mesh.Faces;
        obj.Uvs = mesh.Uvs;
        obj.FaceMaterialSlots = mesh.FaceMaterialSlots;
        obj.Modifiers.RemoveRange(0, index + 1);
    }
}

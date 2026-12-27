using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AITool.Modeling3D.Core;

/// <summary>
/// Native project format (.ai3d): JSON that preserves objects, transforms,
/// materials and component-level mesh data exactly. FBX remains the
/// interchange format; this is for work in progress.
/// </summary>
public static class ProjectFile
{
    public const string Extension = ".ai3d";

    private sealed class ProjectDto
    {
        public int Version { get; set; } = 1;
        public string Name { get; set; } = "Untitled";
        public List<ObjectDto> Objects { get; set; } = new();
    }

    private sealed class ObjectDto
    {
        public string Name { get; set; } = "Mesh";
        public float[] Position { get; set; } = { 0, 0, 0 };
        public float[] RotationDegrees { get; set; } = { 0, 0, 0 };
        public float[] Scale { get; set; } = { 1, 1, 1 };
        public List<float[]> Vertices { get; set; } = new();
        public List<int[]> Faces { get; set; } = new();
        public List<float[]> Uvs { get; set; } = new();
        public string MaterialName { get; set; } = "Material";
        public double[] MaterialColor { get; set; } = { 0.8, 0.8, 0.8 };
        public bool Visible { get; set; } = true;
        public bool SmoothShading { get; set; }
        public bool Locked { get; set; }
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string SaveToString(SceneDocument scene)
    {
        var dto = new ProjectDto
        {
            Name = scene.Name,
            Objects = scene.Objects.Select(o => new ObjectDto
            {
                Name = o.Name,
                Position = new[] { o.Position.X, o.Position.Y, o.Position.Z },
                RotationDegrees = new[]
                    { o.RotationDegrees.X, o.RotationDegrees.Y, o.RotationDegrees.Z },
                Scale = new[] { o.Scale.X, o.Scale.Y, o.Scale.Z },
                Vertices = o.Vertices.Select(v => new[] { v.X, v.Y, v.Z }).ToList(),
                Faces = o.Faces.Select(f => (int[])f.Clone()).ToList(),
                Uvs = o.Uvs.Select(uv => new[] { uv.X, uv.Y }).ToList(),
                MaterialName = o.Material.Name,
                MaterialColor = new[] { o.Material.R, o.Material.G, o.Material.B },
                Visible = o.Visible,
                SmoothShading = o.SmoothShading,
                Locked = o.Locked,
            }).ToList(),
        };
        return JsonSerializer.Serialize(dto, Options);
    }

    public static SceneDocument LoadFromString(string json)
    {
        var dto = JsonSerializer.Deserialize<ProjectDto>(json, Options)
            ?? throw new InvalidDataException("プロジェクトファイルを読み込めませんでした。");
        var scene = new SceneDocument { Name = dto.Name };
        foreach (var o in dto.Objects)
        {
            scene.Objects.Add(new MeshObject
            {
                Name = o.Name,
                Position = ToVector3(o.Position, Vector3.Zero),
                RotationDegrees = ToVector3(o.RotationDegrees, Vector3.Zero),
                Scale = ToVector3(o.Scale, Vector3.One),
                Vertices = o.Vertices.Select(v => ToVector3(v, Vector3.Zero)).ToList(),
                Faces = o.Faces.Select(f => (int[])f.Clone()).ToList(),
                Uvs = o.Uvs.Select(uv => uv.Length >= 2
                    ? new Vector2(uv[0], uv[1]) : Vector2.Zero).ToList(),
                Material = new MaterialDef
                {
                    Name = o.MaterialName,
                    R = o.MaterialColor.ElementAtOrDefault(0),
                    G = o.MaterialColor.ElementAtOrDefault(1),
                    B = o.MaterialColor.ElementAtOrDefault(2),
                },
                Visible = o.Visible,
                SmoothShading = o.SmoothShading,
                Locked = o.Locked,
            });
        }
        return scene;
    }

    private static Vector3 ToVector3(float[] values, Vector3 fallback) =>
        values.Length >= 3 ? new Vector3(values[0], values[1], values[2]) : fallback;
}

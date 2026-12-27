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
        public List<MaterialDto> Materials { get; set; } = new();
    }

    private sealed class MaterialDto
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "Material";
        public double[] Color { get; set; } = { 0.8, 0.8, 0.8 };
    }

    private sealed class ObjectDto
    {
        public string Id { get; set; } = "";
        public string? ParentId { get; set; }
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
        public List<ModifierDto> Modifiers { get; set; } = new();
        public List<string> MaterialSlots { get; set; } = new();
        public List<int> FaceMaterialSlots { get; set; } = new();
    }

    private sealed class ModifierDto
    {
        public string Type { get; set; } = "";
        public string Name { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public string Axis { get; set; } = "X";
        public bool Merge { get; set; } = true;
        public float MergeDistance { get; set; } = 0.001f;
        public float Factor { get; set; } = 0.5f;
        public int Iterations { get; set; } = 1;
        public bool AxisX { get; set; } = true;
        public bool AxisY { get; set; } = true;
        public bool AxisZ { get; set; } = true;
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string SaveToString(SceneDocument scene)
    {
        scene.EnsureMaterials();
        var dto = new ProjectDto
        {
            Name = scene.Name,
            Materials = scene.Materials.Select(m => new MaterialDto
            {
                Id = m.Id.ToString(),
                Name = m.Name,
                Color = new[] { m.R, m.G, m.B },
            }).ToList(),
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
                Id = o.Id.ToString(),
                ParentId = o.ParentId?.ToString(),
                Modifiers = o.Modifiers.Select(ToDto).ToList(),
                MaterialSlots = o.MaterialSlots
                    .Select(id => id.ToString()).ToList(),
                FaceMaterialSlots = new List<int>(o.FaceMaterialSlots),
            }).ToList(),
        };
        return JsonSerializer.Serialize(dto, Options);
    }

    public static SceneDocument LoadFromString(string json)
    {
        var dto = JsonSerializer.Deserialize<ProjectDto>(json, Options)
            ?? throw new InvalidDataException("プロジェクトファイルを読み込めませんでした。");
        var scene = new SceneDocument
        {
            Name = dto.Name,
            Materials = dto.Materials.Select(m => new MaterialDef
            {
                Id = Guid.TryParse(m.Id, out var id) ? id : Guid.NewGuid(),
                Name = m.Name,
                R = m.Color.ElementAtOrDefault(0),
                G = m.Color.ElementAtOrDefault(1),
                B = m.Color.ElementAtOrDefault(2),
            }).ToList(),
        };
        foreach (var o in dto.Objects)
        {
            scene.Objects.Add(new MeshObject
            {
                Id = Guid.TryParse(o.Id, out var objectId)
                    ? objectId : Guid.NewGuid(),
                ParentId = Guid.TryParse(o.ParentId, out var parentId)
                    ? parentId : null,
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
                Modifiers = o.Modifiers.Select(FromDto)
                    .Where(m => m != null).Cast<MeshModifier>().ToList(),
                MaterialSlots = o.MaterialSlots
                    .Select(id => Guid.TryParse(id, out var guid)
                        ? guid : Guid.Empty)
                    .Where(guid => guid != Guid.Empty).ToList(),
                FaceMaterialSlots = new List<int>(o.FaceMaterialSlots),
            });
        }
        scene.EnsureMaterials();
        return scene;
    }

    private static ModifierDto ToDto(MeshModifier modifier) => modifier switch
    {
        MirrorModifier mirror => new ModifierDto
        {
            Type = mirror.TypeId,
            Name = mirror.Name,
            Enabled = mirror.Enabled,
            Axis = mirror.MirrorAxis.ToString(),
            Merge = mirror.Merge,
            MergeDistance = mirror.MergeDistance,
        },
        SmoothModifier smooth => new ModifierDto
        {
            Type = smooth.TypeId,
            Name = smooth.Name,
            Enabled = smooth.Enabled,
            Factor = smooth.Factor,
            Iterations = smooth.Iterations,
            AxisX = smooth.AxisX,
            AxisY = smooth.AxisY,
            AxisZ = smooth.AxisZ,
        },
        _ => new ModifierDto
        {
            Type = modifier.TypeId,
            Name = modifier.Name,
            Enabled = modifier.Enabled,
        },
    };

    private static MeshModifier? FromDto(ModifierDto dto) => dto.Type switch
    {
        "mirror" => new MirrorModifier
        {
            Name = string.IsNullOrEmpty(dto.Name) ? "ミラー" : dto.Name,
            Enabled = dto.Enabled,
            MirrorAxis = Enum.TryParse<Axis>(dto.Axis, out var axis)
                ? axis : Axis.X,
            Merge = dto.Merge,
            MergeDistance = dto.MergeDistance,
        },
        "smooth" => new SmoothModifier
        {
            Name = string.IsNullOrEmpty(dto.Name) ? "スムージング" : dto.Name,
            Enabled = dto.Enabled,
            Factor = dto.Factor,
            Iterations = dto.Iterations,
            AxisX = dto.AxisX,
            AxisY = dto.AxisY,
            AxisZ = dto.AxisZ,
        },
        _ => null,
    };

    private static Vector3 ToVector3(float[] values, Vector3 fallback) =>
        values.Length >= 3 ? new Vector3(values[0], values[1], values[2]) : fallback;
}

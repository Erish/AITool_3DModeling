using System.Globalization;
using System.Numerics;
using System.Text;

namespace AITool.Modeling3D.Core;

/// <summary>
/// FBX 7.4 interchange.
///
/// Internal scene coordinates are Unity-style (left-handed, Y-up, +Z forward,
/// meters). FBX files are written in the usual FBX/Maya axis convention
/// (Y-up, +Z toward the viewer, UnitScaleFactor 100 = meters), converting
/// with a Z mirror and reversed polygon winding, so that importing the file
/// into Unity (which mirrors back) or Maya/Blender preserves orientation.
///
/// Export: binary (default, Unity-compatible) or ASCII.
/// Import: binary (including zlib-compressed arrays) and ASCII.
/// Imported content: mesh geometry, polygon faces, UVs, materials and model
/// transforms. Skinning, animation, cameras and lights are not imported;
/// models under a transformed parent have the parent transform baked in.
/// </summary>
/// <summary>Options for FBX export (settings screen).</summary>
public sealed class FbxExportOptions
{
    /// <summary>Uniform scale applied to vertices and positions.</summary>
    public double Scale { get; set; } = 1.0;

    /// <summary>Bake the modifier stack into the exported geometry.</summary>
    public bool ApplyModifiers { get; set; } = true;

    /// <summary>Export hidden objects too (with Visibility 0).</summary>
    public bool IncludeHiddenObjects { get; set; }

    /// <summary>Triangulate polygon faces on export.</summary>
    public bool Triangulate { get; set; }
}

public static class Fbx
{
    internal sealed class Node
    {
        public string Name { get; }
        public List<object> Props { get; } = new();
        public List<Node> Children { get; } = new();

        public Node(string name, params object[] props)
        {
            Name = name;
            Props.AddRange(props);
        }

        public Node Add(Node child)
        {
            Children.Add(child);
            return child;
        }

        public Node? Find(string name) => Children.FirstOrDefault(c => c.Name == name);
        public IEnumerable<Node> FindAll(string name) => Children.Where(c => c.Name == name);
    }

    // ---------- export ----------

    public static byte[] ExportBinary(SceneDocument scene,
        FbxExportOptions? options = null) =>
        FbxBinaryWriter.Write(BuildTree(scene, options ?? new()));

    public static string ExportAscii(SceneDocument scene,
        FbxExportOptions? options = null) =>
        FbxAsciiWriter.Write(BuildTree(scene, options ?? new()));

    private static List<Node> BuildTree(SceneDocument scene,
        FbxExportOptions options)
    {
        var exportObjects = scene.Objects
            .Where(o => options.IncludeHiddenObjects || o.Visible)
            .ToList();
        var roots = new List<Node>();

        var header = new Node("FBXHeaderExtension");
        header.Add(new Node("FBXHeaderVersion", 1003));
        header.Add(new Node("FBXVersion", 7400));
        header.Add(new Node("EncryptionType", 0));
        var stamp = header.Add(new Node("CreationTimeStamp"));
        stamp.Add(new Node("Version", 1000));
        stamp.Add(new Node("Year", 1970));
        stamp.Add(new Node("Month", 1));
        stamp.Add(new Node("Day", 1));
        stamp.Add(new Node("Hour", 10));
        stamp.Add(new Node("Minute", 0));
        stamp.Add(new Node("Second", 0));
        stamp.Add(new Node("Millisecond", 0));
        header.Add(new Node("Creator", "AITool 3DModeling"));
        roots.Add(header);

        // FileId matching the fixed timestamp above (same scheme Blender uses).
        roots.Add(new Node("FileId", new byte[]
        {
            0x28, 0xB3, 0x2A, 0xEB, 0xB6, 0x24, 0xCC, 0xC2,
            0xBF, 0xC8, 0xB0, 0x2A, 0xA9, 0x2B, 0xFC, 0xF1,
        }));
        roots.Add(new Node("CreationTime", "1970-01-01 10:00:00:000"));
        roots.Add(new Node("Creator", "AITool 3DModeling"));

        var global = new Node("GlobalSettings");
        global.Add(new Node("Version", 1000));
        var globalProps = global.Add(new Node("Properties70"));
        AddProperty(globalProps, "UpAxis", "int", "Integer", "", 1);
        AddProperty(globalProps, "UpAxisSign", "int", "Integer", "", 1);
        AddProperty(globalProps, "FrontAxis", "int", "Integer", "", 2);
        AddProperty(globalProps, "FrontAxisSign", "int", "Integer", "", 1);
        AddProperty(globalProps, "CoordAxis", "int", "Integer", "", 0);
        AddProperty(globalProps, "CoordAxisSign", "int", "Integer", "", 1);
        AddProperty(globalProps, "UnitScaleFactor", "double", "Number", "", 100.0);
        AddProperty(globalProps, "OriginalUnitScaleFactor", "double", "Number", "", 100.0);
        roots.Add(global);

        scene.EnsureMaterials();
        var materialCount = exportObjects.Sum(
            o => Math.Max(1, o.MaterialSlots.Count));
        var definitions = new Node("Definitions");
        definitions.Add(new Node("Version", 100));
        definitions.Add(new Node("Count",
            exportObjects.Count * 2 + materialCount));
        AddObjectType(definitions, "Geometry", exportObjects.Count);
        AddObjectType(definitions, "Model", exportObjects.Count);
        AddObjectType(definitions, "Material", materialCount);
        roots.Add(definitions);

        var objects = new Node("Objects");
        var connections = new Node("Connections");
        long nextId = 100000;
        foreach (var obj in exportObjects)
        {
            var geometryId = nextId++;
            var modelId = nextId++;
            objects.Add(BuildGeometry(scene, obj, geometryId, options));
            objects.Add(BuildModel(obj, modelId, options));
            connections.Add(new Node("C", "OO", geometryId, modelId));
            // One Material node per slot, in slot order (the geometry's
            // LayerElementMaterial indices refer to this order).
            var slotCount = Math.Max(1, obj.MaterialSlots.Count);
            for (var slot = 0; slot < slotCount; slot++)
            {
                var materialId = nextId++;
                objects.Add(BuildMaterial(scene.SlotMaterial(obj, slot),
                    materialId));
                connections.Add(new Node("C", "OO", materialId, modelId));
            }
            connections.Add(new Node("C", "OO", modelId, 0L));
        }
        roots.Add(objects);
        roots.Add(connections);
        return roots;
    }

    private static void AddObjectType(Node definitions, string type, int count)
    {
        var node = definitions.Add(new Node("ObjectType", type));
        node.Add(new Node("Count", count));
    }

    private static Node BuildGeometry(SceneDocument scene,
        MeshObject obj, long id, FbxExportOptions options)
    {
        var geometry = new Node("Geometry", id, $"Geometry::{obj.Name}", "Mesh");

        // Modifiers are baked into the exported geometry unless the
        // export option turns that off (base mesh is exported then).
        var evaluated = options.ApplyModifiers
            ? ModifierEvaluation.Evaluate(obj)
            : new EvaluatedMesh
            {
                Vertices = new List<Vector3>(obj.Vertices),
                Faces = obj.Faces.Select(f => (int[])f.Clone()).ToList(),
                Uvs = new List<Vector2>(obj.Uvs),
                FaceMaterialSlots = obj.Faces
                    .Select((_, i) => obj.FaceSlot(i)).ToList(),
            };
        if (options.Triangulate)
        {
            var triangles = new List<int[]>();
            var triangleSlots = new List<int>();
            for (var i = 0; i < evaluated.Faces.Count; i++)
            {
                var face = evaluated.Faces[i];
                for (var t = 1; t + 1 < face.Length; t++)
                {
                    triangles.Add(new[] { face[0], face[t], face[t + 1] });
                    triangleSlots.Add(i < evaluated.FaceMaterialSlots.Count
                        ? evaluated.FaceMaterialSlots[i] : 0);
                }
            }
            evaluated.Faces = triangles;
            evaluated.FaceMaterialSlots = triangleSlots;
        }
        var vertices = new double[evaluated.Vertices.Count * 3];
        for (var i = 0; i < evaluated.Vertices.Count; i++)
        {
            var v = Mirror(evaluated.Vertices[i]);
            vertices[i * 3] = v.X * options.Scale;
            vertices[i * 3 + 1] = v.Y * options.Scale;
            vertices[i * 3 + 2] = v.Z * options.Scale;
        }
        geometry.Add(new Node("Vertices", vertices));

        // Reversed winding compensates the Z mirror.
        var polygonIndices = new List<int>();
        var normals = new List<double>();
        var uvs = new List<double>();
        var vertexNormals = evaluated.VertexNormals();
        for (var faceIndex = 0; faceIndex < evaluated.Faces.Count; faceIndex++)
        {
            var face = evaluated.Faces[faceIndex];
            var faceNormal = evaluated.FaceNormal(faceIndex);
            for (var i = face.Length - 1; i >= 0; i--)
            {
                var index = face[i];
                polygonIndices.Add(i == 0 ? ~index : index);
                var n = Mirror(obj.SmoothShading ? vertexNormals[index] : faceNormal);
                normals.Add(n.X);
                normals.Add(n.Y);
                normals.Add(n.Z);
                var uv = index < evaluated.Uvs.Count ? evaluated.Uvs[index] : Vector2.Zero;
                uvs.Add(uv.X);
                uvs.Add(uv.Y);
            }
        }
        geometry.Add(new Node("PolygonVertexIndex", polygonIndices.ToArray()));

        var normalLayer = geometry.Add(new Node("LayerElementNormal", 0));
        normalLayer.Add(new Node("Version", 101));
        normalLayer.Add(new Node("Name", ""));
        normalLayer.Add(new Node("MappingInformationType", "ByPolygonVertex"));
        normalLayer.Add(new Node("ReferenceInformationType", "Direct"));
        normalLayer.Add(new Node("Normals", normals.ToArray()));

        var uvLayer = geometry.Add(new Node("LayerElementUV", 0));
        uvLayer.Add(new Node("Version", 101));
        uvLayer.Add(new Node("Name", "UVMap"));
        uvLayer.Add(new Node("MappingInformationType", "ByPolygonVertex"));
        uvLayer.Add(new Node("ReferenceInformationType", "Direct"));
        uvLayer.Add(new Node("UV", uvs.ToArray()));

        var materialLayer = geometry.Add(new Node("LayerElementMaterial", 0));
        materialLayer.Add(new Node("Version", 101));
        materialLayer.Add(new Node("Name", ""));
        if (obj.MaterialSlots.Count <= 1)
        {
            materialLayer.Add(new Node("MappingInformationType", "AllSame"));
            materialLayer.Add(new Node("ReferenceInformationType", "IndexToDirect"));
            materialLayer.Add(new Node("Materials", new[] { 0 }));
        }
        else
        {
            materialLayer.Add(new Node("MappingInformationType", "ByPolygon"));
            materialLayer.Add(new Node("ReferenceInformationType", "IndexToDirect"));
            materialLayer.Add(new Node("Materials", evaluated.Faces
                .Select((_, i) => i < evaluated.FaceMaterialSlots.Count
                    ? Math.Clamp(evaluated.FaceMaterialSlots[i], 0,
                        obj.MaterialSlots.Count - 1)
                    : 0)
                .ToArray()));
        }

        var layer = geometry.Add(new Node("Layer", 0));
        layer.Add(new Node("Version", 100));
        AddLayerElement(layer, "LayerElementNormal");
        AddLayerElement(layer, "LayerElementUV");
        AddLayerElement(layer, "LayerElementMaterial");
        return geometry;
    }

    private static void AddLayerElement(Node layer, string type)
    {
        var element = layer.Add(new Node("LayerElement"));
        element.Add(new Node("Type", type));
        element.Add(new Node("TypedIndex", 0));
    }

    private static Node BuildModel(MeshObject obj, long id,
        FbxExportOptions options)
    {
        var model = new Node("Model", id, $"Model::{obj.Name}", "Mesh");
        model.Add(new Node("Version", 232));
        var props = model.Add(new Node("Properties70"));
        AddProperty(props, "RotationOrder", "enum", "", "", 0);
        var position = Mirror(obj.Position);
        AddProperty(props, "Lcl Translation", "Lcl Translation", "", "A",
            position.X * options.Scale, position.Y * options.Scale,
            position.Z * options.Scale);
        var rotation = UnityEulerToFbxEuler(obj.RotationDegrees);
        AddProperty(props, "Lcl Rotation", "Lcl Rotation", "", "A",
            rotation.X, rotation.Y, rotation.Z);
        AddProperty(props, "Lcl Scaling", "Lcl Scaling", "", "A",
            (double)obj.Scale.X, obj.Scale.Y, obj.Scale.Z);
        AddProperty(props, "Visibility", "Visibility", "", "A", obj.Visible ? 1.0 : 0.0);
        model.Add(new Node("Shading", true));
        model.Add(new Node("Culling", "CullingOff"));
        return model;
    }

    private static Node BuildMaterial(MaterialDef def, long id)
    {
        var material = new Node("Material", id, $"Material::{def.Name}", "");
        material.Add(new Node("Version", 102));
        material.Add(new Node("ShadingModel", "phong"));
        material.Add(new Node("MultiLayer", 0));
        var props = material.Add(new Node("Properties70"));
        AddProperty(props, "DiffuseColor", "Color", "", "A",
            def.R, def.G, def.B);
        AddProperty(props, "DiffuseFactor", "Number", "", "A", 1.0);
        return material;
    }

    internal static void AddProperty(Node properties70, string name, string type,
        string label, string flags, params object[] values)
    {
        var p = new Node("P", name, type, label, flags);
        p.Props.AddRange(values);
        properties70.Add(p);
    }

    /// <summary>Unity (left-handed, +Z forward) to FBX/Maya (+Z toward viewer).</summary>
    internal static Vector3 Mirror(Vector3 v) => new(v.X, v.Y, -v.Z);

    // ---------- rotation conversion ----------
    // Unity Euler: R = Ry * Rx * Rz (applied Z, X, Y).
    // FBX/Maya XYZ Euler: R = Rz * Ry * Rx.
    // Mirroring Z maps R to M * R * M with M = diag(1, 1, -1).

    public static Vector3 UnityEulerToFbxEuler(Vector3 degrees)
    {
        var r = MirrorMatrix(UnityEulerToMatrix(degrees));
        return FbxMatrixToEuler(r);
    }

    public static Vector3 FbxEulerToUnityEuler(Vector3 degrees)
    {
        var r = MirrorMatrix(FbxEulerToMatrix(degrees));
        return UnityMatrixToEuler(r);
    }

    private static double[,] UnityEulerToMatrix(Vector3 degrees)
    {
        var x = DegToRad(degrees.X);
        var y = DegToRad(degrees.Y);
        var z = DegToRad(degrees.Z);
        double cx = Math.Cos(x), sx = Math.Sin(x);
        double cy = Math.Cos(y), sy = Math.Sin(y);
        double cz = Math.Cos(z), sz = Math.Sin(z);
        return new[,]
        {
            { cy * cz + sy * sx * sz, -cy * sz + sy * sx * cz, sy * cx },
            { cx * sz, cx * cz, -sx },
            { -sy * cz + cy * sx * sz, sy * sz + cy * sx * cz, cy * cx },
        };
    }

    private static double[,] FbxEulerToMatrix(Vector3 degrees)
    {
        var x = DegToRad(degrees.X);
        var y = DegToRad(degrees.Y);
        var z = DegToRad(degrees.Z);
        double cx = Math.Cos(x), sx = Math.Sin(x);
        double cy = Math.Cos(y), sy = Math.Sin(y);
        double cz = Math.Cos(z), sz = Math.Sin(z);
        return new[,]
        {
            { cz * cy, cz * sy * sx - sz * cx, cz * sy * cx + sz * sx },
            { sz * cy, sz * sy * sx + cz * cx, sz * sy * cx - cz * sx },
            { -sy, cy * sx, cy * cx },
        };
    }

    private static double[,] MirrorMatrix(double[,] r)
    {
        var result = (double[,])r.Clone();
        // Flip sign where exactly one index is the Z axis (2).
        result[0, 2] = -result[0, 2];
        result[1, 2] = -result[1, 2];
        result[2, 0] = -result[2, 0];
        result[2, 1] = -result[2, 1];
        return result;
    }

    private static Vector3 UnityMatrixToEuler(double[,] r)
    {
        var sx = Math.Clamp(-r[1, 2], -1, 1);
        var x = Math.Asin(sx);
        double y, z;
        if (Math.Abs(Math.Cos(x)) > 1e-6)
        {
            z = Math.Atan2(r[1, 0], r[1, 1]);
            y = Math.Atan2(r[0, 2], r[2, 2]);
        }
        else
        {
            z = 0;
            y = Math.Atan2(-r[2, 0], r[0, 0]);
        }
        return new Vector3(RadToDeg(x), RadToDeg(y), RadToDeg(z));
    }

    private static Vector3 FbxMatrixToEuler(double[,] r)
    {
        var sy = Math.Clamp(-r[2, 0], -1, 1);
        var y = Math.Asin(sy);
        double x, z;
        if (Math.Abs(Math.Cos(y)) > 1e-6)
        {
            x = Math.Atan2(r[2, 1], r[2, 2]);
            z = Math.Atan2(r[1, 0], r[0, 0]);
        }
        else
        {
            z = 0;
            x = Math.Atan2(Math.Sign(sy) * r[0, 1], Math.Sign(sy) * r[0, 2]);
        }
        return new Vector3(RadToDeg(x), RadToDeg(y), RadToDeg(z));
    }

    private static double DegToRad(double degrees) => degrees * Math.PI / 180.0;
    private static float RadToDeg(double radians) => (float)(radians * 180.0 / Math.PI);

    // ---------- ASCII writer ----------

    private static class FbxAsciiWriter
    {
        public static string Write(List<Node> roots)
        {
            var sb = new StringBuilder();
            sb.AppendLine("; FBX 7.4.0 project file");
            sb.AppendLine("; Created by AITool 3DModeling");
            sb.AppendLine();
            foreach (var root in roots) WriteNode(sb, root, 0);
            return sb.ToString();
        }

        private static void WriteNode(StringBuilder sb, Node node, int depth)
        {
            var indent = new string('\t', depth);
            if (node.Props.Count == 1 && node.Props[0] is Array array)
            {
                sb.AppendLine($"{indent}{node.Name}: *{array.Length} {{");
                sb.Append($"{indent}\ta: ");
                var values = array.Cast<object>()
                    .Select(v => FormatValue(v, ascii: true)).ToList();
                for (var i = 0; i < values.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                        if (i % 12 == 0) sb.Append($"\n{indent}\t");
                    }
                    sb.Append(values[i]);
                }
                sb.AppendLine();
                sb.AppendLine($"{indent}}}");
                return;
            }

            var props = string.Join(", ", node.Props.Select(p => FormatValue(p, ascii: true)));
            if (node.Children.Count == 0)
            {
                sb.AppendLine(props.Length > 0
                    ? $"{indent}{node.Name}: {props}"
                    : $"{indent}{node.Name}:");
                return;
            }
            sb.AppendLine(props.Length > 0
                ? $"{indent}{node.Name}: {props} {{"
                : $"{indent}{node.Name}:  {{");
            foreach (var child in node.Children) WriteNode(sb, child, depth + 1);
            sb.AppendLine($"{indent}}}");
        }

        internal static string FormatValue(object value, bool ascii) => value switch
        {
            string s => $"\"{s.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"",
            bool b => b ? "1" : "0",
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            float f => f.ToString("R", CultureInfo.InvariantCulture),
            byte[] => "\"\"", // raw FileId has no ASCII form here; omitted content
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
        };
    }

    // ---------- binary writer (FBX 7400) ----------

    private static class FbxBinaryWriter
    {
        private const int Version = 7400;

        public static byte[] Write(List<Node> roots)
        {
            using var stream = new MemoryStream();
            var magic = Encoding.ASCII.GetBytes("Kaydara FBX Binary  ");
            stream.Write(magic, 0, magic.Length);
            stream.WriteByte(0);
            stream.WriteByte(0x1A);
            stream.WriteByte(0);
            WriteUInt32(stream, Version);

            foreach (var root in roots) WriteNode(stream, root);
            stream.Write(new byte[13], 0, 13); // top-level null record

            // Footer (layout the FBX SDK accepts, as written by Blender).
            var footerId = new byte[]
            {
                0xFA, 0xBC, 0xAB, 0x09, 0xD0, 0xC8, 0xD4, 0x66,
                0xB1, 0x76, 0xFB, 0x83, 0x1C, 0xF7, 0x26, 0x7E,
            };
            stream.Write(footerId, 0, footerId.Length);
            stream.Write(new byte[4], 0, 4);
            var padding = 16 - (int)(stream.Position % 16);
            stream.Write(new byte[padding], 0, padding);
            WriteUInt32(stream, Version);
            stream.Write(new byte[120], 0, 120);
            var footerTail = new byte[]
            {
                0xF8, 0x5A, 0x8C, 0x6A, 0xDE, 0xF5, 0xD9, 0x7E,
                0xEC, 0xE9, 0x0C, 0xE3, 0x75, 0x8F, 0x29, 0x0B,
            };
            stream.Write(footerTail, 0, footerTail.Length);
            return stream.ToArray();
        }

        private static void WriteNode(Stream stream, Node node)
        {
            var start = stream.Position;
            // Header placeholders (3 x uint32), patched after children are written.
            // The 13th header byte is the name length, written next.
            stream.Write(new byte[12], 0, 12);
            var nameBytes = Encoding.UTF8.GetBytes(node.Name);
            stream.WriteByte((byte)nameBytes.Length);
            stream.Write(nameBytes, 0, nameBytes.Length);

            var propsStart = stream.Position;
            foreach (var prop in node.Props) WriteProperty(stream, node, prop);
            var propsLength = stream.Position - propsStart;

            foreach (var child in node.Children) WriteNode(stream, child);
            if (node.Children.Count > 0)
                stream.Write(new byte[13], 0, 13); // null record

            var end = stream.Position;
            stream.Position = start;
            WriteUInt32(stream, (uint)end);
            WriteUInt32(stream, (uint)node.Props.Count);
            WriteUInt32(stream, (uint)propsLength);
            stream.Position = end;
        }

        private static void WriteProperty(Stream stream, Node node, object prop)
        {
            switch (prop)
            {
                case string s:
                {
                    stream.WriteByte((byte)'S');
                    var bytes = Encoding.UTF8.GetBytes(ConvertObjectName(node, s));
                    WriteUInt32(stream, (uint)bytes.Length);
                    stream.Write(bytes, 0, bytes.Length);
                    break;
                }
                case byte[] raw:
                    stream.WriteByte((byte)'R');
                    WriteUInt32(stream, (uint)raw.Length);
                    stream.Write(raw, 0, raw.Length);
                    break;
                case bool b:
                    stream.WriteByte((byte)'C');
                    stream.WriteByte(b ? (byte)1 : (byte)0);
                    break;
                case int i:
                    stream.WriteByte((byte)'I');
                    WriteUInt32(stream, (uint)i);
                    break;
                case long l:
                    stream.WriteByte((byte)'L');
                    WriteUInt64(stream, (ulong)l);
                    break;
                case double d:
                    stream.WriteByte((byte)'D');
                    WriteUInt64(stream, (ulong)BitConverter.DoubleToInt64Bits(d));
                    break;
                case float f:
                    stream.WriteByte((byte)'F');
                    WriteUInt32(stream, (uint)BitConverter.SingleToInt32Bits(f));
                    break;
                case double[] doubles:
                    WriteArrayHeader(stream, 'd', doubles.Length, doubles.Length * 8);
                    foreach (var d in doubles)
                        WriteUInt64(stream, (ulong)BitConverter.DoubleToInt64Bits(d));
                    break;
                case int[] ints:
                    WriteArrayHeader(stream, 'i', ints.Length, ints.Length * 4);
                    foreach (var i in ints) WriteUInt32(stream, (uint)i);
                    break;
                case long[] longs:
                    WriteArrayHeader(stream, 'l', longs.Length, longs.Length * 8);
                    foreach (var l in longs) WriteUInt64(stream, (ulong)l);
                    break;
                case float[] floats:
                    WriteArrayHeader(stream, 'f', floats.Length, floats.Length * 4);
                    foreach (var f in floats)
                        WriteUInt32(stream, (uint)BitConverter.SingleToInt32Bits(f));
                    break;
                default:
                    throw new InvalidOperationException(
                        $"Unsupported FBX property type: {prop.GetType()}");
            }
        }

        private static void WriteArrayHeader(Stream stream, char type, int count, int byteLength)
        {
            stream.WriteByte((byte)type);
            WriteUInt32(stream, (uint)count);
            WriteUInt32(stream, 0); // encoding: uncompressed
            WriteUInt32(stream, (uint)byteLength);
        }

        /// <summary>Binary FBX stores "Model::Cube" as "Cube\0\1Model".</summary>
        private static string ConvertObjectName(Node node, string value)
        {
            var separator = value.IndexOf("::", StringComparison.Ordinal);
            if (separator <= 0) return value;
            var className = value[..separator];
            if (className != node.Name) return value;
            return $"{value[(separator + 2)..]}\0\u0001{className}";
        }

        private static void WriteUInt32(Stream stream, uint value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BitConverter.TryWriteBytes(buffer, value);
            if (!BitConverter.IsLittleEndian) buffer.Reverse();
            stream.Write(buffer);
        }

        private static void WriteUInt64(Stream stream, ulong value)
        {
            Span<byte> buffer = stackalloc byte[8];
            BitConverter.TryWriteBytes(buffer, value);
            if (!BitConverter.IsLittleEndian) buffer.Reverse();
            stream.Write(buffer);
        }
    }

    // ---------- import entry points (parser in FbxImport.cs) ----------

    public static SceneDocument Import(byte[] data)
    {
        if (data.Length >= 21 &&
            Encoding.ASCII.GetString(data, 0, 18) == "Kaydara FBX Binary")
        {
            return FbxImport.FromTree(FbxImport.ParseBinary(data));
        }
        var text = Encoding.UTF8.GetString(data);
        return FbxImport.FromTree(FbxImport.ParseAscii(text));
    }

    public static SceneDocument ImportFromString(string ascii) =>
        FbxImport.FromTree(FbxImport.ParseAscii(ascii));
}

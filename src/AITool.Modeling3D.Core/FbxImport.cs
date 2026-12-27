using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;

using Node = AITool.Modeling3D.Core.Fbx.Node;

namespace AITool.Modeling3D.Core;

/// <summary>FBX binary/ASCII parsers and scene extraction. See <see cref="Fbx"/>.</summary>
internal static class FbxImport
{
    // ---------- scene extraction ----------

    public static SceneDocument FromTree(List<Node> roots)
    {
        var scene = new SceneDocument { Name = "Imported" };

        var unitScale = 0.01; // FBX default: centimeters
        var globalProps = roots.FirstOrDefault(n => n.Name == "GlobalSettings")
            ?.Find("Properties70");
        if (globalProps != null)
        {
            foreach (var p in globalProps.FindAll("P"))
            {
                if (PropString(p, 0) == "UnitScaleFactor" && p.Props.Count > 4)
                    unitScale = ToDouble(p.Props[4]) / 100.0;
            }
        }

        var objects = roots.FirstOrDefault(n => n.Name == "Objects");
        if (objects == null) return scene;

        var geometries = new Dictionary<long, Node>();
        var models = new Dictionary<long, Node>();
        var materials = new Dictionary<long, Node>();
        foreach (var child in objects.Children)
        {
            if (child.Props.Count == 0) continue;
            var id = ToLong(child.Props[0]);
            switch (child.Name)
            {
                case "Geometry": geometries[id] = child; break;
                case "Model": models[id] = child; break;
                case "Material": materials[id] = child; break;
            }
        }

        var geometryOfModel = new Dictionary<long, long>();
        var materialsOfModel = new Dictionary<long, List<long>>();
        var parentOfModel = new Dictionary<long, long>();
        var connections = roots.FirstOrDefault(n => n.Name == "Connections");
        if (connections != null)
        {
            foreach (var c in connections.FindAll("C"))
            {
                if (c.Props.Count < 3) continue;
                var childId = ToLong(c.Props[1]);
                var parentId = ToLong(c.Props[2]);
                if (geometries.ContainsKey(childId) && models.ContainsKey(parentId))
                    geometryOfModel[parentId] = childId;
                else if (materials.ContainsKey(childId) && models.ContainsKey(parentId))
                {
                    // Connection order defines the material slot order.
                    if (!materialsOfModel.TryGetValue(parentId, out var list))
                        materialsOfModel[parentId] = list = new List<long>();
                    list.Add(childId);
                }
                else if (models.ContainsKey(childId) && models.ContainsKey(parentId))
                    parentOfModel[childId] = parentId;
            }
        }

        foreach (var (modelId, model) in models)
        {
            if (!geometryOfModel.TryGetValue(modelId, out var geometryId)) continue;
            var geometry = geometries[geometryId];
            var mesh = ExtractMesh(geometry, unitScale);
            mesh.Name = ObjectName(model, "Mesh");

            var hasParent = parentOfModel.ContainsKey(modelId);
            if (hasParent)
            {
                // Bake the full FBX-space world transform into the vertices,
                // then mirror into Unity axes.
                var world = ModelWorldMatrix(modelId, models, parentOfModel);
                for (var i = 0; i < mesh.Vertices.Count; i++)
                {
                    var fbxPoint = Vector3.Transform(
                        Unmirror(mesh.Vertices[i] / (float)unitScale), world);
                    mesh.Vertices[i] = Fbx.Mirror(fbxPoint) * (float)unitScale;
                }
                if (Determinant(world) < 0) MeshOps.FlipNormals(mesh);
            }
            else
            {
                var (position, rotation, scale) = ModelTransform(model);
                mesh.Position = Fbx.Mirror(position) * (float)unitScale;
                mesh.RotationDegrees = Fbx.FbxEulerToUnityEuler(rotation);
                mesh.Scale = scale;
            }

            if (materialsOfModel.TryGetValue(modelId, out var materialIds))
            {
                foreach (var materialId in materialIds)
                {
                    if (!materials.TryGetValue(materialId, out var node))
                        continue;
                    var extracted = ExtractMaterial(node);
                    var existing = scene.Materials.FirstOrDefault(m =>
                        m.Name == extracted.Name && m.R == extracted.R &&
                        m.G == extracted.G && m.B == extracted.B);
                    if (existing == null)
                    {
                        existing = extracted;
                        existing.Name = scene.UniqueMaterialName(existing.Name);
                        scene.Materials.Add(existing);
                    }
                    mesh.MaterialSlots.Add(existing.Id);
                }
                if (mesh.MaterialSlots.Count > 0)
                    mesh.Material = scene.SlotMaterial(mesh, 0).Clone();
            }
            ExtractFaceMaterials(geometry, mesh);
            scene.Objects.Add(mesh);
        }
        scene.EnsureMaterials();
        return scene;
    }

    private static void ExtractFaceMaterials(Node geometry, MeshObject mesh)
    {
        var layer = geometry.Find("LayerElementMaterial");
        var indices = ToIntArray(layer?.Find("Materials"));
        if (indices.Length == 0) return;
        var mapping = layer?.Find("MappingInformationType")?.Props
            .FirstOrDefault()?.ToString();
        if (mapping == "ByPolygon" && indices.Length >= mesh.Faces.Count)
        {
            mesh.FaceMaterialSlots = indices.Take(mesh.Faces.Count).ToList();
        }
        else if (indices.Length == 1 && indices[0] != 0)
        {
            mesh.FaceMaterialSlots =
                Enumerable.Repeat(indices[0], mesh.Faces.Count).ToList();
        }
    }

    private static MeshObject ExtractMesh(Node geometry, double unitScale)
    {
        var mesh = new MeshObject();
        var vertexData = ToDoubleArray(geometry.Find("Vertices"));
        for (var i = 0; i + 2 < vertexData.Length; i += 3)
        {
            mesh.Vertices.Add(Fbx.Mirror(new Vector3(
                (float)vertexData[i], (float)vertexData[i + 1], (float)vertexData[i + 2]))
                * (float)unitScale);
        }

        var polygonData = ToIntArray(geometry.Find("PolygonVertexIndex"));
        var polygonVertexOrder = new List<int>();
        var current = new List<int>();
        foreach (var raw in polygonData)
        {
            var index = raw < 0 ? ~raw : raw;
            current.Add(index);
            polygonVertexOrder.Add(index);
            if (raw < 0)
            {
                if (current.Count >= 3)
                {
                    var face = current.ToArray();
                    Array.Reverse(face); // undo the mirror winding
                    mesh.Faces.Add(face);
                }
                current.Clear();
            }
        }

        ExtractUvs(geometry, mesh, polygonVertexOrder);
        return mesh;
    }

    private static void ExtractUvs(Node geometry, MeshObject mesh,
        List<int> polygonVertexOrder)
    {
        var uvLayer = geometry.Find("LayerElementUV");
        if (uvLayer == null) return;
        var uvData = ToDoubleArray(uvLayer.Find("UV"));
        if (uvData.Length < 2) return;
        var mapping = PropString(uvLayer.Find("MappingInformationType"), 0);
        var reference = PropString(uvLayer.Find("ReferenceInformationType"), 0);
        var uvIndex = ToIntArray(uvLayer.Find("UVIndex"));

        Vector2 UvAt(int uvNumber) => uvNumber * 2 + 1 < uvData.Length
            ? new Vector2((float)uvData[uvNumber * 2], (float)uvData[uvNumber * 2 + 1])
            : Vector2.Zero;

        mesh.Uvs = Enumerable.Repeat(Vector2.Zero, mesh.Vertices.Count).ToList();
        if (mapping == "ByControlPoint")
        {
            for (var i = 0; i < mesh.Vertices.Count; i++)
            {
                var uvNumber = reference == "IndexToDirect" && i < uvIndex.Length
                    ? uvIndex[i] : i;
                mesh.Uvs[i] = UvAt(uvNumber);
            }
        }
        else // ByPolygonVertex (default)
        {
            var assigned = new bool[mesh.Vertices.Count];
            for (var i = 0; i < polygonVertexOrder.Count; i++)
            {
                var vertex = polygonVertexOrder[i];
                if (vertex < 0 || vertex >= mesh.Vertices.Count || assigned[vertex])
                    continue;
                var uvNumber = reference == "IndexToDirect" && i < uvIndex.Length
                    ? uvIndex[i] : i;
                mesh.Uvs[vertex] = UvAt(uvNumber);
                assigned[vertex] = true;
            }
        }
    }

    private static MaterialDef ExtractMaterial(Node materialNode)
    {
        var material = new MaterialDef { Name = ObjectName(materialNode, "Material") };
        var props = materialNode.Find("Properties70");
        if (props != null)
        {
            foreach (var p in props.FindAll("P"))
            {
                var name = PropString(p, 0);
                if ((name == "DiffuseColor" || name == "Diffuse") && p.Props.Count >= 7)
                {
                    material.R = ToDouble(p.Props[4]);
                    material.G = ToDouble(p.Props[5]);
                    material.B = ToDouble(p.Props[6]);
                }
            }
        }
        return material;
    }

    private static (Vector3 Position, Vector3 Rotation, Vector3 Scale) ModelTransform(Node model)
    {
        var position = Vector3.Zero;
        var rotation = Vector3.Zero;
        var scale = Vector3.One;
        var props = model.Find("Properties70");
        if (props != null)
        {
            foreach (var p in props.FindAll("P"))
            {
                if (p.Props.Count < 7) continue;
                var value = new Vector3(
                    (float)ToDouble(p.Props[4]),
                    (float)ToDouble(p.Props[5]),
                    (float)ToDouble(p.Props[6]));
                switch (PropString(p, 0))
                {
                    case "Lcl Translation": position = value; break;
                    case "Lcl Rotation": rotation = value; break;
                    case "Lcl Scaling": scale = value; break;
                }
            }
        }
        return (position, rotation, scale);
    }

    /// <summary>FBX-space world matrix (row-vector convention).</summary>
    private static Matrix4x4 ModelWorldMatrix(long modelId,
        Dictionary<long, Node> models, Dictionary<long, long> parentOfModel)
    {
        var chain = new List<Node>();
        var current = modelId;
        var guard = 0;
        while (models.TryGetValue(current, out var node) && guard++ < 64)
        {
            chain.Add(node);
            if (!parentOfModel.TryGetValue(current, out var parent)) break;
            current = parent;
        }
        var matrix = Matrix4x4.Identity;
        foreach (var node in chain) // child first, then ancestors
        {
            var (position, rotation, scale) = ModelTransform(node);
            var rad = rotation * (MathF.PI / 180f);
            var local = Matrix4x4.CreateScale(scale)
                * Matrix4x4.CreateRotationX(rad.X)
                * Matrix4x4.CreateRotationY(rad.Y)
                * Matrix4x4.CreateRotationZ(rad.Z)
                * Matrix4x4.CreateTranslation(position);
            matrix *= local;
        }
        return matrix;
    }

    private static float Determinant(Matrix4x4 m) => m.GetDeterminant();

    private static Vector3 Unmirror(Vector3 v) => new(v.X, v.Y, -v.Z);

    private static string ObjectName(Node node, string fallback)
    {
        if (node.Props.Count < 2 || node.Props[1] is not string raw) return fallback;
        var name = raw;
        var separator = name.IndexOf("::", StringComparison.Ordinal);
        if (separator >= 0) name = name[(separator + 2)..];
        var nullIndex = name.IndexOf('\0');
        if (nullIndex >= 0) name = name[..nullIndex];
        return string.IsNullOrWhiteSpace(name) ? fallback : name;
    }

    private static string PropString(Node? node, int index) =>
        node != null && index < node.Props.Count && node.Props[index] is string s ? s : "";

    private static long ToLong(object value) => value switch
    {
        long l => l,
        int i => i,
        double d => (long)d,
        _ => 0,
    };

    private static double ToDouble(object value) => value switch
    {
        double d => d,
        float f => f,
        long l => l,
        int i => i,
        _ => 0,
    };

    private static double[] ToDoubleArray(Node? node)
    {
        if (node == null || node.Props.Count == 0) return Array.Empty<double>();
        return node.Props[0] switch
        {
            double[] d => d,
            float[] f => f.Select(v => (double)v).ToArray(),
            int[] i => i.Select(v => (double)v).ToArray(),
            long[] l => l.Select(v => (double)v).ToArray(),
            _ => Array.Empty<double>(),
        };
    }

    private static int[] ToIntArray(Node? node)
    {
        if (node == null || node.Props.Count == 0) return Array.Empty<int>();
        return node.Props[0] switch
        {
            int[] i => i,
            long[] l => l.Select(v => (int)v).ToArray(),
            double[] d => d.Select(v => (int)v).ToArray(),
            _ => Array.Empty<int>(),
        };
    }

    // ---------- binary parser ----------

    public static List<Node> ParseBinary(byte[] data)
    {
        if (data.Length < 27) throw new InvalidDataException("FBXファイルが短すぎます。");
        var version = BitConverter.ToUInt32(data, 23);
        var wide = version >= 7500;
        var offset = 27;
        var roots = new List<Node>();
        while (offset < data.Length)
        {
            var node = ReadBinaryNode(data, ref offset, wide);
            if (node == null) break; // null record: end of top level
            roots.Add(node);
        }
        return roots;
    }

    private static Node? ReadBinaryNode(byte[] data, ref int offset, bool wide)
    {
        var headerSize = wide ? 25 : 13;
        if (offset + headerSize > data.Length) return null;
        long endOffset, propertyCount, propertyLength;
        if (wide)
        {
            endOffset = (long)BitConverter.ToUInt64(data, offset);
            propertyCount = (long)BitConverter.ToUInt64(data, offset + 8);
            propertyLength = (long)BitConverter.ToUInt64(data, offset + 16);
            offset += 24;
        }
        else
        {
            endOffset = BitConverter.ToUInt32(data, offset);
            propertyCount = BitConverter.ToUInt32(data, offset + 4);
            propertyLength = BitConverter.ToUInt32(data, offset + 8);
            offset += 12;
        }
        var nameLength = data[offset++];
        if (endOffset == 0) return null; // null record
        var name = Encoding.UTF8.GetString(data, offset, nameLength);
        offset += nameLength;
        var node = new Node(name);
        var propsEnd = offset + propertyLength;
        for (var i = 0; i < propertyCount; i++)
            node.Props.Add(ReadBinaryProperty(data, ref offset));
        offset = (int)propsEnd;

        while (offset < endOffset)
        {
            var child = ReadBinaryNode(data, ref offset, wide);
            if (child == null) break;
            node.Children.Add(child);
        }
        offset = (int)endOffset;
        return node;
    }

    private static object ReadBinaryProperty(byte[] data, ref int offset)
    {
        var type = (char)data[offset++];
        switch (type)
        {
            case 'Y':
                var shortValue = BitConverter.ToInt16(data, offset);
                offset += 2;
                return (int)shortValue;
            case 'C':
                return data[offset++] != 0;
            case 'I':
                var intValue = BitConverter.ToInt32(data, offset);
                offset += 4;
                return intValue;
            case 'F':
                var floatValue = BitConverter.ToSingle(data, offset);
                offset += 4;
                return floatValue;
            case 'D':
                var doubleValue = BitConverter.ToDouble(data, offset);
                offset += 8;
                return doubleValue;
            case 'L':
                var longValue = BitConverter.ToInt64(data, offset);
                offset += 8;
                return longValue;
            case 'S':
            case 'R':
            {
                var length = BitConverter.ToUInt32(data, offset);
                offset += 4;
                var bytes = data.AsSpan(offset, (int)length).ToArray();
                offset += (int)length;
                return type == 'S' ? Encoding.UTF8.GetString(bytes) : bytes;
            }
            case 'f':
            case 'd':
            case 'l':
            case 'i':
            case 'b':
            {
                var count = BitConverter.ToUInt32(data, offset);
                var encoding = BitConverter.ToUInt32(data, offset + 4);
                var byteLength = BitConverter.ToUInt32(data, offset + 8);
                offset += 12;
                var raw = data.AsSpan(offset, (int)byteLength).ToArray();
                offset += (int)byteLength;
                if (encoding == 1) raw = Inflate(raw);
                return type switch
                {
                    'f' => ReadArray(raw, count, 4, (b, o) => BitConverter.ToSingle(b, o)),
                    'd' => ReadArray(raw, count, 8, (b, o) => BitConverter.ToDouble(b, o)),
                    'l' => ReadArray(raw, count, 8, (b, o) => BitConverter.ToInt64(b, o)),
                    'i' => ReadArray(raw, count, 4, (b, o) => BitConverter.ToInt32(b, o)),
                    _ => ReadArray(raw, count, 1, (b, o) => b[o] != 0 ? 1 : 0),
                };
            }
            default:
                throw new InvalidDataException($"未知のFBXプロパティ型です: {type}");
        }
    }

    private static T[] ReadArray<T>(byte[] raw, uint count, int elementSize,
        Func<byte[], int, T> read)
    {
        var result = new T[count];
        for (var i = 0; i < count; i++)
            result[i] = read(raw, i * elementSize);
        return result;
    }

    private static byte[] Inflate(byte[] compressed)
    {
        using var input = new MemoryStream(compressed);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }

    // ---------- ASCII parser ----------

    private readonly record struct Token(string Text, int Line, bool IsString);

    public static List<Node> ParseAscii(string text)
    {
        var tokens = Tokenize(text);
        var position = 0;
        var roots = new List<Node>();
        while (position < tokens.Count)
        {
            var node = ParseAsciiNode(tokens, ref position);
            if (node != null) roots.Add(node);
        }
        return roots;
    }

    private static Node? ParseAsciiNode(List<Token> tokens, ref int position)
    {
        if (position >= tokens.Count) return null;
        if (tokens[position].Text == "}")
        {
            position++;
            return null;
        }
        var nameToken = tokens[position++];
        var node = new Node(nameToken.Text);
        if (position < tokens.Count && tokens[position].Text == ":") position++;

        if (node.Name == "a")
        {
            // Array values may span lines until the closing brace.
            var values = new List<object>();
            while (position < tokens.Count && tokens[position].Text != "}")
            {
                var token = tokens[position++];
                if (token.Text != ",") values.Add(ParseScalar(token));
            }
            node.Props.Add(ToTypedArray(values));
            return node;
        }

        // Properties live on the same line as the node name.
        var skipNext = false; // the count after '*' in array nodes
        while (position < tokens.Count)
        {
            var token = tokens[position];
            if (token.Text == "{")
            {
                position++;
                while (position < tokens.Count && tokens[position].Text != "}")
                {
                    var child = ParseAsciiNode(tokens, ref position);
                    if (child == null) break;
                    if (child.Name == "a" && child.Props.Count > 0)
                        node.Props.Add(child.Props[0]);
                    else
                        node.Children.Add(child);
                }
                if (position < tokens.Count && tokens[position].Text == "}") position++;
                break;
            }
            if (token.Line != nameToken.Line || token.Text == "}") break;
            position++;
            if (token.Text == "*") { skipNext = true; continue; }
            if (token.Text == ",") continue;
            if (skipNext) { skipNext = false; continue; }
            node.Props.Add(ParseScalar(token));
        }
        return node;
    }

    private static object ToTypedArray(List<object> values)
    {
        if (values.All(v => v is long))
        {
            // Keep polygon indices as int[] when they fit.
            if (values.All(v => (long)v is >= int.MinValue and <= int.MaxValue))
                return values.Select(v => (int)(long)v).ToArray();
            return values.Select(v => (long)v).ToArray();
        }
        return values.Select(v => v switch
        {
            double d => d,
            long l => (double)l,
            _ => 0.0,
        }).ToArray();
    }

    private static object ParseScalar(Token token)
    {
        if (token.IsString) return token.Text;
        if (long.TryParse(token.Text, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var integer))
            return integer;
        if (double.TryParse(token.Text, NumberStyles.Float,
                CultureInfo.InvariantCulture, out var number))
            return number;
        return token.Text;
    }

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var line = 0;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\n') { line++; i++; continue; }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == ';')
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }
            if (c is '{' or '}' or ':' or ',' or '*')
            {
                tokens.Add(new Token(c.ToString(), line, false));
                i++;
                continue;
            }
            if (c == '"')
            {
                i++;
                var sb = new StringBuilder();
                while (i < text.Length && text[i] != '"')
                {
                    if (text[i] == '\\' && i + 1 < text.Length) i++;
                    sb.Append(text[i]);
                    i++;
                }
                i++; // closing quote
                tokens.Add(new Token(sb.ToString(), line, true));
                continue;
            }
            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) &&
                   text[i] is not ('{' or '}' or ':' or ',' or '*' or ';' or '"'))
                i++;
            tokens.Add(new Token(text[start..i], line, false));
        }
        return tokens;
    }
}

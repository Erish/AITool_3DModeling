using System.Collections;
using System.Numerics;
using System.Text;
using System.Text.Json;
using IronPython.Hosting;
using Microsoft.Scripting.Hosting;

namespace AITool.Modeling3D.Core;

/// <summary>
/// Python plugin system (IronPython, embedded - no external Python needed).
///
/// A plugin is a .py file in the plugins folder. On load it runs with a
/// global `api` object; if it defines `register(api)` that is called too.
/// Plugins add menu commands with `api.register_operator(label, func)`,
/// where func receives the same api. Operators run inside the app's
/// undo history. Plugins run with full trust, like Blender add-ons.
///
/// Example:
///   def make_ring(api):
///       for i in range(8):
///           cube = api.create_primitive("cube")
///           cube.position = (i * 1.5, 0, 0)
///   def register(api):
///       api.register_operator("キューブを8個並べる", make_ring)
/// </summary>
public sealed class PluginHost
{
    public sealed record Operator(string Label, string PluginName, Action Run);

    private readonly Func<PluginApi> _apiFactory;
    private readonly Action<string> _log;
    private ScriptEngine? _engine;
    private MemoryStream? _output;
    private StreamWriter? _outputWriter;

    public List<Operator> Operators { get; } = new();
    public List<string> Errors { get; } = new();

    public PluginHost(Func<PluginApi> apiFactory, Action<string> log)
    {
        _apiFactory = apiFactory;
        _log = log;
    }

    private ScriptEngine Engine
    {
        get
        {
            if (_engine != null) return _engine;
            _engine = Python.CreateEngine();
            _output = new MemoryStream();
            _outputWriter = new StreamWriter(_output, new UTF8Encoding(false))
                { AutoFlush = true };
            _engine.Runtime.IO.SetOutput(_output, _outputWriter);
            _engine.Runtime.IO.SetErrorOutput(_output, _outputWriter);
            return _engine;
        }
    }

    /// <summary>Loads every *.py in the directory (sorted by name).</summary>
    public void LoadDirectory(string directory)
    {
        Operators.Clear();
        Errors.Clear();
        // Fresh engine so reloads pick up edited code.
        _engine = null;
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.GetFiles(directory, "*.py")
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            LoadFile(file);
        }
    }

    /// <summary>Runs one plugin/script file. Returns true on success.</summary>
    public bool LoadFile(string path)
    {
        var pluginName = Path.GetFileNameWithoutExtension(path);
        try
        {
            var api = _apiFactory();
            api.Host = this;
            api.PluginName = pluginName;
            var scope = Engine.CreateScope();
            scope.SetVariable("api", api);
            var source = Engine.CreateScriptSourceFromFile(path);
            source.Execute(scope);
            FlushOutput(pluginName);
            if (scope.TryGetVariable("register", out object register))
            {
                Engine.Operations.Invoke(register, api);
                FlushOutput(pluginName);
            }
            return true;
        }
        catch (Exception ex)
        {
            var message = FormatError(ex);
            Errors.Add($"{pluginName}: {message}");
            _log($"プラグインエラー ({pluginName}): {message}");
            return false;
        }
    }

    /// <summary>Runs a registered operator, reporting errors to the log.</summary>
    public void RunOperator(Operator op)
    {
        try
        {
            op.Run();
            FlushOutput(op.PluginName);
        }
        catch (Exception ex)
        {
            var message = FormatError(ex);
            Errors.Add($"{op.PluginName}: {message}");
            _log($"プラグインエラー ({op.PluginName}): {message}");
            throw;
        }
    }

    /// <summary>Invokes a Python callable (no arguments).</summary>
    public object? InvokeFunction(object function) =>
        Engine.Operations.Invoke(function);

    internal void AddOperator(string label, string pluginName, object function)
    {
        Operators.Add(new Operator(label, pluginName, () =>
        {
            var api = _apiFactory();
            api.Host = this;
            api.PluginName = pluginName;
            Engine.Operations.Invoke(function, api);
        }));
    }

    private void FlushOutput(string pluginName)
    {
        if (_output == null || _output.Length == 0) return;
        _outputWriter?.Flush();
        var text = Encoding.UTF8.GetString(_output.ToArray()).Trim();
        _output.SetLength(0);
        if (text.Length > 0) _log($"[{pluginName}] {text}");
    }

    private string FormatError(Exception ex)
    {
        try
        {
            return Engine.GetService<ExceptionOperations>()
                .FormatException(ex).Trim();
        }
        catch
        {
            return ex.Message;
        }
    }
}

/// <summary>The `api` object handed to Python plugins (snake_case).</summary>
public sealed class PluginApi
{
    private readonly Func<SceneDocument> _scene;
    private readonly Func<MeshObject?> _active;
    private readonly Func<IReadOnlyList<MeshObject>> _selected;
    private readonly Action<MeshObject> _select;
    private readonly Action<string> _log;
    private readonly Func<object, bool, object?>? _invoke;

    internal PluginHost? Host { get; set; }
    internal string PluginName { get; set; } = "";

    public PluginApi(
        Func<SceneDocument> scene,
        Func<MeshObject?> active,
        Func<IReadOnlyList<MeshObject>> selected,
        Action<MeshObject> select,
        Action<string> log,
        Func<object, bool, object?>? invoke = null)
    {
        _scene = scene;
        _active = active;
        _selected = selected;
        _select = select;
        _log = log;
        _invoke = invoke;
    }

    /// <summary>
    /// Runs function() on the UI thread (for background-thread plugins
    /// such as the Muse bridge) and returns its result. With undo=true
    /// the call is recorded in the undo history.
    /// </summary>
    public object? invoke(object function, bool undo = false) =>
        _invoke != null
            ? _invoke(function, undo)
            : Host?.InvokeFunction(function);

    public void log(object message) => _log($"[{PluginName}] {message}");

    /// <summary>
    /// Parses JSON into nested Dictionary/List/string/double/bool/null
    /// (IronPython ships without the Python standard library, so no
    /// `import json` in plugins).
    /// </summary>
    public object? json_parse(string text)
    {
        using var document = JsonDocument.Parse(text);
        return ConvertJson(document.RootElement);
    }

    private static object? ConvertJson(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject()
                .ToDictionary(p => p.Name, p => ConvertJson(p.Value)),
            JsonValueKind.Array => element.EnumerateArray()
                .Select(ConvertJson).ToList(),
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };

    /// <summary>Serializes Python dict/list/primitives to JSON text.</summary>
    public string json_stringify(object? value)
    {
        var builder = new StringBuilder();
        WriteJson(builder, value);
        return builder.ToString();
    }

    private static void WriteJson(StringBuilder builder, object? value)
    {
        switch (value)
        {
            case null:
                builder.Append("null");
                break;
            case bool flag:
                builder.Append(flag ? "true" : "false");
                break;
            case string text:
                builder.Append(JsonSerializer.Serialize(text));
                break;
            case IDictionary dictionary:
                builder.Append('{');
                var first = true;
                foreach (DictionaryEntry entry in dictionary)
                {
                    if (!first) builder.Append(',');
                    first = false;
                    builder.Append(JsonSerializer.Serialize(
                        entry.Key?.ToString() ?? ""));
                    builder.Append(':');
                    WriteJson(builder, entry.Value);
                }
                builder.Append('}');
                break;
            case IEnumerable items:
                builder.Append('[');
                var firstItem = true;
                foreach (var item in items)
                {
                    if (!firstItem) builder.Append(',');
                    firstItem = false;
                    WriteJson(builder, item);
                }
                builder.Append(']');
                break;
            case float or double or decimal or int or long or short
                or byte or uint or ulong:
                builder.Append(Convert.ToString(value,
                    System.Globalization.CultureInfo.InvariantCulture));
                break;
            default:
                builder.Append(JsonSerializer.Serialize(value.ToString()));
                break;
        }
    }

    public string scene_name => _scene().Name;

    public List<PluginObject> objects() =>
        _scene().Objects.Select(o => new PluginObject(o, _scene)).ToList();

    public PluginObject? active_object() =>
        _active() is { } obj ? new PluginObject(obj, _scene) : null;

    public List<PluginObject> selected_objects() =>
        _selected().Select(o => new PluginObject(o, _scene)).ToList();

    public void select(PluginObject obj) => _select(obj.Inner);

    /// <summary>kind: cube/plane/sphere/cylinder/cone/torus/capsule/pyramid</summary>
    public PluginObject create_primitive(string kind, string? name = null)
    {
        var scene = _scene();
        var baseName = name ?? kind;
        var obj = kind.ToLowerInvariant() switch
        {
            "cube" => Primitives.Cube(scene.UniqueName(baseName)),
            "plane" => Primitives.Plane(scene.UniqueName(baseName)),
            "sphere" => Primitives.Sphere(scene.UniqueName(baseName)),
            "cylinder" => Primitives.Cylinder(scene.UniqueName(baseName)),
            "cone" => Primitives.Cone(scene.UniqueName(baseName)),
            "torus" => Primitives.Torus(scene.UniqueName(baseName)),
            "capsule" => Primitives.Capsule(scene.UniqueName(baseName)),
            "pyramid" => Primitives.Pyramid(scene.UniqueName(baseName)),
            _ => throw new ArgumentException(
                $"不明なプリミティブです: {kind}"),
        };
        scene.Objects.Add(obj);
        _select(obj);
        return new PluginObject(obj, _scene);
    }

    /// <summary>
    /// Creates a mesh from Python sequences:
    /// vertices=[(x,y,z),...], faces=[(0,1,2,3),...], uvs=[(u,v),...]
    /// Coordinates are Unity axes (Y-up, left-handed, meters); face
    /// winding should make cross(v1-v0, v2-v0) point outward.
    /// </summary>
    public PluginObject add_mesh(string name, object vertices, object faces,
        object? uvs = null)
    {
        var scene = _scene();
        var obj = new MeshObject
        {
            Name = scene.UniqueName(name),
            Vertices = ToVector3List(vertices),
            Faces = ToFaceList(faces),
            Uvs = uvs == null ? new List<Vector2>() : ToVector2List(uvs),
        };
        scene.Objects.Add(obj);
        _select(obj);
        return new PluginObject(obj, _scene);
    }

    public void delete(PluginObject obj) => _scene().Objects.Remove(obj.Inner);

    public List<PluginMaterial> materials()
    {
        _scene().EnsureMaterials();
        return _scene().Materials.Select(m => new PluginMaterial(m)).ToList();
    }

    public PluginMaterial create_material(string name = "Material",
        object? color = null)
    {
        var scene = _scene();
        scene.EnsureMaterials();
        var numbers = color == null
            ? new List<float> { 0.8f, 0.8f, 0.8f }
            : Numbers(color);
        var material = scene.CreateMaterial(name,
            numbers.ElementAtOrDefault(0),
            numbers.ElementAtOrDefault(1),
            numbers.ElementAtOrDefault(2));
        return new PluginMaterial(material);
    }

    /// <summary>Adds a command to the プラグイン menu. func(api) is called.</summary>
    public void register_operator(string label, object function) =>
        Host?.AddOperator(label, PluginName, function);

    internal static List<Vector3> ToVector3List(object value)
    {
        var result = new List<Vector3>();
        foreach (var item in (IEnumerable)value)
        {
            var numbers = Numbers(item);
            result.Add(new Vector3(
                numbers.ElementAtOrDefault(0),
                numbers.ElementAtOrDefault(1),
                numbers.ElementAtOrDefault(2)));
        }
        return result;
    }

    internal static List<Vector2> ToVector2List(object value)
    {
        var result = new List<Vector2>();
        foreach (var item in (IEnumerable)value)
        {
            var numbers = Numbers(item);
            result.Add(new Vector2(
                numbers.ElementAtOrDefault(0),
                numbers.ElementAtOrDefault(1)));
        }
        return result;
    }

    internal static List<int[]> ToFaceList(object value)
    {
        var result = new List<int[]>();
        foreach (var item in (IEnumerable)value)
            result.Add(Numbers(item).Select(n => (int)n).ToArray());
        return result;
    }

    internal static List<float> Numbers(object item)
    {
        var result = new List<float>();
        foreach (var number in (IEnumerable)item)
            result.Add(Convert.ToSingle(number));
        return result;
    }
}

/// <summary>A scene object as seen from Python.</summary>
public sealed class PluginMaterial
{
    internal MaterialDef Inner { get; }

    internal PluginMaterial(MaterialDef inner) => Inner = inner;

    public string name
    {
        get => Inner.Name;
        set => Inner.Name = value;
    }

    public object color
    {
        get => new[] { Inner.R, Inner.G, Inner.B };
        set
        {
            var numbers = PluginApi.Numbers(value);
            Inner.R = numbers.ElementAtOrDefault(0);
            Inner.G = numbers.ElementAtOrDefault(1);
            Inner.B = numbers.ElementAtOrDefault(2);
        }
    }

    public override string ToString() => $"<PluginMaterial {Inner.Name}>";
}

public sealed class PluginObject
{
    internal MeshObject Inner { get; }
    private readonly Func<SceneDocument>? _scene;

    internal PluginObject(MeshObject inner,
        Func<SceneDocument>? scene = null)
    {
        Inner = inner;
        _scene = scene;
    }

    public string name
    {
        get => Inner.Name;
        set => Inner.Name = value;
    }

    // Vector properties accept any Python sequence (tuple/list) and
    // return float arrays, which Python can index and unpack.
    public object position
    {
        get => new[] { Inner.Position.X, Inner.Position.Y, Inner.Position.Z };
        set => Inner.Position = ToVector3(value);
    }

    /// <summary>Unity Euler angles in degrees.</summary>
    public object rotation
    {
        get => new[]
        {
            Inner.RotationDegrees.X, Inner.RotationDegrees.Y,
            Inner.RotationDegrees.Z,
        };
        set => Inner.RotationDegrees = ToVector3(value);
    }

    public object scale
    {
        get => new[] { Inner.Scale.X, Inner.Scale.Y, Inner.Scale.Z };
        set => Inner.Scale = ToVector3(value);
    }

    private static Vector3 ToVector3(object value)
    {
        var numbers = PluginApi.Numbers(value);
        return new Vector3(
            numbers.ElementAtOrDefault(0),
            numbers.ElementAtOrDefault(1),
            numbers.ElementAtOrDefault(2));
    }

    public bool visible
    {
        get => Inner.Visible;
        set => Inner.Visible = value;
    }

    public bool smooth_shading
    {
        get => Inner.SmoothShading;
        set => Inner.SmoothShading = value;
    }

    /// <summary>Slot-0 material color as (r, g, b), each 0..1.</summary>
    public object color
    {
        get
        {
            var material = Slot0Material();
            return new[] { material.R, material.G, material.B };
        }
        set
        {
            var numbers = PluginApi.Numbers(value);
            var material = Slot0Material();
            material.R = numbers.ElementAtOrDefault(0);
            material.G = numbers.ElementAtOrDefault(1);
            material.B = numbers.ElementAtOrDefault(2);
            _scene?.Invoke().EnsureMaterials();
        }
    }

    private MaterialDef Slot0Material()
    {
        if (_scene?.Invoke() is { } scene)
        {
            scene.EnsureMaterials();
            return scene.SlotMaterial(Inner, 0);
        }
        return Inner.Material;
    }

    public object vertices
    {
        get => Inner.Vertices
            .Select(v => new[] { v.X, v.Y, v.Z }).ToList();
        set => Inner.Vertices = PluginApi.ToVector3List(value);
    }

    public object faces
    {
        get => Inner.Faces.Select(f => (int[])f.Clone()).ToList();
        set => Inner.Faces = PluginApi.ToFaceList(value);
    }

    public int triangle_count => Inner.TriangleCount;
    public int modifier_count => Inner.Modifiers.Count;

    /// <summary>Assigns a material to the whole object.</summary>
    public void assign_material(PluginMaterial material)
    {
        var slot = EnsureSlot(material);
        Inner.AssignSlotToFaces(slot, Enumerable.Range(0, Inner.Faces.Count));
        _scene?.Invoke().EnsureMaterials();
    }

    /// <summary>Assigns a material to the given face indices.</summary>
    public void assign_material_to_faces(PluginMaterial material,
        object faceIndices)
    {
        var slot = EnsureSlot(material);
        var faces = ((System.Collections.IEnumerable)faceIndices)
            .Cast<object>().Select(i => Convert.ToInt32(i));
        Inner.AssignSlotToFaces(slot, faces);
        _scene?.Invoke().EnsureMaterials();
    }

    private int EnsureSlot(PluginMaterial material)
    {
        _scene?.Invoke().EnsureMaterials();
        var slot = Inner.MaterialSlots.IndexOf(material.Inner.Id);
        if (slot < 0)
        {
            Inner.MaterialSlots.Add(material.Inner.Id);
            slot = Inner.MaterialSlots.Count - 1;
        }
        return slot;
    }

    /// <summary>Adds a mirror modifier. axis: "X" / "Y" / "Z".</summary>
    public PluginObject? parent
    {
        get
        {
            if (_scene == null || Inner.ParentId == null) return null;
            var found = _scene().Objects
                .FirstOrDefault(o => o.Id == Inner.ParentId);
            return found == null ? null : new PluginObject(found, _scene);
        }
    }

    public void reparent(PluginObject? parent) =>
        Inner.ParentId = parent?.Inner.Id;

    public List<PluginObject> children() => _scene == null
        ? new List<PluginObject>()
        : _scene().Objects.Where(o => o.ParentId == Inner.Id)
            .Select(o => new PluginObject(o, _scene)).ToList();

    public void add_mirror(string axis = "X")
    {
        var parsed = Enum.TryParse<Axis>(axis, ignoreCase: true, out var value)
            ? value : Axis.X;
        Inner.Modifiers.Add(new MirrorModifier { MirrorAxis = parsed });
    }

    public void add_smooth(double factor = 0.5, int iterations = 1)
    {
        Inner.Modifiers.Add(new SmoothModifier
        {
            Factor = (float)factor,
            Iterations = iterations,
        });
    }

    public override string ToString() => $"<PluginObject {Inner.Name}>";
}

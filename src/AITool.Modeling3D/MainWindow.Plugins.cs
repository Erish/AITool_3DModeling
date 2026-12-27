using System.Diagnostics;
using AITool.Modeling3D.Core;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace AITool.Modeling3D;

/// <summary>
/// Python plugin integration: .py files in the plugins folder are loaded
/// at startup (IronPython, embedded); operators they register appear in
/// the プラグイン menu and run inside the undo history.
/// </summary>
public sealed partial class MainWindow
{
    private PluginHost? _pluginHost;
    private MenuBarItem? _pluginMenu;

    private static string PluginDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AITool.Modeling3D", "plugins");

    private PluginHost PluginHost => _pluginHost ??= new PluginHost(
        () => new PluginApi(
            () => _scene,
            () => ActiveObject,
            () => SelectedObjects,
            obj =>
            {
                _selectedObjects.Clear();
                _selectedObjects.Add(obj.Id);
                _activeObjectId = obj.Id;
            },
            message => UpdateStatus(message),
            InvokePluginFunction),
        message => UpdateStatus(message));

    /// <summary>
    /// Runs a plugin function on the UI thread; used by background
    /// plugins (Muse bridge). undo=true records it in history.
    /// </summary>
    private object? InvokePluginFunction(object function, bool undo)
    {
        object? result = null;
        Exception? error = null;
        using var done = new ManualResetEventSlim();
        var queued = DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (undo)
                    Execute(() =>
                        result = PluginHost.InvokeFunction(function),
                        "@:Muse連携");
                else
                {
                    result = PluginHost.InvokeFunction(function);
                    RefreshAll();
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                done.Set();
            }
        });
        if (!queued)
            throw new InvalidOperationException("UIスレッドへ送信できません");
        done.Wait();
        if (error != null) throw error;
        return result;
    }

    private MenuBarItem BuildPluginMenu()
    {
        _pluginMenu = new MenuBarItem { Title = "プラグイン" };
        ReloadPlugins();
        return _pluginMenu;
    }

    private void ReloadPlugins()
    {
        if (_pluginMenu == null) return;
        try
        {
            Directory.CreateDirectory(PluginDirectory);
            WriteSamplePluginIfEmpty();
            WriteClaudeBridgePluginIfMissing();
            PluginHost.LoadDirectory(PluginDirectory);
            // Also load plugins shipped next to the executable.
            var local = Path.Combine(AppContext.BaseDirectory, "plugins");
            if (Directory.Exists(local) &&
                !string.Equals(local, PluginDirectory,
                    StringComparison.OrdinalIgnoreCase))
            {
                foreach (var file in Directory.GetFiles(local, "*.py")
                             .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    PluginHost.LoadFile(file);
                }
            }
        }
        catch (Exception ex)
        {
            UpdateStatus($"プラグインの読み込みに失敗しました: {ex.Message}");
        }

        _pluginMenu.Items.Clear();
        foreach (var op in PluginHost.Operators)
        {
            var captured = op;
            _pluginMenu.Items.Add(MenuItem(captured.Label,
                () => RunPluginOperator(captured)));
        }
        if (PluginHost.Operators.Count > 0)
            _pluginMenu.Items.Add(new MenuFlyoutSeparator());
        _pluginMenu.Items.Add(MenuItem("スクリプトを実行...",
            () => _ = RunPluginScriptAsync()));
        _pluginMenu.Items.Add(MenuItem("プラグインを再読み込み", () =>
        {
            ReloadPlugins();
            UpdateStatus(
                $"プラグインを再読み込みしました: {PluginHost.Operators.Count}件の" +
                $"オペレーター" +
                (PluginHost.Errors.Count > 0
                    ? $"（エラー {PluginHost.Errors.Count}件）" : ""));
        }));
        _pluginMenu.Items.Add(MenuItem("プラグインフォルダを開く",
            OpenPluginFolder));
    }

    private void RunPluginOperator(PluginHost.Operator op)
    {
        try
        {
            Execute(() => PluginHost.RunOperator(op), $"@:プラグイン（{op.Label}）");
            UpdateStatus($"プラグインを実行しました: {op.Label}");
        }
        catch
        {
            // Error already reported to the status bar by the host;
            // partial changes can be undone (Ctrl+Z).
            RefreshAll();
        }
    }

    private async Task RunPluginScriptAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add(".py");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;
        var operatorsBefore = PluginHost.Operators.Count;
        var ok = false;
        Execute(() => ok = PluginHost.LoadFile(file.Path));
        // A script may register new operators; refresh the menu.
        if (PluginHost.Operators.Count != operatorsBefore) ReloadPluginMenuOnly();
        UpdateStatus(ok
            ? $"スクリプトを実行しました: {file.Name}"
            : $"スクリプトでエラーが発生しました: {file.Name}");
    }

    private void ReloadPluginMenuOnly()
    {
        // Rebuild menu items without reloading plugin files.
        if (_pluginMenu == null) return;
        var operators = PluginHost.Operators.ToList();
        _pluginMenu.Items.Clear();
        foreach (var op in operators)
        {
            var captured = op;
            _pluginMenu.Items.Add(MenuItem(captured.Label,
                () => RunPluginOperator(captured)));
        }
        if (operators.Count > 0)
            _pluginMenu.Items.Add(new MenuFlyoutSeparator());
        _pluginMenu.Items.Add(MenuItem("スクリプトを実行...",
            () => _ = RunPluginScriptAsync()));
        _pluginMenu.Items.Add(MenuItem("プラグインを再読み込み",
            ReloadPlugins));
        _pluginMenu.Items.Add(MenuItem("プラグインフォルダを開く",
            OpenPluginFolder));
    }

    private void OpenPluginFolder()
    {
        try
        {
            Directory.CreateDirectory(PluginDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", PluginDirectory)
                { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            UpdateStatus($"フォルダを開けませんでした: {ex.Message}");
        }
    }

    /// <summary>
    /// Installs the Muse bridge plugin (file command queue) into the
    /// plugins folder if it is not there yet. Deleting the file and
    /// reloading plugins disables the bridge.
    /// </summary>
    private static void WriteClaudeBridgePluginIfMissing()
    {
        var path = Path.Combine(PluginDirectory, "muse_bridge.py");
        if (File.Exists(path)) return;
        File.WriteAllText(path, ClaudeBridgeSource);
    }

    private const string ClaudeBridgeSource = """
# AITool 3DModeling Muse連携プラグイン
#
# Muse（AIエージェント）がファイル経由でこのアプリを操作するための
# ブリッジです。起動時にバックグラウンドスレッドがコマンドフォルダを
# 監視し、JSONコマンドを実行して結果JSONを書き戻します。
#
#   コマンド: %LocalAppData%\AITool.Modeling3D\commands\<任意>.json
#   結果:     %LocalAppData%\AITool.Modeling3D\commands\results\<同名>.json
#
# コマンド例:
#   {"action": "objects"}
#   {"action": "create_primitive", "kind": "cube", "name": "Box",
#    "position": [0, 1, 0], "color": [1, 0.5, 0.1]}
#   {"action": "add_mesh", "name": "Tri",
#    "vertices": [[0,0,0],[1,0,0],[0,1,0]], "faces": [[0,1,2]]}
#   {"action": "set_transform", "name": "Box", "position": [2, 0, 0]}
#   {"action": "select", "name": "Box"}
#   {"action": "delete", "name": "Box"}
#   {"action": "add_mirror", "name": "Box", "axis": "X"}
#   {"action": "materials"}
#   {"action": "create_material", "name": "Red", "color": [1, 0, 0]}
#   {"action": "assign_material", "name": "Box", "material": "Red"}
#   {"action": "assign_material_to_faces", "name": "Box",
#    "material": "Red", "faces": [0, 1]}
#   {"action": "script", "code": "api.create_primitive('sphere')"}
#
# 結果: {"ok": true, "result": ...} または {"ok": false, "error": "..."}
# 変更系コマンドはUndo履歴に入ります（Ctrl+Zで戻せます）。
#
# 注意: IronPythonにはPython標準ライブラリが含まれないため、
# ファイル・スレッド操作は.NET API（clr経由）、JSONは
# api.json_parse / api.json_stringify を使います。

import clr
from System import Environment, Guid
from System.IO import Directory, File, Path
from System.Threading import Thread, ThreadStart

_state = {"thread": None, "token": None}


def _commands_dir():
    override = Environment.GetEnvironmentVariable("AI3D_COMMANDS_DIR")
    if override:
        return override
    base = Environment.GetEnvironmentVariable("LOCALAPPDATA")
    if not base:
        base = Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile)
    return Path.Combine(base, "AITool.Modeling3D", "commands")


def _token_path():
    return Path.Combine(_commands_dir(), "bridge.token")


def _get(cmd, key, default=None):
    try:
        return cmd[key]
    except Exception:
        return default


def _object_info(obj):
    return {
        "name": obj.name,
        "position": list(obj.position),
        "rotation": list(obj.rotation),
        "scale": list(obj.scale),
        "visible": obj.visible,
        "vertices": len(obj.vertices),
        "faces": len(obj.faces),
        "triangles": obj.triangle_count,
        "modifiers": obj.modifier_count,
    }


def _find(api, name):
    for obj in api.objects():
        if obj.name == name:
            return obj
    raise Exception("object not found: " + str(name))


def _apply_transform(obj, cmd):
    if _get(cmd, "position") is not None:
        obj.position = tuple(cmd["position"])
    if _get(cmd, "rotation") is not None:
        obj.rotation = tuple(cmd["rotation"])
    if _get(cmd, "scale") is not None:
        obj.scale = tuple(cmd["scale"])
    if _get(cmd, "color") is not None:
        obj.color = tuple(cmd["color"])
    if _get(cmd, "visible") is not None:
        obj.visible = bool(cmd["visible"])
    if _get(cmd, "smooth_shading") is not None:
        obj.smooth_shading = bool(cmd["smooth_shading"])


def _execute(api, cmd):
    action = _get(cmd, "action")
    if action == "objects":
        active = api.active_object()
        return {
            "scene": api.scene_name,
            "active": active.name if active else None,
            "objects": [_object_info(o) for o in api.objects()],
        }
    if action == "create_primitive":
        obj = api.create_primitive(cmd["kind"], _get(cmd, "name"))
        _apply_transform(obj, cmd)
        return _object_info(obj)
    if action == "add_mesh":
        obj = api.add_mesh(cmd["name"], cmd["vertices"], cmd["faces"],
                           _get(cmd, "uvs"))
        _apply_transform(obj, cmd)
        return _object_info(obj)
    if action == "set_transform":
        obj = _find(api, cmd["name"])
        _apply_transform(obj, cmd)
        return _object_info(obj)
    if action == "select":
        obj = _find(api, cmd["name"])
        api.select(obj)
        return _object_info(obj)
    if action == "delete":
        obj = _find(api, cmd["name"])
        api.delete(obj)
        return {"deleted": cmd["name"]}
    if action == "add_mirror":
        obj = _find(api, cmd["name"])
        obj.add_mirror(_get(cmd, "axis", "X"))
        return _object_info(obj)
    if action == "add_smooth":
        obj = _find(api, _get(cmd, "name"))
        obj.add_smooth(float(_get(cmd, "factor", 0.5)),
                       int(_get(cmd, "iterations", 1)))
        return _object_info(obj)
    if action == "materials":
        return [{"name": m.name, "color": list(m.color)}
                for m in api.materials()]
    if action == "create_material":
        color = _get(cmd, "color")
        mat = api.create_material(cmd["name"],
                                  tuple(color) if color else None)
        return {"name": mat.name, "color": list(mat.color)}
    if action in ("assign_material", "assign_material_to_faces"):
        obj = _find(api, cmd["name"])
        mat = None
        for candidate in api.materials():
            if candidate.name == cmd["material"]:
                mat = candidate
                break
        if mat is None:
            raise Exception("material not found: " + str(cmd["material"]))
        if action == "assign_material":
            obj.assign_material(mat)
        else:
            obj.assign_material_to_faces(mat, cmd["faces"])
        return _object_info(obj)
    if action == "script":
        # api を使える任意のPythonコード（変更系として履歴に入る）
        namespace = {"api": api}
        exec(cmd["code"], namespace)
        return {"executed": True}
    raise Exception("unknown action: " + str(action))


_READ_ONLY = ("objects", "materials")


def _process_file(api, path, results_dir):
    name = Path.GetFileName(path)
    result_path = Path.Combine(results_dir, name)
    try:
        cmd = api.json_parse(File.ReadAllText(path))
        undo = _get(cmd, "action") not in _READ_ONLY
        result = api.invoke(lambda: _execute(api, cmd), undo)
        payload = {"ok": True, "result": result}
    except Exception as ex:
        payload = {"ok": False, "error": str(ex)}
    try:
        tmp = result_path + ".tmp"
        File.WriteAllText(tmp, api.json_stringify(payload))
        if File.Exists(result_path):
            File.Delete(result_path)
        File.Move(tmp, result_path)
    except Exception:
        pass
    try:
        File.Delete(path)
    except Exception:
        pass


def _watch(api, token):
    commands = _commands_dir()
    results = Path.Combine(commands, "results")
    Directory.CreateDirectory(results)
    while True:
        # 再読み込みや停止でトークンが変わったら旧スレッドは終了する
        try:
            if File.ReadAllText(_token_path()).strip() != token:
                return
        except Exception:
            return
        try:
            files = Directory.GetFiles(commands, "*.json")
            files = sorted([str(f) for f in files])
            for path in files:
                _process_file(api, path, results)
        except Exception:
            pass
        Thread.Sleep(200)


def _start(api):
    token = Guid.NewGuid().ToString("N")
    _state["token"] = token
    Directory.CreateDirectory(_commands_dir())
    File.WriteAllText(_token_path(), token)
    thread = Thread(ThreadStart(lambda: _watch(api, token)))
    thread.IsBackground = True
    thread.Start()
    _state["thread"] = thread
    api.log("Muse連携を開始しました: " + _commands_dir())


def _stop(api):
    # トークンを書き換えると監視スレッドが終了する
    try:
        File.WriteAllText(_token_path(),
                          "stopped-" + Guid.NewGuid().ToString("N"))
    except Exception:
        pass
    api.log("Muse連携を停止しました")


def register(api):
    api.register_operator(
        "Muse連携: 状態を表示",
        lambda a: a.log("Muse連携コマンドフォルダ: " + _commands_dir()))
    api.register_operator("Muse連携: 開始", _start)
    api.register_operator("Muse連携: 停止", _stop)
    _start(api)
""";

    private static void WriteSamplePluginIfEmpty()
    {
        if (Directory.GetFiles(PluginDirectory, "*.py").Length > 0) return;
        File.WriteAllText(
            Path.Combine(PluginDirectory, "sample_ring.py"),
            """
            # AITool 3DModeling サンプルプラグイン
            # このフォルダに .py ファイルを置くと起動時に読み込まれ、
            # api.register_operator で登録したコマンドが
            # 「プラグイン」メニューに表示されます。
            import math


            def make_ring(api):
                for i in range(8):
                    cube = api.create_primitive("cube", "RingCube")
                    angle = i * math.pi / 4
                    cube.position = (math.cos(angle) * 2, 0, math.sin(angle) * 2)
                    cube.rotation = (0, -math.degrees(angle), 0)
                    cube.color = (1.0, 0.5, 0.1)
                api.log("リング配置が完了しました")


            def mirror_active(api):
                obj = api.active_object()
                if obj is None:
                    api.log("オブジェクトが選択されていません")
                    return
                obj.add_mirror("X")
                api.log(obj.name + " にミラーモディファイアを追加しました")


            def register(api):
                api.register_operator("サンプル: キューブをリング配置", make_ring)
                api.register_operator("サンプル: アクティブにミラーを追加", mirror_active)
            """);
    }
}

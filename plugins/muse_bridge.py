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

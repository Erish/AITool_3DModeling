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

# Pythonプラグイン

AITool 3DModeling は IronPython を組み込んでおり、外部 Python の
インストールなしで Python プラグインが動きます（Python 3 系の文法。
標準ライブラリの一部が使えます。numpy 等の C 拡張は使えません）。

## 置き場所

- `%LocalAppData%\AITool.Modeling3D\plugins\*.py`（「プラグイン」メニュー →
  「プラグインフォルダを開く」で開けます。初回はサンプルが入っています）
- 実行ファイルと同じフォルダの `plugins\*.py`

起動時と「プラグインを再読み込み」で読み込まれます。単発のスクリプトは
「スクリプトを実行...」でも実行できます。

## 書き方

各ファイルはグローバル変数 `api` を持って実行されます。
`register(api)` を定義すると読み込み後に呼ばれます。
`api.register_operator(ラベル, 関数)` で「プラグイン」メニューに
コマンドを追加でき、関数は `api` を受け取ります。オペレーターの実行は
Undo 履歴に入ります。`print()` と `api.log()` はステータスバーに出ます。

```python
import math

def make_ring(api):
    for i in range(8):
        cube = api.create_primitive("cube", "RingCube")
        angle = i * math.pi / 4
        cube.position = (math.cos(angle) * 2, 0, math.sin(angle) * 2)
        cube.color = (1.0, 0.5, 0.1)

def register(api):
    api.register_operator("キューブをリング配置", make_ring)
```

## API

座標系は Unity 式（Y-up 左手系、メートル、回転は Unity Euler 度）。

### api

| メンバー | 説明 |
|---|---|
| `api.objects()` | 全オブジェクトのリスト |
| `api.active_object()` | アクティブオブジェクト（なければ None） |
| `api.selected_objects()` | 選択中オブジェクトのリスト |
| `api.select(obj)` | オブジェクトを選択 |
| `api.create_primitive(kind, name=None)` | cube/plane/sphere/cylinder/cone/torus/capsule/pyramid を作成 |
| `api.add_mesh(name, vertices, faces, uvs=None)` | 頂点・面リストからメッシュ作成 |
| `api.delete(obj)` | オブジェクトを削除 |
| `api.materials()` | マテリアルライブラリのリスト |
| `api.create_material(name, color=None)` | マテリアルを作成 |
| `api.register_operator(label, func)` | メニューコマンド登録 |
| `api.log(message)` | ステータスバーへ出力 |
| `api.invoke(func, undo=False)` | バックグラウンドスレッドからUIスレッドで実行（undo=Trueで履歴入り） |
| `api.json_parse(text)` / `api.json_stringify(obj)` | JSON変換（標準ライブラリが無いため） |
| `api.scene_name` | シーン名 |

`add_mesh` の面は、法線が外を向く巻き方向
（`cross(v1-v0, v2-v0)` が外向き）で指定してください。

### オブジェクト

| メンバー | 説明 |
|---|---|
| `obj.name` | 名前 |
| `obj.position` / `obj.rotation` / `obj.scale` | (x, y, z) タプルで読み書き |
| `obj.color` | マテリアル色 (r, g, b) 0..1 |
| `obj.visible` / `obj.smooth_shading` | 表示・スムーズシェーディング |
| `obj.vertices` / `obj.faces` | 頂点・面リストの読み書き（ベースメッシュ） |
| `obj.triangle_count` | 評価後（モディファイア込み）の三角形数 |
| `obj.modifier_count` | モディファイア数 |
| `obj.add_mirror(axis="X")` | ミラーモディファイアを追加 |
| `obj.assign_material(mat)` | オブジェクト全体へ割り当て |
| `obj.assign_material_to_faces(mat, [0, 1])` | 指定フェースへ割り当て |

プラグインは Blender のアドオンと同様、フル信頼で実行されます。
信頼できるコードだけを置いてください。

## Muse連携プラグイン（muse_bridge.py）

Muse（AIエージェント）がファイル経由でアプリを操作するための
ブリッジです。初回起動時にプラグインフォルダへ自動配置され、
起動と同時にコマンド監視を開始します（「プラグイン」メニューの
「Muse連携: 停止」で停止、ファイルを削除して再読み込みで無効化）。

- コマンド: `%LocalAppData%\AITool.Modeling3D\commands\<任意>.json`
- 結果: `%LocalAppData%\AITool.Modeling3D\commands\results\<同名>.json`
  （`{"ok": true, "result": ...}` / `{"ok": false, "error": "..."}`）
- 変更系コマンドはUndo履歴に入ります

| action | パラメータ |
|---|---|
| `objects` | （シーン・アクティブ・オブジェクト一覧） |
| `create_primitive` | `kind`, `name?`, `position?`/`rotation?`/`scale?`/`color?` |
| `add_mesh` | `name`, `vertices`, `faces`, `uvs?`, トランスフォーム任意 |
| `set_transform` | `name`, `position?`/`rotation?`/`scale?`/`color?`/`visible?` |
| `select` / `delete` | `name` |
| `add_mirror` | `name`, `axis?`（X/Y/Z） |
| `materials` | （マテリアル一覧） |
| `create_material` | `name`, `color?` |
| `assign_material` | `name`, `material` |
| `assign_material_to_faces` | `name`, `material`, `faces` |
| `script` | `code`（`api` を使える任意のPythonコード） |

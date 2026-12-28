using System.Numerics;
using AITool.Modeling3D.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace AITool.Modeling3D;

public sealed partial class MainWindow
{
    // ---------- menus ----------

    private MenuBar BuildMenuBar()
    {
        var bar = new MenuBar();

        var file = new MenuBarItem { Title = "ファイル" };
        file.Items.Add(MenuItem("新規シーン (Ctrl+N)", () => _ = NewSceneAsync()));
        file.Items.Add(MenuItem("開く... (Ctrl+O) [FBX / .ai3d]", () => _ = OpenAsync()));
        file.Items.Add(MenuItem("FBXをインポート...", () => _ = ImportFbxAsync()));
        file.Items.Add(new MenuFlyoutSeparator());
        file.Items.Add(MenuItem("プロジェクトを保存 (Ctrl+S)",
            () => _ = SaveProjectAsync(saveAs: false)));
        file.Items.Add(MenuItem("プロジェクトを名前を付けて保存...",
            () => _ = SaveProjectAsync(saveAs: true)));
        file.Items.Add(new MenuFlyoutSeparator());
        file.Items.Add(MenuItem("FBXを書き出し (バイナリ)...",
            () => _ = ExportFbxAsync(binary: true)));
        file.Items.Add(MenuItem("FBXを書き出し (ASCII)...",
            () => _ = ExportFbxAsync(binary: false)));
        file.Items.Add(new MenuFlyoutSeparator());
        file.Items.Add(MenuItem("終了", Close));
        bar.Items.Add(file);

        var edit = new MenuBarItem { Title = "編集" };
        edit.Items.Add(MenuItem("元に戻す (Ctrl+Z)", Undo));
        edit.Items.Add(MenuItem("やり直し (Ctrl+Y)", Redo));
        edit.Items.Add(new MenuFlyoutSeparator());
        edit.Items.Add(MenuItem("複製 (Ctrl+D)", DuplicateSelected));
        edit.Items.Add(MenuItem("削除 (Delete)", DeleteSelected));
        edit.Items.Add(new MenuFlyoutSeparator());
        edit.Items.Add(MenuItem("すべて選択", SelectAll));
        edit.Items.Add(MenuItem("選択解除", DeselectAll));
        bar.Items.Add(edit);

        var create = new MenuBarItem { Title = "作成" };
        foreach (var (label, baseName, factory, icon) in PrimitiveFactories())
        {
            var capturedName = baseName;
            var capturedFactory = factory;
            var item = MenuItem(label,
                () => AddPrimitive(capturedName, capturedFactory));
            item.Icon = MenuIcon(icon);
            create.Items.Add(item);
        }
        bar.Items.Add(create);

        var mesh = new MenuBarItem { Title = "メッシュ" };
        mesh.Items.Add(MenuItem("押し出し (選択フェース/エッジ)", StartExtrude));
        mesh.Items.Add(MenuItem("エッジループ (選択エッジ)", EdgeLoopActive));
        mesh.Items.Add(MenuItem("エッジオフセット (選択エッジ)", EdgeOffsetActive));
        mesh.Items.Add(MenuItem("面を差し込む (I)", InsetActive));
        mesh.Items.Add(new MenuFlyoutSeparator());
        mesh.Items.Add(MenuItem("スムーズシェーディング", () => SetSmooth(true)));
        mesh.Items.Add(MenuItem("フラットシェーディング", () => SetSmooth(false)));
        bar.Items.Add(mesh);

        var objectMenu = new MenuBarItem { Title = "オブジェクト" };
        objectMenu.Items.Add(MenuItem("ミラー X", () => MirrorActive(Axis.X)));
        objectMenu.Items.Add(MenuItem("ミラー Y", () => MirrorActive(Axis.Y)));
        objectMenu.Items.Add(MenuItem("ミラー Z", () => MirrorActive(Axis.Z)));
        objectMenu.Items.Add(new MenuFlyoutSeparator());
        objectMenu.Items.Add(MenuItem("選択フェースを分離", SeparateSelectedFaces));
        objectMenu.Items.Add(MenuItem("選択オブジェクトを結合", CombineSelected));
        objectMenu.Items.Add(MenuItem("原点を中心へ移動", CenterOriginActive));
        objectMenu.Items.Add(new MenuFlyoutSeparator());
        var vertexMenu = new MenuFlyoutSubItem { Text = "頂点" };
        vertexMenu.Items.Add(MenuItem("頂点を接続 (J)", ConnectVerticesActive));
        vertexMenu.Items.Add(MenuItem("頂点をマージ...", () => _ = MergeAsync()));
        objectMenu.Items.Add(vertexMenu);
        var faceMenu = new MenuFlyoutSubItem { Text = "面" };
        faceMenu.Items.Add(MenuItem("面を張る (G)", MakeFaceActive));
        faceMenu.Items.Add(MenuItem("細分化", SubdivideActive));
        faceMenu.Items.Add(MenuItem("三角化", TriangulateActive));
        faceMenu.Items.Add(MenuItem("法線を反転", FlipActive));
        objectMenu.Items.Add(faceMenu);
        bar.Items.Add(objectMenu);

        var view = new MenuBarItem { Title = "表示" };
        view.Items.Add(MenuItem("UVエディタ", OpenUvEditor));
        view.Items.Add(new MenuFlyoutSeparator());
        view.Items.Add(MenuItem("選択にフォーカス (F)", FrameSelection));
        view.Items.Add(MenuItem("全体を表示 (A)", FrameAll));
        view.Items.Add(new MenuFlyoutSeparator());
        view.Items.Add(MenuItem("ワイヤーフレーム (4)", () =>
        {
            SetShading(ShadingMode.Wireframe);
        }));
        view.Items.Add(MenuItem("ソリッド (5)", () =>
        {
            SetShading(ShadingMode.Solid);
        }));
        view.Items.Add(MenuItem("マテリアル (6)", () =>
        {
            SetShading(ShadingMode.Material);
        }));
        bar.Items.Add(view);

        bar.Items.Add(BuildPluginMenu());

        var settings = new MenuBarItem { Title = "設定" };
        settings.Items.Add(MenuItem("設定を開く...", OpenSettings));
        bar.Items.Add(settings);

        var help = new MenuBarItem { Title = "ヘルプ" };
        help.Items.Add(MenuItem("操作ガイド (Maya式 / Unity座標)",
            () => _ = ShowHelpAsync()));
        bar.Items.Add(help);

        return bar;
    }

    private static MenuFlyoutItem MenuItem(string text, Action action)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += (_, _) => action();
        return item;
    }

    // ---------- scene commands ----------

    private void AddPrimitive(string baseName, Func<string, MeshObject> factory)
    {
        var obj = factory(_scene.UniqueName(baseName));
        var (min, max) = obj.BoundsWorld();
        var center = (min + max) * 0.5f;
        var viewTarget = _activeView == ViewKind.Perspective
            ? _camTarget
            : _orthoStates[_activeView].Target;
        var desiredCenter = new Vector3(
            viewTarget.X, baseName == "Plane" ? 0 : 0.5f, viewTarget.Z);
        obj.Position += desiredCenter - center;
        obj.Material = new MaterialDef
        {
            Name = $"{obj.Name}Material",
            R = 0.75,
            G = 0.75,
            B = 0.78,
        };
        Execute(() =>
        {
            _scene.Objects.Add(obj);
            SelectObject(obj.Id, additive: false);
            _mode = ComponentMode.Object;
        }, "@:作成");
    }

    private void DuplicateSelected()
    {
        var sources = SelectedObjects;
        if (sources.Count == 0) return;
        Execute(() =>
        {
            _selectedObjects.Clear();
            foreach (var source in sources)
            {
                var clone = source.Clone();
                clone.Id = Guid.NewGuid();
                clone.Name = _scene.UniqueName(source.Name);
                clone.Position += new Vector3(0.5f, 0, 0);
                clone.Locked = false;
                _scene.Objects.Add(clone);
                _selectedObjects.Add(clone.Id);
                _activeObjectId = clone.Id;
            }
            ClearComponentSelection();
        }, "@:複製");
    }

    private void DeleteSelected()
    {
        if (_mode == ComponentMode.Object
                ? BlockIfLocked(SelectedObjects)
                : ActiveLocked())
            return;
        switch (_mode)
        {
            case ComponentMode.Object:
                if (_selectedObjects.Count == 0) return;
                Execute(() =>
                {
                    _scene.Objects.RemoveAll(o => _selectedObjects.Contains(o.Id));
                    _selectedObjects.Clear();
                    _activeObjectId = null;
                    ClearComponentSelection();
                }, "@:削除");
                break;
            case ComponentMode.Vertex:
                if (ActiveObject is not { } vertexObject ||
                    _selectedVertices.Count == 0) return;
                Execute(() =>
                {
                    MeshOps.DeleteVertices(vertexObject, _selectedVertices);
                    ClearComponentSelection();
                });
                break;
            case ComponentMode.Edge:
                if (ActiveObject is not { } edgeObject ||
                    _selectedEdges.Count == 0) return;
                Execute(() =>
                {
                    var faces = Enumerable.Range(0, edgeObject.Faces.Count)
                        .Where(i =>
                        {
                            var face = edgeObject.Faces[i];
                            return _selectedEdges.Any(edge =>
                                face.Contains(edge.A) && face.Contains(edge.B));
                        })
                        .ToList();
                    MeshOps.DeleteFaces(edgeObject, faces);
                    ClearComponentSelection();
                });
                break;
            case ComponentMode.Face:
                if (ActiveObject is not { } faceObject ||
                    _selectedFaces.Count == 0) return;
                Execute(() =>
                {
                    MeshOps.DeleteFaces(faceObject, _selectedFaces);
                    ClearComponentSelection();
                });
                break;
        }
    }

    private void SelectAll()
    {
        switch (_mode)
        {
            case ComponentMode.Object:
                foreach (var obj in _scene.Objects) _selectedObjects.Add(obj.Id);
                _activeObjectId ??= _scene.Objects.FirstOrDefault()?.Id;
                break;
            case ComponentMode.Vertex:
                if (ActiveObject is { } v)
                    for (var i = 0; i < v.Vertices.Count; i++)
                        _selectedVertices.Add(i);
                break;
            case ComponentMode.Edge:
                if (ActiveObject is { } e)
                    foreach (var edge in e.GetEdges()) _selectedEdges.Add(edge);
                break;
            case ComponentMode.Face:
                if (ActiveObject is { } f)
                    for (var i = 0; i < f.Faces.Count; i++)
                        _selectedFaces.Add(i);
                break;
        }
        RefreshAll();
    }

    private void DeselectAll()
    {
        _selectedObjects.Clear();
        _activeObjectId = null;
        ClearComponentSelection();
        RefreshAll();
    }

    private bool BlockIfLocked(IEnumerable<MeshObject> objects)
    {
        if (!objects.Any(o => o.Locked)) return false;
        UpdateStatus("編集ロック中のオブジェクトは編集できません。アウトライナの鍵アイコンで解除してください。");
        return true;
    }

    private bool ActiveLocked() =>
        ActiveObject is { Locked: true } && BlockIfLocked(new[] { ActiveObject });

    // ---------- mesh operations ----------

    /// <summary>
    /// Handle-driven extrude: pressing extrude with faces selected creates
    /// the caps in place and switches to dragging them with the current
    /// tool's handle. Releasing the drag confirms the extrusion there;
    /// Esc cancels back to the pre-extrude state.
    /// </summary>
    private void StartExtrude()
    {
        if (_extrudeDragMode) return;
        var edgeMode = _mode == ComponentMode.Edge &&
            _selectedEdges.Count > 0;
        if (!edgeMode && !EnsureFaceSelection()) return;
        if (edgeMode && ActiveLocked()) return;
        if (ActiveObject is not { } obj) return;
        if (_tool == Tool.Select) SelectTool(Tool.Move);
        _extrudeSnapshot = _scene.Clone();
        _extrudeFacesBefore = new HashSet<int>(_selectedFaces);
        _extrudeEdgesBefore =
            new HashSet<(int A, int B)>(_selectedEdges);
        _extrudeEdgesMode = edgeMode;
        _extrudeStartVertexCount = obj.Vertices.Count;
        Execute(() =>
        {
            if (edgeMode)
            {
                var created = MeshOps.ExtrudeEdges(obj,
                    _selectedEdges.ToList());
                _selectedEdges.Clear();
                foreach (var edge in created) _selectedEdges.Add(edge);
            }
            else
            {
                var caps = MeshOps.ExtrudeFaces(obj, _selectedFaces, 0f);
                _selectedFaces.Clear();
                foreach (var cap in caps) _selectedFaces.Add(cap);
            }
        });
        _extrudeDragMode = true;
        UpdateStatus(_tool switch
        {
            Tool.Scale => "押し出し: スケールハンドルをドラッグ（各フェース中心が原点）。離すと確定、Escでキャンセル",
            Tool.Rotate => "押し出し: 回転ハンドルをドラッグ。離すと確定、Escでキャンセル",
            _ => "押し出し: 移動ハンドルをドラッグ。離した位置まで押し出して確定、Escでキャンセル",
        });
    }

    private void ConfirmExtrude()
    {
        _extrudeDragMode = false;
        _extrudeSnapshot = null;
        // Merge cap vertices that ended up at the same coordinates
        // (e.g. adjacent faces extruded together) and drop the
        // degenerate/duplicate faces that creates.
        if (ActiveObject is { } obj)
        {
            if (_extrudeEdgesMode)
            {
                var positions = _selectedEdges
                    .Select(e => (obj.Vertices[e.A], obj.Vertices[e.B]))
                    .ToList();
                MeshOps.MergeCoincidentCreated(obj,
                    new List<int>(), _extrudeStartVertexCount);
                _selectedEdges.Clear();
                foreach (var (pa, pb) in positions)
                {
                    var a = obj.Vertices.FindIndex(v => v == pa);
                    var b = obj.Vertices.FindIndex(v => v == pb);
                    if (a >= 0 && b >= 0 && a != b)
                        _selectedEdges.Add(a < b ? (a, b) : (b, a));
                }
            }
            else
            {
                var caps = MeshOps.MergeCoincidentCreated(obj,
                    _selectedFaces.ToList(), _extrudeStartVertexCount);
                _selectedFaces.Clear();
                foreach (var cap in caps) _selectedFaces.Add(cap);
            }
            RefreshAll();
        }
        _extrudeEdgesMode = false;
        UpdateStatus("押し出しを確定しました。");
    }

    private void CancelExtrude()
    {
        if (_extrudeSnapshot != null) _scene = _extrudeSnapshot;
        _extrudeDragMode = false;
        _extrudeSnapshot = null;
        _selectedFaces.Clear();
        _selectedFaces.UnionWith(_extrudeFacesBefore);
        _selectedEdges.Clear();
        _selectedEdges.UnionWith(_extrudeEdgesBefore);
        _extrudeEdgesMode = false;
        RefreshAll();
        UpdateStatus("押し出しをキャンセルしました。");
    }

    /// <summary>
    /// Blender Inset Faces modal: I / menu enters, mouse movement
    /// adjusts thickness from 0, Ctrl+mouse adjusts depth,
    /// Shift = precision, I toggles Individual, O toggles Outset,
    /// B toggles Boundary, LMB/Enter confirms, RMB/Esc cancels.
    /// Toggle states are kept for the next invocation like Blender.
    /// </summary>
    private void InsetActive()
    {
        if (!EnsureFaceSelection()) return;
        _insetMode = true;
        _insetFaces.Clear();
        _insetFaces.AddRange(_selectedFaces);
        _insetThickness = 0;
        _insetDepth = 0;
        _insetStartPoint = _lastPointerPoint;
        SyncToolSettings();
        RenderViewport();
        UpdateInsetStatus();
    }

    private void UpdateInsetStatus() =>
        UpdateStatus($"面を差し込む: 厚み {_insetThickness:0.###}m、" +
            $"深さ {_insetDepth:0.###}m" +
            $"{(_insetIndividual ? "、個別[I]" : "")}" +
            $"{(_insetOutset ? "、外側[O]" : "")}" +
            $"{(_insetBoundary ? "" : "、境界なし[B]")}" +
            "（Ctrl:深さ Shift:微調整 I:個別 O:外側 B:境界 " +
            "クリック/Enter:確定 Esc/右クリック:キャンセル）");

    private void ConfirmInset()
    {
        _insetMode = false;
        SyncToolSettings();
        if (ActiveObject is not { } obj || _insetFaces.Count == 0)
        {
            _insetFaces.Clear();
            RefreshAll();
            return;
        }
        var faces = _insetFaces.ToList();
        _insetFaces.Clear();
        var thickness = _insetThickness;
        var depth = _insetDepth;
        var individual = _insetIndividual;
        var outset = _insetOutset;
        var boundary = _insetBoundary;
        Execute(() =>
        {
            var inner = MeshOps.InsetFacesBlender(obj, faces,
                thickness, depth, individual, outset, boundary);
            _selectedFaces.Clear();
            foreach (var face in inner) _selectedFaces.Add(face);
        }, "@:面を差し込む");
        UpdateStatus($"面を差し込みました（厚み {thickness:0.###}m、" +
            $"深さ {depth:0.###}m" +
            $"{(individual ? "、個別" : "")}" +
            $"{(outset ? "、外側" : "")}）。");
    }

    private void CancelInset()
    {
        _insetMode = false;
        SyncToolSettings();
        _insetFaces.Clear();
        RefreshAll();
        UpdateStatus("面の差し込みをキャンセルしました。");
    }

    private bool EnsureEdgeSelection()
    {
        if (ActiveLocked()) return false;
        if (ActiveObject == null)
        {
            _ = ShowMessageAsync("オブジェクトが選択されていません。");
            return false;
        }
        if (_mode != ComponentMode.Edge || _selectedEdges.Count == 0)
        {
            SetComponentMode(ComponentMode.Edge);
            _ = ShowMessageAsync(
                "エッジモードに切り替えました。ループを通すエッジを選択してください。");
            return false;
        }
        return true;
    }

    /// <summary>
    /// Edge-loop placement mode: the loop is added for the selected edge.
    /// Dragging along the edge positions the loop at that point on the
    /// edge; a plain click places it at the edge center. Esc cancels.
    /// </summary>
    private void EdgeLoopActive()
    {
        if (ActiveLocked()) return;
        if (ActiveObject == null)
        {
            _ = ShowMessageAsync("オブジェクトが選択されていません。");
            return;
        }
        if (_mode != ComponentMode.Edge) SetComponentMode(ComponentMode.Edge);
        _edgeLoopMode = true;
        _edgeLoopEdge = _selectedEdges.Count > 0 ? _selectedEdges.First() : null;
        _edgeLoopFraction = 0.5f;
        RenderViewport();
        UpdateStatus(_edgeLoopEdge != null
            ? "エッジループ: エッジに沿ってドラッグで位置を指定、クリックで中心に配置、Escでキャンセル"
            : "エッジループ: ループを通すエッジをクリック（中心）またはドラッグ（位置指定）、Escでキャンセル");
    }

    private void ConfirmEdgeLoop(float fraction)
    {
        _edgeLoopMode = false;
        if (ActiveObject is not { } obj || _edgeLoopEdge is not { } edge)
        {
            _edgeLoopEdge = null;
            RefreshAll();
            return;
        }
        _edgeLoopEdge = null;
        var created = new List<(int A, int B)>();
        Execute(() =>
        {
            created = MeshOps.InsertEdgeLoop(obj, edge, fraction);
            _selectedEdges.Clear();
            foreach (var e in created) _selectedEdges.Add(e);
        });
        UpdateStatus(created.Count > 0
            ? $"エッジループを挿入しました（{created.Count}エッジ、位置 {fraction:P0}）。"
            : "四角形フェースのストリップが見つかりませんでした。");
    }

    private void CancelEdgeLoop()
    {
        _edgeLoopMode = false;
        _edgeLoopEdge = null;
        RenderViewport();
        UpdateStatus("エッジループをキャンセルしました。");
    }

    /// <summary>
    /// Edge-offset placement mode: dragging away from the selected edge
    /// widens the offset of the two new loops; releasing confirms. A plain
    /// click uses the default amount. Esc cancels.
    /// </summary>
    /// <summary>
    /// Bevel placement mode: pressing the button does not execute;
    /// clicking the target edge confirms with the tool-settings
    /// width, dragging adjusts the width and release confirms.
    /// Esc/right-click cancels.
    /// </summary>
    private void BevelActive()
    {
        if (ActiveLocked()) return;
        if (ActiveObject is not { } obj)
        {
            _ = ShowMessageAsync("オブジェクトが選択されていません。");
            return;
        }
        if (_mode != ComponentMode.Edge) SetComponentMode(ComponentMode.Edge);
        _bevelMode = true;
        _bevelEdges.Clear();
        _bevelEdges.AddRange(_selectedEdges);
        _bevelDragWidth = _bevelWidth;
        RenderViewport();
        UpdateStatus(_bevelEdges.Count > 0
            ? $"ベベル: 対象エッジ（{_bevelEdges.Count}本）をクリックで確定、" +
              $"ドラッグで幅調整（現在 {_bevelWidth:0.###}m、" +
              $"{_bevelSegments}セグメント）。Escでキャンセル。"
            : "ベベル: 対象エッジをクリックで確定、ドラッグで幅調整。" +
              "Escでキャンセル。");
    }

    private void ConfirmBevel(float width)
    {
        _bevelMode = false;
        if (ActiveObject is not { } obj || _bevelEdges.Count == 0)
        {
            _bevelEdges.Clear();
            RefreshAll();
            return;
        }
        var edges = _bevelEdges.ToList();
        _bevelEdges.Clear();
        _bevelWidth = width;
        var created = new List<(int A, int B)>();
        Execute(() =>
        {
            created = MeshOps.BevelEdges(obj, edges, width,
                _bevelSegments, _bevelProfile);
            _selectedVertices.Clear();
            _selectedFaces.Clear();
            _selectedEdges.Clear();
            foreach (var e in created) _selectedEdges.Add(e);
        });
        UpdateStatus(created.Count > 0
            ? $"ベベルを作成しました（幅 {width:0.###}m、" +
              $"{_bevelSegments}セグメント、プロファイル {_bevelProfile:0.##}）。"
            : "ベベルを作成できませんでした。");
    }

    /// <summary>
    /// Blender-style knife: click points on the active object's
    /// surface to lay a cut polyline (snapping to vertices/edges),
    /// Enter or right-click confirms, Esc cancels.
    /// </summary>
    /// <summary>
    /// Blender-style face fill: creates a face from the selected
    /// edges (when they form a cycle) or selected vertices.
    /// </summary>
    private void MakeFaceActive()
    {
        if (ActiveObject is not { } obj)
        {
            UpdateStatus("面を張るにはオブジェクトを選択してください。");
            return;
        }
        if (ActiveLocked()) return;
        var vertices = _mode switch
        {
            ComponentMode.Vertex => _selectedVertices.ToList(),
            ComponentMode.Edge => _selectedEdges
                .SelectMany(e => new[] { e.A, e.B }).Distinct().ToList(),
            ComponentMode.Face => _selectedFaces
                .Where(f => f >= 0 && f < obj.Faces.Count)
                .SelectMany(f => obj.Faces[f]).Distinct().ToList(),
            _ => new List<int>(),
        };
        var edges = _mode == ComponentMode.Edge
            ? _selectedEdges.ToList()
            : new List<(int A, int B)>();
        if (vertices.Count < 3)
        {
            UpdateStatus("面を張るには頂点またはエッジを3つ以上" +
                "選択してください。");
            return;
        }
        var created = -1;
        Execute(() => created = MeshOps.MakeFace(obj, vertices, edges),
            "@:面を張る");
        if (created < 0)
        {
            UpdateStatus("面を作成できませんでした" +
                "（既に同じ面があるか、選択が不足しています）。");
            return;
        }
        _mode = ComponentMode.Face;
        ClearComponentSelection();
        _selectedFaces.Add(created);
        RefreshAll();
        UpdateStatus("面を作成しました。");
    }

    private void KnifeActive()
    {
        if (ActiveLocked()) return;
        if (ActiveObject == null)
        {
            _ = ShowMessageAsync("オブジェクトが選択されていません。");
            return;
        }
        _knifeMode = true;
        _knifePoints.Clear();
        _knifeHover = null;
        RenderViewport();
        UpdateStatus("ナイフ: 表面をクリックしてカット点を置き、" +
            "Enter/右クリックで確定、Escでキャンセル。");
    }

    private void ConfirmKnife()
    {
        _knifeMode = false;
        _knifeHover = null;
        if (ActiveObject is not { } obj || _knifePoints.Count < 2)
        {
            _knifePoints.Clear();
            RenderViewport();
            UpdateStatus("ナイフをキャンセルしました。");
            return;
        }
        var points = _knifePoints.ToList();
        _knifePoints.Clear();
        var created = new List<(int A, int B)>();
        Execute(() =>
        {
            created = MeshOps.KnifeCut(obj, points);
            _selectedVertices.Clear();
            _selectedFaces.Clear();
            _selectedEdges.Clear();
            foreach (var e in created) _selectedEdges.Add(e);
        });
        if (_mode != ComponentMode.Edge)
            SetComponentMode(ComponentMode.Edge);
        UpdateStatus(created.Count > 0
            ? $"ナイフでカットしました（新しいエッジ {created.Count}本）。"
            : "ナイフでカットできませんでした。");
    }

    private void CancelKnife()
    {
        _knifeMode = false;
        _knifePoints.Clear();
        _knifeHover = null;
        RenderViewport();
        UpdateStatus("ナイフをキャンセルしました。");
    }

    private void CancelBevel()
    {
        _bevelMode = false;
        _bevelEdges.Clear();
        RenderViewport();
        UpdateStatus("ベベルをキャンセルしました。");
    }

    private void EdgeOffsetActive()
    {
        if (ActiveLocked()) return;
        if (ActiveObject == null)
        {
            _ = ShowMessageAsync("オブジェクトが選択されていません。");
            return;
        }
        if (_mode != ComponentMode.Edge) SetComponentMode(ComponentMode.Edge);
        _edgeOffsetMode = true;
        _edgeOffsetEdges.Clear();
        _edgeOffsetEdges.AddRange(_selectedEdges);
        _edgeOffsetAmount = 0.2f;
        RenderViewport();
        UpdateStatus(_edgeOffsetEdges.Count > 0
            ? $"エッジオフセット: {_edgeOffsetEdges.Count}エッジ連動、ドラッグで量を指定、クリックで既定量 (20%)、Escでキャンセル"
            : "エッジオフセット: エッジをクリック（既定量）またはドラッグ（量を指定）、Escでキャンセル");
    }

    private void ConfirmEdgeOffset(float amount)
    {
        _edgeOffsetMode = false;
        if (ActiveObject is not { } obj || _edgeOffsetEdges.Count == 0)
        {
            _edgeOffsetEdges.Clear();
            RefreshAll();
            return;
        }
        var edges = _edgeOffsetEdges.ToList();
        _edgeOffsetEdges.Clear();
        var created = new List<(int A, int B)>();
        Execute(() =>
        {
            created = MeshOps.OffsetEdges(obj, edges, amount);
            _selectedEdges.Clear();
            foreach (var e in created) _selectedEdges.Add(e);
        });
        UpdateStatus(created.Count > 0
            ? $"エッジオフセットを作成しました（{created.Count}エッジ、量 {amount:P0}）。"
            : "四角形フェースのストリップが見つかりませんでした。");
    }

    private void CancelEdgeOffset()
    {
        _edgeOffsetMode = false;
        _edgeOffsetEdges.Clear();
        RenderViewport();
        UpdateStatus("エッジオフセットをキャンセルしました。");
    }

    /// <summary>
    /// Connect-vertices tool (J): with multiple vertices selected, adds
    /// edges connecting them across their faces.
    /// </summary>
    private void ConnectVerticesActive()
    {
        if (ActiveLocked()) return;
        if (ActiveObject is not { } obj)
        {
            _ = ShowMessageAsync("オブジェクトが選択されていません。");
            return;
        }
        if (_mode != ComponentMode.Vertex || _selectedVertices.Count < 2)
        {
            if (_mode != ComponentMode.Vertex)
                SetComponentMode(ComponentMode.Vertex);
            UpdateStatus(
                "頂点を接続: 接続したい頂点を2つ以上選択してから J キーまたはメニューで実行してください。");
            return;
        }
        var selected = _selectedVertices.ToArray();
        var created = new List<(int A, int B)>();
        Execute(() => created = MeshOps.ConnectVertices(obj, selected));
        UpdateStatus(created.Count > 0
            ? $"頂点を接続しました（{created.Count}エッジ追加）。"
            : "接続できる頂点の組み合わせがありませんでした（同じフェース上の未接続の頂点が必要です）。");
    }

    private bool EnsureFaceSelection()
    {
        if (ActiveLocked()) return false;
        if (ActiveObject == null)
        {
            _ = ShowMessageAsync("オブジェクトが選択されていません。");
            return false;
        }
        if (_mode != ComponentMode.Face || _selectedFaces.Count == 0)
        {
            SetComponentMode(ComponentMode.Face);
            _ = ShowMessageAsync(
                "フェースモードに切り替えました。押し出し/インセットするフェースを選択してください。");
            return false;
        }
        return true;
    }

    private void SubdivideActive()
    {
        if (ActiveObject is not { } obj || ActiveLocked()) return;
        Execute(() =>
        {
            MeshOps.Subdivide(obj);
            ClearComponentSelection();
        });
    }

    private void FlipActive()
    {
        if (ActiveObject is not { } obj || ActiveLocked()) return;
        Execute(() => MeshOps.FlipNormals(obj));
    }

    private void TriangulateActive()
    {
        if (ActiveObject is not { } obj || ActiveLocked()) return;
        Execute(() =>
        {
            MeshOps.Triangulate(obj);
            ClearComponentSelection();
        });
    }

    private async Task MergeAsync()
    {
        if (ActiveObject is not { } obj || ActiveLocked()) return;
        var threshold = await ShowNumberDialogAsync("頂点をマージ",
            "しきい値 (m)", 0.001, 0, 1);
        if (threshold is not { } value) return;
        var removed = 0;
        Execute(() =>
        {
            removed = MeshOps.MergeByDistance(obj, (float)value);
            ClearComponentSelection();
        });
        UpdateStatus($"頂点を {removed} 個マージしました。");
    }

    private void MirrorActive(Axis axis)
    {
        if (ActiveObject is not { } obj || ActiveLocked()) return;
        Execute(() => MeshOps.Mirror(obj, axis));
    }

    private void SeparateSelectedFaces()
    {
        if (ActiveLocked()) return;
        if (ActiveObject is not { } obj || _selectedFaces.Count == 0)
        {
            _ = ShowMessageAsync("分離するフェースをフェースモードで選択してください。");
            return;
        }
        Execute(() =>
        {
            var separated = MeshOps.SeparateFaces(obj, _selectedFaces,
                _scene.UniqueName($"{obj.Name}Part"));
            if (separated != null)
            {
                _scene.Objects.Add(separated);
                SelectObject(separated.Id, additive: false);
                _mode = ComponentMode.Object;
            }
        });
    }

    private void CombineSelected()
    {
        var objects = SelectedObjects;
        if (BlockIfLocked(objects)) return;
        if (objects.Count < 2)
        {
            _ = ShowMessageAsync("結合するオブジェクトを2つ以上選択してください。");
            return;
        }
        Execute(() =>
        {
            var combined = MeshOps.Combine(objects,
                _scene.UniqueName("Combined"));
            _scene.Objects.RemoveAll(o => objects.Contains(o));
            _scene.Objects.Add(combined);
            SelectObject(combined.Id, additive: false);
            _mode = ComponentMode.Object;
        }, "@:結合");
    }

    private void CenterOriginActive()
    {
        if (ActiveObject is not { } obj || ActiveLocked()) return;
        Execute(() => MeshOps.CenterOrigin(obj));
    }

    private void SetSmooth(bool smooth)
    {
        var objects = SelectedObjects;
        if (objects.Count == 0) return;
        Execute(() =>
        {
            foreach (var obj in objects) obj.SmoothShading = smooth;
        });
    }

    // ---------- file IO ----------

    private async Task NewSceneAsync()
    {
        if (!await ConfirmDiscardIfDirtyAsync()) return;
        _scene = new SceneDocument();
        _history.Clear();
        _filePath = null;
        _dirty = false;
        _selectedObjects.Clear();
        _activeObjectId = null;
        ClearComponentSelection();
        _mode = ComponentMode.Object;
        RefreshAll();
    }

    private async Task OpenAsync()
    {
        if (!await ConfirmDiscardIfDirtyAsync()) return;
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add(".fbx");
        picker.FileTypeFilter.Add(ProjectFile.Extension);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;
        try
        {
            var scene = await LoadSceneFileAsync(file);
            scene.Name = Path.GetFileNameWithoutExtension(file.Name);
            ReplaceScene(scene, file.Path);
            FrameAll();
        }
        catch (Exception ex)
        {
            await ShowMessageAsync($"開けませんでした。\n{ex.Message}");
        }
    }

    private async Task ImportFbxAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add(".fbx");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;
        try
        {
            var imported = await LoadSceneFileAsync(file);
            Execute(() =>
            {
                _selectedObjects.Clear();
                foreach (var obj in imported.Objects)
                {
                    obj.Id = Guid.NewGuid();
                    obj.Name = _scene.UniqueName(obj.Name);
                    _scene.Objects.Add(obj);
                    _selectedObjects.Add(obj.Id);
                    _activeObjectId = obj.Id;
                }
                _mode = ComponentMode.Object;
                ClearComponentSelection();
            });
            UpdateStatus($"FBXをインポートしました: {imported.Objects.Count}オブジェクト");
        }
        catch (Exception ex)
        {
            await ShowMessageAsync($"インポートできませんでした。\n{ex.Message}");
        }
    }

    private static async Task<SceneDocument> LoadSceneFileAsync(StorageFile file)
    {
        if (file.FileType.Equals(ProjectFile.Extension,
                StringComparison.OrdinalIgnoreCase))
        {
            var json = await FileIO.ReadTextAsync(file);
            return ProjectFile.LoadFromString(json);
        }
        var buffer = await FileIO.ReadBufferAsync(file);
        var bytes = new byte[buffer.Length];
        using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer))
        {
            reader.ReadBytes(bytes);
        }
        return Fbx.Import(bytes);
    }

    private void ReplaceScene(SceneDocument scene, string path)
    {
        _scene = scene;
        _history.Clear();
        _filePath = path;
        _dirty = false;
        _selectedObjects.Clear();
        ClearComponentSelection();
        _mode = ComponentMode.Object;
        if (_scene.Objects.Count > 0)
        {
            _selectedObjects.Add(_scene.Objects[0].Id);
            _activeObjectId = _scene.Objects[0].Id;
        }
        else
        {
            _activeObjectId = null;
        }
        RefreshAll();
    }

    private async Task<bool> SaveProjectAsync(bool saveAs)
    {
        var path = _filePath;
        if (saveAs || path == null ||
            !path.EndsWith(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = _scene.Name,
            };
            picker.FileTypeChoices.Add("AITool 3DModeling プロジェクト",
                new List<string> { ProjectFile.Extension });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
            var file = await picker.PickSaveFileAsync();
            if (file == null) return false;
            path = file.Path;
        }
        try
        {
            var storageFile = await StorageFile.GetFileFromPathAsync(path)
                .AsTask().ContinueWith(task =>
                    task.IsCompletedSuccessfully ? task.Result : null);
            var json = ProjectFile.SaveToString(_scene);
            if (storageFile != null)
                await FileIO.WriteTextAsync(storageFile, json);
            else
                await File.WriteAllTextAsync(path, json);
            _filePath = path;
            _dirty = false;
            UpdateTitle();
            UpdateStatus($"プロジェクトを保存しました: {Path.GetFileName(path)}");
            return true;
        }
        catch (Exception ex)
        {
            await ShowMessageAsync($"保存できませんでした。\n{ex.Message}");
            return false;
        }
    }

    private async Task ExportFbxAsync(bool binary)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = _scene.Name,
        };
        picker.FileTypeChoices.Add(
            binary ? "FBX (バイナリ)" : "FBX (ASCII)",
            new List<string> { ".fbx" });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var file = await picker.PickSaveFileAsync();
        if (file == null) return;
        try
        {
            var options = new FbxExportOptions
            {
                Scale = _settings.FbxExportScale,
                ApplyModifiers = _settings.FbxApplyModifiers,
                IncludeHiddenObjects = _settings.FbxIncludeHiddenObjects,
                Triangulate = _settings.FbxTriangulate,
            };
            if (binary)
            {
                var bytes = Fbx.ExportBinary(_scene, options);
                var buffer = Windows.Security.Cryptography.CryptographicBuffer
                    .CreateFromByteArray(bytes);
                await FileIO.WriteBufferAsync(file, buffer);
            }
            else
            {
                await FileIO.WriteTextAsync(file,
                    Fbx.ExportAscii(_scene, options));
            }
            UpdateStatus($"FBXを書き出しました: {file.Name}" +
                         $" ({(binary ? "バイナリ" : "ASCII")}, Unity座標→FBX軸変換済み)");
        }
        catch (Exception ex)
        {
            await ShowMessageAsync($"書き出せませんでした。\n{ex.Message}");
        }
    }

    // ---------- dialogs ----------

    private async Task ShowMessageAsync(string message)
    {
        var dialog = new ContentDialog
        {
            Title = "AITool 3DModeling",
            Content = message,
            CloseButtonText = "OK",
            XamlRoot = _root.XamlRoot,
        };
        await dialog.ShowAsync();
    }

    /// <summary>
    /// Closing with unsaved changes asks first (save / discard /
    /// cancel); the close proceeds only after confirmation.
    /// </summary>
    private async void OnAppWindowClosing(
        Microsoft.UI.Windowing.AppWindow sender,
        Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (_closeConfirmed || !_dirty) return;
        args.Cancel = true;
        if (await ConfirmDiscardIfDirtyAsync())
        {
            _closeConfirmed = true;
            _uvWindow?.Close();
            Close();
        }
    }

    private async Task<bool> ConfirmDiscardIfDirtyAsync()
    {
        if (!_dirty) return true;
        var dialog = new ContentDialog
        {
            Title = "未保存の変更があります",
            Content = "現在のシーンの変更をプロジェクトに保存しますか？",
            PrimaryButtonText = "保存する",
            SecondaryButtonText = "保存しない",
            CloseButtonText = "キャンセル",
            XamlRoot = _root.XamlRoot,
        };
        var result = await dialog.ShowAsync();
        return result switch
        {
            ContentDialogResult.Primary => await SaveProjectAsync(saveAs: false),
            ContentDialogResult.Secondary => true,
            _ => false,
        };
    }

    private async Task<double?> ShowNumberDialogAsync(string title, string header,
        double defaultValue, double minimum, double maximum)
    {
        var box = new NumberBox
        {
            Header = header,
            Value = defaultValue,
            Minimum = minimum,
            Maximum = maximum,
            SmallChange = 0.05,
        };
        HideClearButton(box);
        var dialog = new ContentDialog
        {
            Title = title,
            Content = box,
            PrimaryButtonText = "実行",
            CloseButtonText = "キャンセル",
            XamlRoot = _root.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        return double.IsNaN(box.Value) ? null : box.Value;
    }

    private async Task ShowHelpAsync()
    {
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text =
                "■ 操作系統: Maya式\n" +
                "Alt+左ドラッグ: 回転 (タンブル) / Alt+中ドラッグ: パン (トラック) / " +
                "Alt+右ドラッグ・ホイール: ズーム (ドリー)\n" +
                "Q: 選択 / W: 移動 / E: 回転 / R: スケール\n" +
                "F: 選択にフォーカス / A: 全体表示\n" +
                "F8: オブジェクト / F9: 頂点 / F10: エッジ / F11: フェース\n" +
                "4: ワイヤーフレーム / 5: ソリッド / 6: マテリアル\n" +
                "X/Y/Z: 軸制限の切替 / Ctrl+ドラッグ: スナップ / Shift+クリック: 追加選択\n" +
                "Space: QuadView切替（QuadView中はマウスカーソルのあるビューへ）\n" +
                "右クリック: カーソル中心のリングメニュー（押してフリック方向へ離すと実行、中心で離すと開いたまま）\n" +
                "移動ハンドルは矢印型、スケールハンドルは四角形です。\n\n" +
                "■ モディファイア\n" +
                "右ペインの「モディファイア」タブで非破壊モディファイアを" +
                "スタックできます（現在: ミラー。オブジェクト原点を通る" +
                "X/Y/Z平面で反転し、平面上の頂点をマージ）。編集は元の" +
                "メッシュに対して行われ、描画・ポリゴン数・FBX書き出しは" +
                "評価後の形状を使います。「適用」でメッシュへ焼き込みます。\n\n" +
                "■ 座標系統: Unity式\n" +
                "Y-up 左手系、単位はメートル。X=右 (赤) / Y=上 (緑) / Z=前方 (青)。\n" +
                "回転は Unity の Euler 角 (Z→X→Y の順に適用) です。\n\n" +
                "■ ファイル形式: FBX\n" +
                "書き出しは FBX 7.4 バイナリ (既定) / ASCII。FBX 側の軸規約 " +
                "(Y-up, Z手前) へ変換して書き出すため、Unity にインポートすると " +
                "向きがそのまま保たれます。\n" +
                "読み込みはバイナリ/ASCII 両対応 (メッシュ・UV・マテリアル・変換。" +
                "スキニング/アニメーションは対象外)。\n" +
                "作業中データは .ai3d プロジェクト形式で保存できます。\n\n" +
                "■ Pythonプラグイン\n" +
                "プラグインフォルダの .py ファイルが起動時に読み込まれ、" +
                "register(api) で登録したオペレーターが「プラグイン」" +
                "メニューに表示されます（IronPython組み込み、外部Python" +
                "不要）。api.create_primitive / add_mesh / objects / " +
                "active_object / register_operator などが使えます。" +
                "詳細はリポジトリの plugins/README.md を参照。\n\n" +
                "■ 描画デバイス\n" +
                (_gpu.IsAvailable
                    ? _gpu.DeviceInfo
                    : "未初期化" +
                      (_gpu.InitializationError is { } error
                          ? $" ({error})"
                          : "")),
        };
        var dialog = new ContentDialog
        {
            Title = "操作ガイド",
            Content = new ScrollViewer { Content = text, MaxHeight = 480 },
            CloseButtonText = "閉じる",
            XamlRoot = _root.XamlRoot,
        };
        await dialog.ShowAsync();
    }
}

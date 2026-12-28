using System.Numerics;
using AITool.Modeling3D.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;

namespace AITool.Modeling3D;

public sealed partial class MainWindow
{
    // ---------- views (Maya QuadView: Persp / Top / Front / Side) ----------

    private enum ViewKind
    {
        Perspective,
        Top,
        Front,
        Side,
    }

    private sealed class OrthoState
    {
        public Vector3 Target = new(0, 0.5f, 0);
        public double HalfHeight = 4;
    }

    private sealed class ViewPane
    {
        public required ViewKind Kind;
        public required Border Border;
        public required SwapChainPanel Panel;
        public required Border Overlay;
        public required Canvas RingCanvas;
        public GpuRenderer.Surface? Surface;
    }

    private static string ViewLabel(ViewKind view) => view switch
    {
        ViewKind.Perspective => "パース",
        ViewKind.Top => "上面",
        ViewKind.Front => "正面",
        _ => "側面",
    };

    private Grid BuildViewportGrid()
    {
        var grid = new Grid { Background = Brush(43, 43, 43) };
        grid.RowDefinitions.Add(new RowDefinition
            { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition
            { Height = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });

        // Maya QuadView layout: Persp top-left, Top top-right,
        // Front bottom-left, Side bottom-right.
        foreach (var (kind, row, column) in new[]
                 {
                     (ViewKind.Perspective, 0, 0),
                     (ViewKind.Top, 0, 1),
                     (ViewKind.Front, 1, 0),
                     (ViewKind.Side, 1, 1),
                 })
        {
            var pane = BuildPane(kind);
            Grid.SetRow(pane.Border, row);
            Grid.SetColumn(pane.Border, column);
            _panes[kind] = pane;
            grid.Children.Add(pane.Border);
        }

        _root.PreviewKeyDown += OnPreviewKeyDown;
        UpdatePaneLayout();
        return grid;
    }

    private ViewPane BuildPane(ViewKind kind)
    {
        var panel = new SwapChainPanel();
        // View name as a menu button: switch this pane to any view
        // (or QuadView) from its top-left label.
        var viewMenu = new MenuFlyout();
        foreach (var view in new[]
                 {
                     ViewKind.Perspective, ViewKind.Top,
                     ViewKind.Front, ViewKind.Side,
                 })
        {
            var captured = view;
            var item = new MenuFlyoutItem
            {
                Text = (view == kind ? "✓ " : "") + ViewLabel(view) +
                       "ビュー",
            };
            item.Click += (_, _) => ShowSingleView(captured);
            viewMenu.Items.Add(item);
        }
        viewMenu.Items.Add(new MenuFlyoutSeparator());
        var quadItem = new MenuFlyoutItem { Text = "QuadView (Space)" };
        quadItem.Click += (_, _) =>
        {
            if (!_quadView) ToggleQuadView();
        };
        viewMenu.Items.Add(quadItem);
        var labelBackground = new DropDownButton
        {
            Content = ViewLabel(kind),
            FontSize = 12,
            Foreground = new SolidColorBrush(Colors.White),
            Background = new SolidColorBrush(
                Windows.UI.Color.FromArgb(140, 30, 30, 30)),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(3),
            Height = 26,
            MinWidth = 0,
            Padding = new Thickness(8, 0, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(4),
            Flyout = viewMenu,
        };
        labelBackground.PointerPressed += (_, e) => e.Handled = true;
        ToolTipService.SetToolTip(labelBackground, "ビューを切り替え");
        var ringCanvas = new Canvas { IsHitTestVisible = false };
        var overlayGrid = new Grid();
        overlayGrid.Children.Add(labelBackground);
        overlayGrid.Children.Add(ringCanvas);
        var overlay = new Border
        {
            Background = new SolidColorBrush(Colors.Transparent),
            Child = overlayGrid,
        };
        var border = new Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = Brush(30, 30, 30),
            Background = Brush(64, 64, 64),
            Child = new Grid { Children = { panel, overlay } },
        };
        var pane = new ViewPane
        {
            Kind = kind,
            Border = border,
            Panel = panel,
            Overlay = overlay,
            RingCanvas = ringCanvas,
        };
        overlay.PointerPressed += (sender, e) => OnViewportPointerPressed(kind, e);
        overlay.PointerMoved += (sender, e) => OnViewportPointerMoved(kind, e);
        overlay.PointerReleased += (sender, e) => OnViewportPointerReleased(kind, e);
        overlay.PointerWheelChanged += (sender, e) => OnViewportPointerWheel(kind, e);
        overlay.PointerEntered += (_, _) =>
        {
            _hoverView = kind;
            UpdatePaneBorders();
        };
        overlay.SizeChanged += (_, _) => RenderViewport();
        return pane;
    }

    private void UpdatePaneLayout()
    {
        foreach (var (kind, pane) in _panes)
        {
            if (_quadView)
            {
                pane.Border.Visibility = Visibility.Visible;
                Grid.SetRowSpan(pane.Border, 1);
                Grid.SetColumnSpan(pane.Border, 1);
                var (row, column) = kind switch
                {
                    ViewKind.Perspective => (0, 0),
                    ViewKind.Top => (0, 1),
                    ViewKind.Front => (1, 0),
                    _ => (1, 1),
                };
                Grid.SetRow(pane.Border, row);
                Grid.SetColumn(pane.Border, column);
            }
            else
            {
                pane.Border.Visibility = kind == _activeView
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                Grid.SetRow(pane.Border, 0);
                Grid.SetColumn(pane.Border, 0);
                Grid.SetRowSpan(pane.Border, 2);
                Grid.SetColumnSpan(pane.Border, 2);
            }
        }
        UpdatePaneBorders();
    }

    private void UpdatePaneBorders()
    {
        foreach (var (kind, pane) in _panes)
        {
            var highlighted = _quadView && kind == _hoverView;
            pane.Border.BorderBrush = highlighted
                ? new SolidColorBrush(
                    Windows.UI.Color.FromArgb(255, 240, 140, 40))
                : Brush(30, 30, 30);
            pane.Border.BorderThickness = new Thickness(highlighted ? 2 : 1);
        }
    }

    private void ShowSingleView(ViewKind view)
    {
        _quadView = false;
        _activeView = view;
        _hoverView = view;
        UpdatePaneLayout();
        RenderViewport();
        UpdateStatus();
    }

    /// <summary>
    /// Maya Space behavior: single view -> QuadView; QuadView -> the single
    /// view under the mouse cursor.
    /// </summary>
    private void ToggleQuadView()
    {
        if (!_quadView)
        {
            _quadView = true;
            UpdatePaneLayout();
            RenderViewport();
            UpdateStatus();
        }
        else
        {
            ShowSingleView(_hoverView);
        }
    }

    /// <summary>
    /// True while typing in a text/numeric input, so tool shortcuts
    /// (Q/W/E/R/K/J/...) do not fire. Checks the event source and
    /// the focused element, walking up through template parents
    /// (NumberBox's inner TextBox included).
    /// </summary>
    private bool IsTextInputFocused(KeyRoutedEventArgs e)
    {
        static bool IsInput(DependencyObject? node)
        {
            while (node != null)
            {
                if (node is TextBox or NumberBox or PasswordBox or
                    ComboBox or AutoSuggestBox)
                    return true;
                node = VisualTreeHelper.GetParent(node);
            }
            return false;
        }
        if (IsInput(e.OriginalSource as DependencyObject)) return true;
        return _root.XamlRoot != null &&
            IsInput(FocusManager.GetFocusedElement(_root.XamlRoot)
                as DependencyObject);
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Space) return;
        if (IsTextInputFocused(e)) return;
        ToggleQuadView();
        e.Handled = true;
    }

    // ---------- camera ----------

    private readonly record struct Camera(
        Vector3 Eye, Vector3 Forward, Vector3 Right, Vector3 Up, Vector3 Target,
        bool IsOrtho, double Focal, double OrthoScale,
        double CenterX, double CenterY, double Width, double Height,
        Matrix4x4 ViewProjection);

    private Camera GetCamera(ViewKind view, double width, double height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        var aspect = (float)(width / height);
        if (view == ViewKind.Perspective)
        {
            var yaw = _camYawDeg * Math.PI / 180.0;
            var pitch = Math.Clamp(_camPitchDeg, -89, 89) * Math.PI / 180.0;
            var offset = new Vector3(
                (float)(Math.Sin(yaw) * Math.Cos(pitch)),
                (float)Math.Sin(pitch),
                (float)(-Math.Cos(yaw) * Math.Cos(pitch))) * (float)_camDistance;
            var eye = _camTarget + offset;
            var forward = Vector3.Normalize(_camTarget - eye);
            var right = new Vector3((float)Math.Cos(yaw), 0, (float)Math.Sin(yaw));
            var up = Vector3.Cross(forward, right);
            var focal = height * 0.5 / Math.Tan(22.5 * Math.PI / 180.0);
            var viewMatrix = CreateViewMatrixLH(eye, right, up, forward);
            var projection = CreatePerspectiveLH(
                45f * MathF.PI / 180f, aspect, 0.05f, 500f);
            return new Camera(eye, forward, right, up, _camTarget,
                false, focal, 0, width / 2, height / 2, width, height,
                viewMatrix * projection);
        }

        var state = _orthoStates[view];
        var (orthoForward, orthoRight, orthoUp) = view switch
        {
            // Unity axes: Top looks down -Y with +Z up-screen,
            // Front looks +Z, Side (right) looks -X with +Z right-screen.
            ViewKind.Top => (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
            ViewKind.Front => (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY),
            _ => (-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
        };
        var orthoEye = state.Target - orthoForward * 100f;
        var orthoView = CreateViewMatrixLH(orthoEye, orthoRight, orthoUp, orthoForward);
        var orthoProjection = CreateOrthographicLH(
            (float)(state.HalfHeight * 2 * aspect),
            (float)(state.HalfHeight * 2), 0.1f, 300f);
        return new Camera(orthoEye, orthoForward, orthoRight, orthoUp, state.Target,
            true, 0, height / (state.HalfHeight * 2),
            width / 2, height / 2, width, height,
            orthoView * orthoProjection);
    }


    // Left-handed view/projection matrices for Direct3D (row-vector convention,
    // clip-space depth 0..1). System.Numerics only provides right-handed ones.
    private static Matrix4x4 CreateViewMatrixLH(Vector3 eye, Vector3 right,
        Vector3 up, Vector3 forward) => new(
        right.X, up.X, forward.X, 0,
        right.Y, up.Y, forward.Y, 0,
        right.Z, up.Z, forward.Z, 0,
        -Vector3.Dot(eye, right), -Vector3.Dot(eye, up),
        -Vector3.Dot(eye, forward), 1);

    private static Matrix4x4 CreatePerspectiveLH(float fovYRadians, float aspect,
        float near, float far)
    {
        var yScale = 1f / MathF.Tan(fovYRadians / 2f);
        var xScale = yScale / aspect;
        return new Matrix4x4(
            xScale, 0, 0, 0,
            0, yScale, 0, 0,
            0, 0, far / (far - near), 1,
            0, 0, -near * far / (far - near), 0);
    }

    private static Matrix4x4 CreateOrthographicLH(float width, float height,
        float near, float far) => new(
        2f / width, 0, 0, 0,
        0, 2f / height, 0, 0,
        0, 0, 1f / (far - near), 0,
        0, 0, -near / (far - near), 1);

    private (double X, double Y, double Depth)? Project(Camera cam, Vector3 world)
    {
        if (cam.IsOrtho)
        {
            var rel = world - cam.Target;
            return (cam.CenterX + Vector3.Dot(rel, cam.Right) * cam.OrthoScale,
                cam.CenterY - Vector3.Dot(rel, cam.Up) * cam.OrthoScale,
                Vector3.Dot(world - cam.Eye, cam.Forward));
        }
        var viewRel = world - cam.Eye;
        var depth = Vector3.Dot(viewRel, cam.Forward);
        if (depth <= 0.05f) return null;
        return (cam.CenterX + Vector3.Dot(viewRel, cam.Right) / depth * cam.Focal,
            cam.CenterY - Vector3.Dot(viewRel, cam.Up) / depth * cam.Focal,
            depth);
    }

    private (Vector3 Origin, Vector3 Direction) ScreenRay(Camera cam, Point point)
    {
        if (cam.IsOrtho)
        {
            var x = (point.X - cam.CenterX) / cam.OrthoScale;
            var y = -(point.Y - cam.CenterY) / cam.OrthoScale;
            return (cam.Eye + cam.Right * (float)x + cam.Up * (float)y,
                cam.Forward);
        }
        var viewX = (point.X - cam.CenterX) / cam.Focal;
        var viewY = -(point.Y - cam.CenterY) / cam.Focal;
        var direction = Vector3.Normalize(
            cam.Right * (float)viewX + cam.Up * (float)viewY + cam.Forward);
        return (cam.Eye, direction);
    }

    private void FrameSelection()
    {
        var objects = SelectedObjects.Count > 0 ? SelectedObjects : _scene.Objects;
        FrameObjects(objects);
    }

    private void FrameAll() => FrameObjects(_scene.Objects.Where(o => o.Visible).ToList());

    private void FrameObjects(List<MeshObject> objects)
    {
        if (objects.Count == 0) return;
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var obj in objects)
        {
            var (objMin, objMax) = obj.BoundsWorld();
            min = Vector3.Min(min, objMin);
            max = Vector3.Max(max, objMax);
        }
        var center = (min + max) * 0.5f;
        var radius = Math.Max(0.5f, (max - min).Length() * 0.5f);
        if (_activeView == ViewKind.Perspective)
        {
            _camTarget = center;
            _camDistance = Math.Clamp(
                radius / Math.Tan(22.5 * Math.PI / 180.0) * 1.25, 0.5, 500);
        }
        else
        {
            var state = _orthoStates[_activeView];
            state.Target = center;
            state.HalfHeight = Math.Clamp(radius * 1.25, 0.1, 100);
        }
        RenderViewport();
    }

    // ---------- GPU rendering ----------

    private bool _renderQueued;
    private bool _gpuErrorReported;
    private bool _gpuInfoReported;

    private void RenderViewport()
    {
        if (_panes.Count == 0 || _renderQueued) return;
        _renderQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _renderQueued = false;
            DrawAllPanes();
        });
    }

    private void DrawAllPanes()
    {
        if (!_gpu.Initialize())
        {
            if (!_gpuErrorReported)
            {
                _gpuErrorReported = true;
                UpdateStatus($"GPU初期化に失敗しました: {_gpu.InitializationError}");
            }
            return;
        }
        if (!_gpuInfoReported)
        {
            _gpuInfoReported = true;
            UpdateStatus(_gpu.IsSoftwareRenderer
                ? $"警告: {_gpu.DeviceInfo} で描画しています（GPUが使われていません）"
                : $"描画デバイス: {_gpu.DeviceInfo}");
        }
        // World-space geometry is identical for every pane: build it once
        // and share it (QuadView previously rebuilt and re-uploaded the
        // whole scene four times per frame on the CPU).
        var shared = BuildSharedBatches();
        try
        {
            foreach (var pane in _panes.Values)
            {
                if (pane.Border.Visibility != Visibility.Visible) continue;
                DrawPane(pane, shared);
            }
        }
        finally
        {
            foreach (var batch in shared) batch.Dispose();
        }
    }

    private void DrawPane(ViewPane pane,
        List<GpuRenderer.Batch> shared)
    {
        var width = pane.Overlay.ActualWidth;
        var height = pane.Overlay.ActualHeight;
        if (width < 16 || height < 16) return;
        var scale = pane.Overlay.XamlRoot?.RasterizationScale ?? 1.0;
        pane.Surface ??= new GpuRenderer.Surface(_gpu, pane.Panel);
        if (!pane.Surface.EnsureSize(
                (int)Math.Round(width * scale), (int)Math.Round(height * scale)))
        {
            if (!_gpuErrorReported)
            {
                _gpuErrorReported = true;
                UpdateStatus($"GPU描画に失敗しました: {_gpu.InitializationError}");
            }
            return;
        }
        var cam = GetCamera(pane.Kind, width, height);
        var overlays = BuildOverlayBatches(cam, pane.Kind);
        try
        {
            var batches = new List<GpuRenderer.Batch>(shared);
            batches.AddRange(overlays);
            pane.Surface.Draw(cam.ViewProjection, batches, _backfaceCulling,
                new Vector4(0.18f, 0.18f, 0.19f, 1f));
        }
        finally
        {
            foreach (var batch in overlays) batch.Dispose();
        }
    }

    private readonly record struct Rgb(double R, double G, double B)
    {
        public Rgb Scale(double factor) => new(R * factor, G * factor, B * factor);
        public Rgb Mix(Rgb other, double t) => new(
            R + (other.R - R) * t, G + (other.G - G) * t, B + (other.B - B) * t);
        public Vector4 ToVector4(double alpha = 1) =>
            new((float)R, (float)G, (float)B, (float)alpha);
    }

    // World-space batches shared by all panes (built once per frame).
    private List<GpuRenderer.Batch> BuildSharedBatches()
    {
        _activeWorldVertices = null;
        var background = new GpuRenderer.Batch
            { Kind = GpuRenderer.BatchKind.OverlayTriangles };
        var lit = new GpuRenderer.Batch { Kind = GpuRenderer.BatchKind.LitTriangles };
        var highlight = new GpuRenderer.Batch
            { Kind = GpuRenderer.BatchKind.HighlightTriangles };
        var lines = new GpuRenderer.Batch { Kind = GpuRenderer.BatchKind.Lines };

        // Background gradient (clip-space quad).
        var topColor = new Vector4(0.30f, 0.30f, 0.32f, 1f);
        var bottomColor = new Vector4(0.17f, 0.17f, 0.18f, 1f);
        AddClipTriangle(background,
            new Vector3(-1, 1, 0), new Vector3(1, 1, 0), new Vector3(1, -1, 0),
            topColor, topColor, bottomColor);
        AddClipTriangle(background,
            new Vector3(-1, 1, 0), new Vector3(1, -1, 0), new Vector3(-1, -1, 0),
            topColor, bottomColor, bottomColor);

        foreach (var obj in _scene.Objects)
        {
            if (!obj.Visible || obj.Vertices.Count == 0) continue;
            var matrix = obj.WorldMatrix();
            // Render the evaluated mesh (modifier stack applied);
            // component overlays below still use the base mesh.
            var evaluated = ModifierEvaluation.Evaluate(obj);
            var worldVertices = evaluated.Vertices
                .Select(v => Vector3.Transform(v, matrix)).ToArray();
            var vertexNormals = evaluated.VertexNormals()
                .Select(n => obj.TransformDirection(n)).ToArray();
            var selected = _selectedObjects.Contains(obj.Id);
            var isActive = obj.Id == _activeObjectId;
            if (isActive)
            {
                _activeWorldVertices = obj.Vertices
                    .Select(v => Vector3.Transform(v, matrix)).ToArray();
            }

            // Per-face material colors (material slots).
            var slotColors = new List<Vector4>();
            var slotCount = Math.Max(1, obj.MaterialSlots.Count);
            for (var slot = 0; slot < slotCount; slot++)
            {
                var material = _scene.SlotMaterial(obj, slot);
                var slotColor = _shading switch
                {
                    ShadingMode.Wireframe => new Rgb(0.18, 0.18, 0.19),
                    ShadingMode.Solid => new Rgb(0.72, 0.72, 0.74),
                    _ => new Rgb(material.R, material.G, material.B),
                };
                if (selected && _mode == ComponentMode.Object)
                    slotColor = slotColor.Mix(new Rgb(1, 0.55, 0.1), 0.22);
                slotColors.Add(slotColor.ToVector4());
            }

            for (var faceIndex = 0; faceIndex < evaluated.Faces.Count; faceIndex++)
            {
                var face = evaluated.Faces[faceIndex];
                if (face.Length < 3) continue;
                var faceNormal = obj.TransformDirection(
                    evaluated.FaceNormal(faceIndex));
                var faceSlot = faceIndex < evaluated.FaceMaterialSlots.Count
                    ? Math.Clamp(evaluated.FaceMaterialSlots[faceIndex], 0,
                        slotColors.Count - 1)
                    : 0;
                var color = slotColors[faceSlot];
                for (var i = 1; i + 1 < face.Length; i++)
                {
                    foreach (var index in new[] { face[0], face[i], face[i + 1] })
                    {
                        var normal = obj.SmoothShading
                            ? vertexNormals[index]
                            : faceNormal;
                        lit.Vertices.Add(new GpuRenderer.GpuVertex(
                            worldVertices[index], normal, color));
                    }
                }
                if (isActive && _mode == ComponentMode.Face &&
                    faceIndex < obj.Faces.Count &&
                    _selectedFaces.Contains(faceIndex))
                {
                    var highlightColor = new Rgb(1, 0.55, 0.1).ToVector4(0.45);
                    for (var i = 1; i + 1 < face.Length; i++)
                    {
                        foreach (var index in new[] { face[0], face[i], face[i + 1] })
                        {
                            highlight.Vertices.Add(new GpuRenderer.GpuVertex(
                                worldVertices[index], faceNormal, highlightColor));
                        }
                    }
                }
            }

            var drawEdges = _shading == ShadingMode.Wireframe || selected ||
                (isActive && _mode != ComponentMode.Object);
            if (drawEdges)
            {
                var edgeColor = (_shading == ShadingMode.Wireframe
                    ? (selected ? new Rgb(1, 0.7, 0.3) : new Rgb(0.75, 0.75, 0.78))
                    : new Rgb(0.12, 0.12, 0.13)).ToVector4();
                foreach (var (a, b) in evaluated.GetEdges())
                {
                    var isSelectedEdge = isActive &&
                        _mode == ComponentMode.Edge &&
                        obj.Modifiers.All(m => !m.Enabled) &&
                        _selectedEdges.Contains((a, b));
                    var lineColor = isSelectedEdge
                        ? new Rgb(1, 0.55, 0.1).ToVector4()
                        : edgeColor;
                    lines.Vertices.Add(new GpuRenderer.GpuVertex(
                        worldVertices[a], Vector3.UnitY, lineColor));
                    lines.Vertices.Add(new GpuRenderer.GpuVertex(
                        worldVertices[b], Vector3.UnitY, lineColor));
                }
            }

        }

        return new List<GpuRenderer.Batch>
        {
            background, lit, highlight, lines,
        };
    }

    private Vector3[]? _activeWorldVertices;

    // Per-pane screen-space overlays (grid, component points, gizmo,
    // previews, box selection). Small compared with the shared geometry.
    private List<GpuRenderer.Batch> BuildOverlayBatches(Camera cam,
        ViewKind view)
    {
        var gridLines = new GpuRenderer.Batch
            { Kind = GpuRenderer.BatchKind.Lines };
        var overlayLines = new GpuRenderer.Batch
            { Kind = GpuRenderer.BatchKind.OverlayLines };
        var overlayTriangles = new GpuRenderer.Batch
            { Kind = GpuRenderer.BatchKind.OverlayTriangles };

        if (_showGrid) AddGrid(gridLines, view);

        if (ActiveObject is { } active && _activeWorldVertices is { } world)
        {
            if (_mode == ComponentMode.Edge)
            {
                // Thicken selected edges with screen-space overlay lines.
                foreach (var (a, b) in _selectedEdges)
                {
                    if (a < world.Length && b < world.Length)
                    {
                        AddOverlayLine(overlayLines, cam, world[a], world[b],
                            new Rgb(1, 0.55, 0.1).ToVector4());
                    }
                }
            }
            else if (_mode == ComponentMode.Vertex)
            {
                for (var i = 0; i < world.Length; i++)
                {
                    if (Project(cam, world[i]) is not { } point) continue;
                    var pointColor = _selectedVertices.Contains(i)
                        ? new Rgb(1, 0.55, 0.1)
                        : new Rgb(0.1, 0.1, 0.1);
                    AddOverlaySquare(overlayTriangles, cam, point.X, point.Y,
                        _selectedVertices.Contains(i) ? 4 : 3,
                        pointColor.ToVector4());
                }
            }
            else if (_mode == ComponentMode.Face)
            {
                for (var i = 0; i < active.Faces.Count; i++)
                {
                    var center = active.TransformPoint(
                        active.FaceCenterLocal(i));
                    if (Project(cam, center) is not { } point) continue;
                    AddOverlaySquare(overlayTriangles, cam, point.X, point.Y,
                        2,
                        (_selectedFaces.Contains(i)
                            ? new Rgb(1, 0.55, 0.1)
                            : new Rgb(0.15, 0.15, 0.15)).ToVector4());
                }
            }
        }

        AddGizmo(cam, overlayLines, overlayTriangles);
        if (_edgeLoopMode && _edgeLoopEdge is { } loopEdge &&
            ActiveObject is { } loopObject)
        {
            var previewColor = new Rgb(1, 0.55, 0.1).ToVector4();
            foreach (var (a, b) in MeshOps.EdgeLoopPreview(
                         loopObject, loopEdge, _edgeLoopFraction))
            {
                AddOverlayLine(overlayLines, cam,
                    loopObject.TransformPoint(a),
                    loopObject.TransformPoint(b), previewColor);
            }
        }

        if (_edgeOffsetMode && _edgeOffsetEdges.Count > 0 &&
            ActiveObject is { } offsetObject)
        {
            var previewColor = new Rgb(1, 0.55, 0.1).ToVector4();
            foreach (var (a, b) in MeshOps.EdgeOffsetPreviewMulti(
                         offsetObject, _edgeOffsetEdges,
                         _edgeOffsetAmount))
            {
                AddOverlayLine(overlayLines, cam,
                    offsetObject.TransformPoint(a),
                    offsetObject.TransformPoint(b), previewColor);
            }
        }
        if (_bevelMode && _bevelEdges.Count > 0 &&
            ActiveObject is { } bevelObject)
        {
            var previewColor = new Rgb(1, 0.55, 0.1).ToVector4();
            foreach (var (a, b) in MeshOps.BevelPreview(
                         bevelObject, _bevelEdges, _bevelDragWidth,
                         _bevelSegments, _bevelProfile))
            {
                AddOverlayLine(overlayLines, cam,
                    bevelObject.TransformPoint(a),
                    bevelObject.TransformPoint(b), previewColor);
            }
        }
        if (_insetMode && _insetFaces.Count > 0 &&
            ActiveObject is { } insetObject)
        {
            var previewColor = new Rgb(1, 0.55, 0.1).ToVector4();
            foreach (var faceIndex in _insetFaces)
            {
                if (faceIndex < 0 ||
                    faceIndex >= insetObject.Faces.Count)
                    continue;
                var points = MeshOps.InsetFacePoints(insetObject,
                    faceIndex, _insetOutset ? -_insetThickness : _insetThickness,
                    _insetDepth);
                for (var i = 0; i < points.Count; i++)
                {
                    AddOverlayLine(overlayLines, cam,
                        insetObject.TransformPoint(points[i]),
                        insetObject.TransformPoint(
                            points[(i + 1) % points.Count]),
                        previewColor);
                }
            }
        }
        if (_knifeMode && ActiveObject is { } knifeObject)
        {
            var previewColor = new Rgb(1, 0.55, 0.1).ToVector4();
            var chain = _knifePoints.ToList();
            if (_knifeHover is { } hover) chain.Add(hover);
            for (var i = 0; i + 1 < chain.Count; i++)
            {
                AddOverlayLine(overlayLines, cam,
                    knifeObject.TransformPoint(chain[i]),
                    knifeObject.TransformPoint(chain[i + 1]),
                    previewColor);
            }
            foreach (var point in chain)
            {
                if (Project(cam, knifeObject.TransformPoint(point))
                        is { } screen)
                    AddOverlaySquare(overlayTriangles, cam, screen.X,
                        screen.Y, 3.5, previewColor);
            }
        }
        if (_boxSelecting && view == _dragView)
        {
            var white = new Vector4(1, 1, 1, 1);
            AddClipLine(overlayLines, cam, _boxStart, new Point(_boxCurrent.X, _boxStart.Y), white);
            AddClipLine(overlayLines, cam, new Point(_boxCurrent.X, _boxStart.Y), _boxCurrent, white);
            AddClipLine(overlayLines, cam, _boxCurrent, new Point(_boxStart.X, _boxCurrent.Y), white);
            AddClipLine(overlayLines, cam, new Point(_boxStart.X, _boxCurrent.Y), _boxStart, white);
        }

        return new List<GpuRenderer.Batch>
        {
            gridLines, overlayTriangles, overlayLines,
        };
    }

    private void AddGrid(GpuRenderer.Batch lines, ViewKind view)
    {
        const int extent = 10;
        var gridColor = new Rgb(0.32, 0.32, 0.34).ToVector4();
        void AddLine(Vector3 a, Vector3 b, Vector4 color)
        {
            lines.Vertices.Add(new GpuRenderer.GpuVertex(a, Vector3.UnitY, color));
            lines.Vertices.Add(new GpuRenderer.GpuVertex(b, Vector3.UnitY, color));
        }

        // Grid plane faces the view: XZ for Persp/Top, XY for Front, ZY for Side.
        for (var i = -extent; i <= extent; i++)
        {
            if (i == 0) continue;
            switch (view)
            {
                case ViewKind.Front:
                    AddLine(new Vector3(i, -extent, 0), new Vector3(i, extent, 0), gridColor);
                    AddLine(new Vector3(-extent, i, 0), new Vector3(extent, i, 0), gridColor);
                    break;
                case ViewKind.Side:
                    AddLine(new Vector3(0, -extent, i), new Vector3(0, extent, i), gridColor);
                    AddLine(new Vector3(0, i, -extent), new Vector3(0, i, extent), gridColor);
                    break;
                default:
                    AddLine(new Vector3(i, 0, -extent), new Vector3(i, 0, extent), gridColor);
                    AddLine(new Vector3(-extent, 0, i), new Vector3(extent, 0, i), gridColor);
                    break;
            }
        }
        // Unity axis colors: X red, Y green, Z blue.
        AddLine(new Vector3(-extent, 0, 0), new Vector3(extent, 0, 0),
            new Rgb(0.75, 0.25, 0.25).ToVector4());
        AddLine(new Vector3(0, -extent, 0), new Vector3(0, extent, 0),
            new Rgb(0.3, 0.8, 0.3).ToVector4());
        AddLine(new Vector3(0, 0, -extent), new Vector3(0, 0, extent),
            new Rgb(0.25, 0.35, 0.85).ToVector4());
    }

    private Vector3 SelectionCenter()
    {
        if (_pivotWorldOrigin) return Vector3.Zero;
        if (_mode != ComponentMode.Object && ActiveObject is { } active)
        {
            var vertices = SelectedComponentVertices();
            if (vertices.Count > 0)
            {
                var sum = Vector3.Zero;
                foreach (var i in vertices) sum += active.Vertices[i];
                return active.TransformPoint(sum / vertices.Count);
            }
            return active.CenterWorld();
        }
        var objects = SelectedObjects;
        if (objects.Count == 0) return _camTarget;
        var center = Vector3.Zero;
        foreach (var obj in objects) center += obj.CenterWorld();
        return center / objects.Count;
    }

    private HashSet<int> SelectedComponentVertices()
    {
        var result = new HashSet<int>(_selectedVertices);
        foreach (var (a, b) in _selectedEdges)
        {
            result.Add(a);
            result.Add(b);
        }
        if (ActiveObject is { } active)
        {
            foreach (var faceIndex in _selectedFaces)
            {
                if (faceIndex < active.Faces.Count)
                    foreach (var i in active.Faces[faceIndex]) result.Add(i);
            }
        }
        return result;
    }

    private float GizmoLength(Camera cam) => _gizmoScale * (cam.IsOrtho
        ? (float)(1.0 / cam.OrthoScale * cam.Height * 0.18)
        : (float)(_camDistance * 0.16));

    private void AddGizmo(Camera cam, GpuRenderer.Batch overlayLines,
        GpuRenderer.Batch overlayTriangles)
    {
        if (_tool == Tool.Select) return;
        if (_selectedObjects.Count == 0 && _mode == ComponentMode.Object) return;
        var center = SelectionCenter();
        var length = GizmoLength(cam);
        var axes = new[]
        {
            (Axis.X, Vector3.UnitX, new Rgb(0.9, 0.25, 0.25)),
            (Axis.Y, Vector3.UnitY, new Rgb(0.3, 0.85, 0.3)),
            (Axis.Z, Vector3.UnitZ, new Rgb(0.3, 0.45, 0.95)),
        };
        foreach (var (axis, direction, color) in axes)
        {
            var dimmed = _axisConstraint != Axis.None && _axisConstraint != axis;
            var drawColor = (dimmed ? color.Scale(0.35) : color).ToVector4();
            var end = center + direction * length;
            switch (_tool)
            {
                case Tool.Move:
                {
                    // Arrow handle: shaft line + cone arrowhead.
                    var coneLength = length * 0.28f;
                    var coneRadius = length * 0.07f;
                    var coneBase = end - direction * coneLength;
                    AddOverlayLine(overlayLines, cam, center, coneBase, drawColor);
                    var tangent = Math.Abs(direction.Y) > 0.9f
                        ? Vector3.UnitX
                        : Vector3.Normalize(Vector3.Cross(Vector3.UnitY, direction));
                    var bitangent = Vector3.Cross(direction, tangent);
                    const int segments = 12;
                    for (var i = 0; i < segments; i++)
                    {
                        var angle0 = i / (double)segments * Math.PI * 2;
                        var angle1 = (i + 1) / (double)segments * Math.PI * 2;
                        var p0 = coneBase
                            + tangent * (float)(Math.Cos(angle0) * coneRadius)
                            + bitangent * (float)(Math.Sin(angle0) * coneRadius);
                        var p1 = coneBase
                            + tangent * (float)(Math.Cos(angle1) * coneRadius)
                            + bitangent * (float)(Math.Sin(angle1) * coneRadius);
                        AddOverlayTriangle(overlayTriangles, cam, p0, p1, end,
                            drawColor);
                        AddOverlayTriangle(overlayTriangles, cam, coneBase, p1, p0,
                            drawColor);
                    }
                    break;
                }
                case Tool.Scale:
                {
                    // Square handle (distinct from the move arrow).
                    AddOverlayLine(overlayLines, cam, center, end, drawColor);
                    if (Project(cam, end) is { } p)
                        AddOverlaySquare(overlayTriangles, cam, p.X, p.Y, 5,
                            drawColor);
                    break;
                }
                case Tool.Rotate:
                {
                    var tangent = Math.Abs(direction.Y) > 0.9f
                        ? Vector3.UnitX
                        : Vector3.Normalize(Vector3.Cross(Vector3.UnitY, direction));
                    var bitangent = Vector3.Cross(direction, tangent);
                    var previous = center + tangent * length;
                    for (var i = 1; i <= 48; i++)
                    {
                        var angle = i / 48.0 * Math.PI * 2;
                        var point = center
                            + tangent * (float)(Math.Cos(angle) * length)
                            + bitangent * (float)(Math.Sin(angle) * length);
                        AddOverlayLine(overlayLines, cam, previous, point, drawColor);
                        previous = point;
                    }
                    break;
                }
            }
        }
        if (_tool == Tool.Scale)
        {
            // Two-axis plane handles at the 90-degree corners
            // between each pair of axes (XY / YZ / XZ).
            foreach (var (dirA, dirB, color) in new[]
                     {
                         (Vector3.UnitX, Vector3.UnitY,
                             new Rgb(0.85, 0.75, 0.2)),
                         (Vector3.UnitY, Vector3.UnitZ,
                             new Rgb(0.2, 0.8, 0.75)),
                         (Vector3.UnitX, Vector3.UnitZ,
                             new Rgb(0.8, 0.35, 0.85)),
                     })
            {
                var corner = center + (dirA + dirB) * (length * 0.55f);
                var drawColor = color.ToVector4();
                AddOverlayLine(overlayLines, cam,
                    center + dirA * (length * 0.55f), corner, drawColor);
                AddOverlayLine(overlayLines, cam,
                    center + dirB * (length * 0.55f), corner, drawColor);
                if (Project(cam, corner) is { } p)
                    AddOverlaySquare(overlayTriangles, cam, p.X, p.Y, 5,
                        drawColor);
            }
        }
        if (Project(cam, center) is { } centerPoint)
        {
            // The scale tool's center handle scales uniformly on all axes.
            var isScale = _tool == Tool.Scale;
            AddOverlaySquare(overlayTriangles, cam, centerPoint.X, centerPoint.Y,
                isScale ? 7 : 3,
                isScale ? new Vector4(1, 0.85f, 0.2f, 1) : new Vector4(1, 1, 1, 1));
        }
    }

    // ---------- overlay helpers (clip space) ----------

    private static Vector3 ScreenToClip(Camera cam, double x, double y) => new(
        (float)(x / cam.Width * 2 - 1),
        (float)(1 - y / cam.Height * 2),
        0);

    private Vector3? WorldToClip(Camera cam, Vector3 world) =>
        Project(cam, world) is { } p ? ScreenToClip(cam, p.X, p.Y) : null;

    private static void AddClipTriangle(GpuRenderer.Batch batch,
        Vector3 a, Vector3 b, Vector3 c,
        Vector4 colorA, Vector4 colorB, Vector4 colorC)
    {
        batch.Vertices.Add(new GpuRenderer.GpuVertex(a, Vector3.UnitY, colorA));
        batch.Vertices.Add(new GpuRenderer.GpuVertex(b, Vector3.UnitY, colorB));
        batch.Vertices.Add(new GpuRenderer.GpuVertex(c, Vector3.UnitY, colorC));
    }

    private void AddOverlayTriangle(GpuRenderer.Batch batch, Camera cam,
        Vector3 a, Vector3 b, Vector3 c, Vector4 color)
    {
        if (WorldToClip(cam, a) is not { } clipA ||
            WorldToClip(cam, b) is not { } clipB ||
            WorldToClip(cam, c) is not { } clipC)
            return;
        AddClipTriangle(batch, clipA, clipB, clipC, color, color, color);
    }

    private void AddOverlayLine(GpuRenderer.Batch batch, Camera cam,
        Vector3 a, Vector3 b, Vector4 color)
    {
        if (WorldToClip(cam, a) is not { } clipA ||
            WorldToClip(cam, b) is not { } clipB)
            return;
        batch.Vertices.Add(new GpuRenderer.GpuVertex(clipA, Vector3.UnitY, color));
        batch.Vertices.Add(new GpuRenderer.GpuVertex(clipB, Vector3.UnitY, color));
    }

    private void AddClipLine(GpuRenderer.Batch batch, Camera cam,
        Point a, Point b, Vector4 color)
    {
        batch.Vertices.Add(new GpuRenderer.GpuVertex(
            ScreenToClip(cam, a.X, a.Y), Vector3.UnitY, color));
        batch.Vertices.Add(new GpuRenderer.GpuVertex(
            ScreenToClip(cam, b.X, b.Y), Vector3.UnitY, color));
    }

    private void AddOverlaySquare(GpuRenderer.Batch batch, Camera cam,
        double centerX, double centerY, double radius, Vector4 color)
    {
        var topLeft = ScreenToClip(cam, centerX - radius, centerY - radius);
        var topRight = ScreenToClip(cam, centerX + radius, centerY - radius);
        var bottomRight = ScreenToClip(cam, centerX + radius, centerY + radius);
        var bottomLeft = ScreenToClip(cam, centerX - radius, centerY + radius);
        AddClipTriangle(batch, topLeft, topRight, bottomRight, color, color, color);
        AddClipTriangle(batch, topLeft, bottomRight, bottomLeft, color, color, color);
    }

    // ---------- picking ----------

    private Camera PaneCamera(ViewKind view)
    {
        var pane = _panes[view];
        return GetCamera(view,
            Math.Max(1, pane.Overlay.ActualWidth),
            Math.Max(1, pane.Overlay.ActualHeight));
    }

    private (MeshObject Object, int Face, double Distance)? PickObject(
        ViewKind view, Point point)
    {
        var cam = PaneCamera(view);
        var (origin, direction) = ScreenRay(cam, point);
        (MeshObject, int, double)? best = null;
        foreach (var obj in _scene.Objects)
        {
            if (!obj.Visible) continue;
            if (PickMesh(obj, origin, direction) is { } hit &&
                (best == null || hit.Distance < best.Value.Item3))
            {
                best = (obj, hit.Face, hit.Distance);
            }
        }
        return best;
    }

    private (int Face, double Distance)? PickMesh(MeshObject obj, Vector3 origin,
        Vector3 direction)
    {
        var matrix = obj.WorldMatrix();
        if (!Matrix4x4.Invert(matrix, out var inverse)) return null;
        var localOrigin = Vector3.Transform(origin, inverse);
        var localDirection = Vector3.TransformNormal(direction, inverse);
        (int, double)? best = null;
        for (var faceIndex = 0; faceIndex < obj.Faces.Count; faceIndex++)
        {
            var face = obj.Faces[faceIndex];
            for (var i = 1; i + 1 < face.Length; i++)
            {
                if (!RayTriangle(localOrigin, localDirection,
                        obj.Vertices[face[0]], obj.Vertices[face[i]],
                        obj.Vertices[face[i + 1]], out var t))
                    continue;
                var worldHit = obj.TransformPoint(localOrigin + localDirection * t);
                var distance = Vector3.Distance(origin, worldHit);
                if (best == null || distance < best.Value.Item2)
                    best = (faceIndex, distance);
            }
        }
        return best;
    }

    private static bool RayTriangle(Vector3 origin, Vector3 direction, Vector3 a,
        Vector3 b, Vector3 c, out float t)
    {
        t = 0;
        var edge1 = b - a;
        var edge2 = c - a;
        var p = Vector3.Cross(direction, edge2);
        var determinant = Vector3.Dot(edge1, p);
        if (Math.Abs(determinant) < 1e-9f) return false;
        var inverseDeterminant = 1f / determinant;
        var s = origin - a;
        var u = Vector3.Dot(s, p) * inverseDeterminant;
        if (u < 0 || u > 1) return false;
        var q = Vector3.Cross(s, edge1);
        var v = Vector3.Dot(direction, q) * inverseDeterminant;
        if (v < 0 || u + v > 1) return false;
        t = Vector3.Dot(edge2, q) * inverseDeterminant;
        return t > 1e-6f;
    }

    /// <summary>
    /// Surface point on the active object for the knife tool, in
    /// local coordinates. Snaps to a nearby vertex, then edge.
    /// </summary>
    private Vector3? KnifePointAt(ViewKind view, Point point)
    {
        if (ActiveObject is not { } obj) return null;
        if (PickVertex(view, point) is { } vertex)
            return obj.Vertices[vertex];
        if (PickEdge(view, point) is { } edge)
        {
            var cam2 = PaneCamera(view);
            if (Project(cam2, obj.TransformPoint(obj.Vertices[edge.A]))
                    is { } pa &&
                Project(cam2, obj.TransformPoint(obj.Vertices[edge.B]))
                    is { } pb)
            {
                var abx = pb.X - pa.X;
                var aby = pb.Y - pa.Y;
                var lengthSq = abx * abx + aby * aby;
                var t = lengthSq < 1e-9 ? 0
                    : Math.Clamp(((point.X - pa.X) * abx +
                                  (point.Y - pa.Y) * aby) / lengthSq,
                        0, 1);
                return obj.Vertices[edge.A] +
                    (obj.Vertices[edge.B] - obj.Vertices[edge.A]) *
                    (float)t;
            }
        }
        var cam = PaneCamera(view);
        var (origin, direction) = ScreenRay(cam, point);
        var matrix = obj.WorldMatrix();
        if (!Matrix4x4.Invert(matrix, out var inverse)) return null;
        var localOrigin = Vector3.Transform(origin, inverse);
        var localDirection = Vector3.TransformNormal(direction, inverse);
        float? best = null;
        for (var faceIndex = 0; faceIndex < obj.Faces.Count; faceIndex++)
        {
            var face = obj.Faces[faceIndex];
            for (var i = 1; i + 1 < face.Length; i++)
            {
                if (!RayTriangle(localOrigin, localDirection,
                        obj.Vertices[face[0]], obj.Vertices[face[i]],
                        obj.Vertices[face[i + 1]], out var t))
                    continue;
                if (best == null || t < best.Value) best = t;
            }
        }
        return best is { } hit
            ? localOrigin + localDirection * hit
            : null;
    }

    private int? PickVertex(ViewKind view, Point point)
    {
        if (ActiveObject is not { } obj) return null;
        var cam = PaneCamera(view);
        int? best = null;
        var bestDistance = 14.0;
        for (var i = 0; i < obj.Vertices.Count; i++)
        {
            if (Project(cam, obj.TransformPoint(obj.Vertices[i])) is not { } p)
                continue;
            var distance = Math.Sqrt(
                Math.Pow(p.X - point.X, 2) + Math.Pow(p.Y - point.Y, 2));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }
        return best;
    }

    private (int A, int B)? PickEdge(ViewKind view, Point point)
    {
        if (ActiveObject is not { } obj) return null;
        var cam = PaneCamera(view);
        (int, int)? best = null;
        var bestDistance = 10.0;
        foreach (var (a, b) in obj.GetEdges())
        {
            if (Project(cam, obj.TransformPoint(obj.Vertices[a])) is not { } pa ||
                Project(cam, obj.TransformPoint(obj.Vertices[b])) is not { } pb)
                continue;
            var distance = PointSegmentDistance(point,
                new Point(pa.X, pa.Y), new Point(pb.X, pb.Y));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = (a, b);
            }
        }
        return best;
    }

    private static double PointSegmentDistance(Point point, Point a, Point b)
    {
        var abx = b.X - a.X;
        var aby = b.Y - a.Y;
        var lengthSq = abx * abx + aby * aby;
        var t = lengthSq > 0
            ? Math.Clamp(((point.X - a.X) * abx + (point.Y - a.Y) * aby) / lengthSq, 0, 1)
            : 0;
        var dx = point.X - (a.X + abx * t);
        var dy = point.Y - (a.Y + aby * t);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private Axis PickGizmoAxis(ViewKind view, Point point)
    {
        if (_tool == Tool.Select) return Axis.None;
        if (_tool == Tool.Rotate) return PickRotateRing(view, point);
        var cam = PaneCamera(view);
        var center = SelectionCenter();
        var length = GizmoLength(cam);
        if (Project(cam, center) is not { } centerPoint) return Axis.None;
        if (_tool == Tool.Scale)
        {
            foreach (var (axis, dirA, dirB) in new[]
                     {
                         (Axis.XY, Vector3.UnitX, Vector3.UnitY),
                         (Axis.YZ, Vector3.UnitY, Vector3.UnitZ),
                         (Axis.XZ, Vector3.UnitX, Vector3.UnitZ),
                     })
            {
                var corner = center + (dirA + dirB) * (length * 0.55f);
                if (Project(cam, corner) is not { } p) continue;
                var dx = point.X - p.X;
                var dy = point.Y - p.Y;
                if (dx * dx + dy * dy <= 12 * 12) return axis;
            }
        }
        var best = Axis.None;
        var bestDistance = 14.0;
        foreach (var (axis, direction) in new[]
                 {
                     (Axis.X, Vector3.UnitX),
                     (Axis.Y, Vector3.UnitY),
                     (Axis.Z, Vector3.UnitZ),
                 })
        {
            if (Project(cam, center + direction * length) is not { } end) continue;
            var distance = PointSegmentDistance(point,
                new Point(centerPoint.X, centerPoint.Y), new Point(end.X, end.Y));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = axis;
            }
        }
        return best;
    }


    /// <summary>Pick the rotate ring (X/Y/Z) under the cursor, if any.</summary>
    private Axis PickRotateRing(ViewKind view, Point point)
    {
        var cam = PaneCamera(view);
        var center = SelectionCenter();
        var length = GizmoLength(cam);
        var best = Axis.None;
        var bestDistance = 14.0;
        foreach (var (axis, direction) in new[]
                 {
                     (Axis.X, Vector3.UnitX),
                     (Axis.Y, Vector3.UnitY),
                     (Axis.Z, Vector3.UnitZ),
                 })
        {
            var tangent = Math.Abs(direction.Y) > 0.9f
                ? Vector3.UnitX
                : Vector3.Normalize(Vector3.Cross(Vector3.UnitY, direction));
            var bitangent = Vector3.Cross(direction, tangent);
            Point? previous = null;
            for (var i = 0; i <= 48; i++)
            {
                var angle = i / 48.0 * Math.PI * 2;
                var world = center
                    + tangent * (float)(Math.Cos(angle) * length)
                    + bitangent * (float)(Math.Sin(angle) * length);
                Point? current = Project(cam, world) is { } projected
                    ? new Point(projected.X, projected.Y)
                    : null;
                if (previous is { } a && current is { } b)
                {
                    var distance = PointSegmentDistance(point, a, b);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        best = axis;
                    }
                }
                previous = current;
            }
        }
        return best;
    }

    /// <summary>
    /// True when the cursor is near the gizmo origin (used for uniform
    /// scaling with the scale tool).
    /// </summary>
    private bool IsNearGizmoCenter(ViewKind view, Point point)
    {
        var cam = PaneCamera(view);
        if (Project(cam, SelectionCenter()) is not { } center) return false;
        var dx = point.X - center.X;
        var dy = point.Y - center.Y;
        return dx * dx + dy * dy <= 20 * 20;
    }

    // ---------- pointer interaction (Maya style) ----------

    private enum DragKind
    {
        None,
        Orbit,
        Pan,
        Dolly,
        Transform,
        BoxSelect,
        RingMenu,
        EdgeLoop,
        EdgeOffset,
        Bevel,
    }

    private DragKind _dragKind = DragKind.None;
    private ViewKind _dragView = ViewKind.Perspective;
    private Point _dragStart;
    private Point _dragLast;
    private Point _lastPointerPoint;
    private bool _dragMoved;
    private bool _dragShift;
    private SceneDocument? _dragSnapshot;
    private bool _dragHistoryPushed;
    private Axis _dragAxis = Axis.None;
    private bool _dragUniformScale;
    private Vector3 _dragCenter;
    private Dictionary<Guid, (Vector3 Position, Vector3 Rotation, Vector3 Scale)>
        _dragObjectStart = new();
    private List<Vector3> _dragVertexStart = new();
    private bool _boxSelecting;
    private bool _loopSelectPending;
    private bool _loopSelectRing;
    private Point _boxStart;
    private Point _boxCurrent;

    private void OnViewportPointerPressed(ViewKind view, PointerRoutedEventArgs e)
    {
        _root.Focus(FocusState.Programmatic);
        _activeView = view;
        _hoverView = view;
        _dragView = view;
        UpdatePaneBorders();
        var pane = _panes[view];
        var current = e.GetCurrentPoint(pane.Overlay);
        var point = current.Position;
        var properties = current.Properties;
        var alt = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Menu);
        _dragShift = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        _dragStart = point;
        _dragLast = point;
        _dragMoved = false;

        if (_edgeLoopMode && !alt && properties.IsRightButtonPressed)
        {
            CancelEdgeLoop();
            _dragKind = DragKind.None;
            e.Handled = true;
            return;
        }
        if (_edgeLoopMode && !alt && properties.IsLeftButtonPressed)
        {
            if (_edgeLoopEdge == null)
            {
                if (PickEdge(view, point) is { } picked)
                {
                    _edgeLoopEdge = picked;
                    _selectedEdges.Clear();
                    _selectedEdges.Add(picked);
                }
                else
                {
                    e.Handled = true;
                    return;
                }
            }
            _dragKind = DragKind.EdgeLoop;
            _edgeLoopFraction = 0.5f;
            pane.Overlay.CapturePointer(e.Pointer);
            RenderViewport();
            e.Handled = true;
            return;
        }
        if (_edgeOffsetMode && !alt && properties.IsRightButtonPressed)
        {
            CancelEdgeOffset();
            _dragKind = DragKind.None;
            e.Handled = true;
            return;
        }
        if (_edgeOffsetMode && !alt && properties.IsLeftButtonPressed)
        {
            if (_edgeOffsetEdges.Count == 0)
            {
                if (PickEdge(view, point) is { } picked)
                {
                    _edgeOffsetEdges.Add(picked);
                    _selectedEdges.Clear();
                    _selectedEdges.Add(picked);
                }
                else
                {
                    e.Handled = true;
                    return;
                }
            }
            _dragKind = DragKind.EdgeOffset;
            _edgeOffsetAmount = 0.01f;
            pane.Overlay.CapturePointer(e.Pointer);
            RenderViewport();
            e.Handled = true;
            return;
        }
        if (_knifeMode && !alt && properties.IsRightButtonPressed)
        {
            ConfirmKnife();
            _dragKind = DragKind.None;
            e.Handled = true;
            return;
        }
        if (_knifeMode && !alt && properties.IsLeftButtonPressed)
        {
            if (KnifePointAt(view, point) is { } knifePoint)
            {
                _knifePoints.Add(knifePoint);
                UpdateStatus($"ナイフ: {_knifePoints.Count}点。" +
                    "Enter/右クリックで確定、Escでキャンセル。");
            }
            RenderViewport();
            e.Handled = true;
            return;
        }
        if (_bevelMode && !alt && properties.IsRightButtonPressed)
        {
            CancelBevel();
            _dragKind = DragKind.None;
            e.Handled = true;
            return;
        }
        if (_bevelMode && !alt && properties.IsLeftButtonPressed)
        {
            if (PickEdge(view, point) is { } picked)
            {
                if (!_bevelEdges.Contains(picked))
                {
                    _bevelEdges.Clear();
                    _bevelEdges.Add(picked);
                    _selectedEdges.Clear();
                    _selectedEdges.Add(picked);
                }
            }
            else if (_bevelEdges.Count == 0)
            {
                e.Handled = true;
                return;
            }
            _dragKind = DragKind.Bevel;
            _bevelDragWidth = _bevelWidth;
            pane.Overlay.CapturePointer(e.Pointer);
            RenderViewport();
            e.Handled = true;
            return;
        }
        if (_insetMode && !alt && properties.IsRightButtonPressed)
        {
            CancelInset();
            _dragKind = DragKind.None;
            e.Handled = true;
            return;
        }
        if (_insetMode && !alt && properties.IsLeftButtonPressed)
        {
            _dragKind = DragKind.None;
            ConfirmInset();
            e.Handled = true;
            return;
        }
        if (_ringMenuOpen && _ringMenuPinned && properties.IsLeftButtonPressed)
        {
            // Click selection while the ring menu stays open.
            var item = RingItemAt(view, point);
            CloseRingMenu();
            _dragKind = DragKind.None;
            if (item >= 0) ExecuteRingItem(item);
            e.Handled = true;
            return;
        }
        if (alt && properties.IsLeftButtonPressed)
        {
            // Alt+click (no drag) loop-selects in component modes;
            // Alt+drag still orbits/pans (Maya style).
            _loopSelectPending = _mode != ComponentMode.Object;
            _loopSelectRing = e.KeyModifiers.HasFlag(
                VirtualKeyModifiers.Control);
            _dragKind = view == ViewKind.Perspective
                ? DragKind.Orbit : DragKind.Pan;
        }
        else if (alt && properties.IsMiddleButtonPressed) _dragKind = DragKind.Pan;
        else if (alt && properties.IsRightButtonPressed) _dragKind = DragKind.Dolly;
        else if (properties.IsMiddleButtonPressed) _dragKind = DragKind.Pan;
        else if (properties.IsLeftButtonPressed)
        {
            // Transform tools: dragging a handle transforms; dragging
            // anywhere else behaves like the select tool (box select,
            // click selects). Extrude placement keeps transform drag.
            var onHandle = _tool != Tool.Select &&
                (PickGizmoAxis(view, point) != Axis.None ||
                 (_tool == Tool.Scale && IsNearGizmoCenter(view, point)));
            if (_tool == Tool.Select || (!onHandle && !_extrudeDragMode))
            {
                _dragKind = DragKind.BoxSelect;
                _boxStart = point;
                _boxCurrent = point;
            }
            else
            {
                _dragKind = DragKind.Transform;
                BeginTransformDrag(view, point);
            }
        }
        else if (properties.IsRightButtonPressed)
        {
            // Maya marking menu / curve-flick style: the ring appears as soon
            // as the button is pressed, centered on the cursor.
            _dragKind = DragKind.RingMenu;
            OpenRingMenu(view, point);
        }
        else
        {
            _dragKind = DragKind.None;
            return;
        }
        pane.Overlay.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    /// <summary>
    /// Positions the pending edge loop by projecting the cursor onto the
    /// selected edge (screen space), so dragging along the edge slides
    /// the loop along it.
    /// </summary>
    private void UpdateEdgeLoopFraction(Point point)
    {
        if (_edgeLoopEdge is not { } edge || ActiveObject is not { } obj) return;
        var cam = PaneCamera(_dragView);
        var a = Project(cam, obj.TransformPoint(obj.Vertices[edge.A]));
        var b = Project(cam, obj.TransformPoint(obj.Vertices[edge.B]));
        if (a is not { } pa || b is not { } pb) return;
        var dx = pb.X - pa.X;
        var dy = pb.Y - pa.Y;
        var lengthSq = dx * dx + dy * dy;
        if (lengthSq < 1e-6) return;
        var t = ((point.X - pa.X) * dx + (point.Y - pa.Y) * dy) / lengthSq;
        _edgeLoopFraction = (float)Math.Clamp(t, 0.01, 0.99);
        RenderViewport();
        UpdateStatus($"エッジループ位置: {_edgeLoopFraction:P0}（離すと確定、Escでキャンセル）");
    }

    /// <summary>
    /// Sets the pending edge-offset amount from how far the cursor has
    /// been dragged away from the selected edge (screen space).
    /// </summary>
    private void UpdateEdgeOffsetAmount(Point point)
    {
        if (_edgeOffsetEdges.Count == 0 || ActiveObject == null) return;
        // Drag distance from the click point on the edge widens the
        // offset symmetrically around the clicked edge.
        var distance = Distance(point, _dragStart);
        _edgeOffsetAmount = (float)Math.Clamp(distance / 250.0, 0.01, 0.49);
        RenderViewport();
        UpdateStatus($"エッジオフセット量: {_edgeOffsetAmount:P0}（離すと確定、Escでキャンセル）");
    }

    private void BeginTransformDrag(ViewKind view, Point point)
    {
        _dragSnapshot = _scene.Clone();
        _dragHistoryPushed = _extrudeDragMode;
        _dragUniformScale = _tool == Tool.Scale && IsNearGizmoCenter(view, point);
        _dragAxis = _dragUniformScale ? Axis.None : PickGizmoAxis(view, point);
        if (_dragAxis == Axis.None && !_dragUniformScale)
            _dragAxis = _axisConstraint;
        _dragCenter = SelectionCenter();
        _dragObjectStart = SelectedObjects.Where(o => !o.Locked).ToDictionary(
            o => o.Id, o => (o.Position, o.RotationDegrees, o.Scale));
        _dragVertexStart = ActiveObject is { Locked: false } active
            ? active.Vertices.ToList()
            : new List<Vector3>();
    }

    private void OnViewportPointerMoved(ViewKind view, PointerRoutedEventArgs e)
    {
        _hoverView = view;
        _lastPointerPoint =
            e.GetCurrentPoint(_panes[view].Overlay).Position;
        if (_dragKind == DragKind.None)
        {
            UpdatePaneBorders();
            if (_insetMode)
            {
                var pane3 = _panes[view];
                var point3 = e.GetCurrentPoint(pane3.Overlay).Position;
                var delta = (float)((point3.X - _insetStartPoint.X) -
                                    (point3.Y - _insetStartPoint.Y)) /
                            250f;
                if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift))
                    delta *= 0.1f;
                if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control))
                    _insetDepth = Math.Clamp(delta, -2f, 2f);
                else
                    _insetThickness = Math.Clamp(delta, 0f, 2f);
                SyncInsetSettings();
                UpdateInsetStatus();
                RenderViewport();
            }
            if (_knifeMode)
            {
                var pane2 = _panes[view];
                _knifeHover = KnifePointAt(view,
                    e.GetCurrentPoint(pane2.Overlay).Position);
                RenderViewport();
            }
            return;
        }
        var pane = _panes[_dragView];
        var point = e.GetCurrentPoint(pane.Overlay).Position;
        var dx = point.X - _dragLast.X;
        var dy = point.Y - _dragLast.Y;
        if (Math.Abs(point.X - _dragStart.X) + Math.Abs(point.Y - _dragStart.Y) > 4)
            _dragMoved = true;
        var ctrl = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control);

        switch (_dragKind)
        {
            case DragKind.RingMenu:
                UpdateRingHighlight(point);
                break;
            case DragKind.Orbit:
                // Maya tumble (perspective only).
                _camYawDeg -= dx * 0.45;
                _camPitchDeg = Math.Clamp(_camPitchDeg + dy * 0.45, -89, 89);
                RenderViewport();
                break;
            case DragKind.Pan:
            {
                // Maya track.
                var cam = PaneCamera(_dragView);
                var worldPerPixel = cam.IsOrtho
                    ? 1.0 / cam.OrthoScale
                    : 2 * _camDistance * Math.Tan(22.5 * Math.PI / 180.0) /
                      Math.Max(1, cam.Height);
                var delta = -cam.Right * (float)(dx * worldPerPixel)
                    + cam.Up * (float)(dy * worldPerPixel);
                if (_dragView == ViewKind.Perspective) _camTarget += delta;
                else _orthoStates[_dragView].Target += delta;
                RenderViewport();
                break;
            }
            case DragKind.Dolly:
                ZoomView(_dragView, Math.Exp((dx + dy) * 0.005));
                RenderViewport();
                break;
            case DragKind.BoxSelect:
                _boxCurrent = point;
                _boxSelecting = _dragMoved;
                RenderViewport();
                break;
            case DragKind.Transform:
                if (_dragMoved) ApplyTransformDrag(point, ctrl || _snapEnabled);
                break;
            case DragKind.EdgeLoop:
                if (_dragMoved) UpdateEdgeLoopFraction(point);
                break;
            case DragKind.EdgeOffset:
                if (_dragMoved) UpdateEdgeOffsetAmount(point);
                break;
            case DragKind.Bevel:
                if (_dragMoved)
                {
                    var bevelDx = point.X - _dragStart.X;
                    var bevelDy = point.Y - _dragStart.Y;
                    _bevelDragWidth = Math.Clamp(
                        _bevelWidth + (float)(bevelDx - bevelDy) / 250f,
                        0.001f, 10f);
                    UpdateStatus(
                        $"ベベル: 幅 {_bevelDragWidth:0.###}m" +
                        "（離して確定、Escでキャンセル）");
                    RenderViewport();
                }
                break;
        }
        _dragLast = point;
        e.Handled = true;
    }

    private void ZoomView(ViewKind view, double factor)
    {
        if (view == ViewKind.Perspective)
        {
            _camDistance = Math.Clamp(_camDistance * factor, 0.2, 500);
        }
        else
        {
            var state = _orthoStates[view];
            state.HalfHeight = Math.Clamp(state.HalfHeight * factor, 0.1, 100);
        }
    }

    private void ApplyTransformDrag(Point point, bool snap)
    {
        if (!_dragHistoryPushed && _dragSnapshot != null)
        {
            _history.Push(_dragSnapshot, TransformHistoryLabel(), _lastSelection);
            _dragHistoryPushed = true;
            _dirty = true;
        }
        var totalDx = point.X - _dragStart.X;
        var totalDy = point.Y - _dragStart.Y;

        switch (_tool)
        {
            case Tool.Move:
            {
                var delta = MoveDelta(point);
                if (_dragAxis != Axis.None)
                {
                    var axisVector = AxisVector(_dragAxis);
                    delta = axisVector * Vector3.Dot(delta, axisVector);
                }
                if (snap)
                {
                    delta = new Vector3(
                        SnapValue(delta.X, _snapMove),
                        SnapValue(delta.Y, _snapMove),
                        SnapValue(delta.Z, _snapMove));
                }
                ApplyMove(delta);
                break;
            }
            case Tool.Rotate:
            {
                var angle = RotateDragAngle(point);
                if (snap) angle = SnapValue(angle, _snapRotate);
                ApplyRotate(angle);
                break;
            }
            case Tool.Scale:
            {
                var factor = ScaleDragFactor(point, totalDx, totalDy);
                if (snap) factor = Math.Max(0.01f, SnapValue(factor, _snapScale));
                ApplyScale(factor);
                break;
            }
        }
        RefreshProperties();
        RenderViewport();
        UpdateTitle();
    }


    /// <summary>
    /// Rotation angle for the current drag, measured around the gizmo
    /// display center on the plane perpendicular to the grabbed ring's axis.
    /// With no ring grabbed, rotates around the view axis.
    /// </summary>
    private float RotateDragAngle(Point point)
    {
        var cam = PaneCamera(_dragView);
        var axis = _dragAxis == Axis.None ? cam.Forward : AxisVector(_dragAxis);
        var start = PlaneIntersection(cam, _dragStart, _dragCenter, axis);
        var current = PlaneIntersection(cam, point, _dragCenter, axis);
        var startVector = start - _dragCenter;
        var currentVector = current - _dragCenter;
        if (startVector.LengthSquared() < 1e-10f ||
            currentVector.LengthSquared() < 1e-10f)
            return 0;
        var sin = Vector3.Dot(axis,
            Vector3.Cross(startVector, currentVector));
        var cos = Vector3.Dot(startVector, currentVector);
        return (float)(Math.Atan2(sin, cos) * 180.0 / Math.PI);
    }

    /// <summary>
    /// Scale factor for the current drag. The center handle scales
    /// uniformly: drag right/up to enlarge, left/down to shrink. On an
    /// axis handle it follows the mouse distance along that axis.
    /// </summary>
    private float ScaleDragFactor(Point point, double totalDx, double totalDy)
    {
        var cam = PaneCamera(_dragView);
        if (Project(cam, _dragCenter) is not { } center)
            return (float)Math.Max(0.01, 1 + totalDx * 0.005);
        var centerPoint = new Point(center.X, center.Y);

        if (_dragUniformScale || _dragAxis == Axis.None)
        {
            // Center handle: dragging right or up enlarges, left or
            // down shrinks (screen-space direction, exponential so
            // both directions feel symmetric).
            var signed = totalDx - totalDy;
            return (float)Math.Clamp(Math.Exp(signed / 250.0), 0.01, 100);
        }

        var axisEnd = _dragCenter + AxisVector(_dragAxis) * GizmoLength(cam);
        if (Project(cam, axisEnd) is not { } end)
            return (float)Math.Max(0.01, 1 + totalDx * 0.005);
        var axisScreenX = end.X - center.X;
        var axisScreenY = end.Y - center.Y;
        var axisScreenLength = Math.Sqrt(
            axisScreenX * axisScreenX + axisScreenY * axisScreenY);
        if (axisScreenLength < 8)
            return (float)Math.Max(0.01, 1 + (totalDx - totalDy) * 0.005);
        axisScreenX /= axisScreenLength;
        axisScreenY /= axisScreenLength;
        var startAlong = (_dragStart.X - center.X) * axisScreenX
            + (_dragStart.Y - center.Y) * axisScreenY;
        var currentAlong = (point.X - center.X) * axisScreenX
            + (point.Y - center.Y) * axisScreenY;
        if (Math.Abs(startAlong) < 8)
            return (float)Math.Max(0.01, 1 + (currentAlong - startAlong) / 100.0);
        return (float)Math.Clamp(currentAlong / startAlong, 0.01, 100);
    }

    private static double Distance(Point a, Point b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static float SnapValue(float value, float step) =>
        MathF.Round(value / step) * step;

    private static Vector3 AxisVector(Axis axis) => axis switch
    {
        Axis.X => Vector3.UnitX,
        Axis.Y => Vector3.UnitY,
        Axis.Z => Vector3.UnitZ,
        Axis.XY => Vector3.Normalize(Vector3.UnitX + Vector3.UnitY),
        Axis.YZ => Vector3.Normalize(Vector3.UnitY + Vector3.UnitZ),
        Axis.XZ => Vector3.Normalize(Vector3.UnitX + Vector3.UnitZ),
        _ => Vector3.Zero,
    };

    private Vector3 MoveDelta(Point point)
    {
        var cam = PaneCamera(_dragView);
        var start = PlaneIntersection(cam, _dragStart, _dragCenter);
        var current = PlaneIntersection(cam, point, _dragCenter);
        return current - start;
    }

    private Vector3 PlaneIntersection(Camera cam, Point point, Vector3 planePoint) =>
        PlaneIntersection(cam, point, planePoint, cam.Forward);

    private Vector3 PlaneIntersection(Camera cam, Point point, Vector3 planePoint,
        Vector3 planeNormal)
    {
        var (origin, direction) = ScreenRay(cam, point);
        var denominator = Vector3.Dot(direction, planeNormal);
        if (Math.Abs(denominator) < 1e-6f) return planePoint;
        var t = Vector3.Dot(planePoint - origin, planeNormal) / denominator;
        return origin + direction * t;
    }

    private void ApplyMove(Vector3 worldDelta)
    {
        if (_mode == ComponentMode.Object)
        {
            foreach (var obj in SelectedObjects)
            {
                if (_dragObjectStart.TryGetValue(obj.Id, out var start))
                    obj.Position = start.Position + worldDelta;
            }
        }
        else if (ActiveObject is { } active)
        {
            var localDelta = WorldToLocalDirection(active, worldDelta);
            foreach (var i in SelectedComponentVertices())
            {
                if (i < _dragVertexStart.Count)
                    active.Vertices[i] = _dragVertexStart[i] + localDelta;
            }
        }
    }

    /// <summary>
    /// Rotates around the gizmo display center (_dragCenter), around the
    /// grabbed ring's axis (or the view axis when no ring was grabbed).
    /// </summary>
    private void ApplyRotate(float angleDegrees)
    {
        var cam = PaneCamera(_dragView);
        var axis = _dragAxis == Axis.None ? cam.Forward : AxisVector(_dragAxis);
        var angleRadians = angleDegrees * MathF.PI / 180f;
        var rotation = Matrix4x4.CreateFromAxisAngle(axis, angleRadians);

        if (_mode == ComponentMode.Object)
        {
            foreach (var obj in SelectedObjects)
            {
                if (!_dragObjectStart.TryGetValue(obj.Id, out var start)) continue;
                // Orbit the object position around the gizmo center.
                obj.Position = _dragCenter + Vector3.Transform(
                    start.Position - _dragCenter, rotation);
                // Compose the world-axis rotation after the start rotation.
                var startRad = start.Rotation * (MathF.PI / 180f);
                var startRotation = Matrix4x4.CreateRotationZ(startRad.Z)
                    * Matrix4x4.CreateRotationX(startRad.X)
                    * Matrix4x4.CreateRotationY(startRad.Y);
                obj.RotationDegrees = UnityEulerFromMatrix(
                    startRotation * rotation);
            }
        }
        else if (ActiveObject is { } active)
        {
            foreach (var i in SelectedComponentVertices())
            {
                if (i >= _dragVertexStart.Count) continue;
                var worldStart = active.TransformPoint(_dragVertexStart[i]);
                var worldRotated = _dragCenter + Vector3.Transform(
                    worldStart - _dragCenter, rotation);
                active.Vertices[i] = WorldToLocalPoint(active, worldRotated);
            }
        }
    }

    /// <summary>
    /// Extracts Unity-order Euler degrees (R = Rz * Rx * Ry, row-vector)
    /// from a rotation matrix.
    /// </summary>
    private static Vector3 UnityEulerFromMatrix(Matrix4x4 m)
    {
        var sinX = Math.Clamp(-m.M32, -1f, 1f);
        var x = MathF.Asin(sinX);
        float y;
        float z;
        if (MathF.Abs(MathF.Cos(x)) > 1e-4f)
        {
            y = MathF.Atan2(m.M31, m.M33);
            z = MathF.Atan2(m.M12, m.M22);
        }
        else
        {
            // Gimbal lock: fold Z into Y.
            z = 0;
            y = MathF.Atan2(-m.M13, m.M11);
        }
        const float toDegrees = 180f / MathF.PI;
        return new Vector3(x * toDegrees, y * toDegrees, z * toDegrees);
    }

    /// <summary>
    /// Scales around the handle origin (_dragCenter): object positions and
    /// component vertices move away from / toward the handle origin, not
    /// the object's own pivot.
    /// </summary>
    private void ApplyScale(float factor)
    {
        var factors = _dragAxis switch
        {
            Axis.X => new Vector3(factor, 1, 1),
            Axis.Y => new Vector3(1, factor, 1),
            Axis.Z => new Vector3(1, 1, factor),
            Axis.XY => new Vector3(factor, factor, 1),
            Axis.YZ => new Vector3(1, factor, factor),
            Axis.XZ => new Vector3(factor, 1, factor),
            _ => new Vector3(factor, factor, factor),
        };

        if (_mode == ComponentMode.Object)
        {
            foreach (var obj in SelectedObjects)
            {
                if (!_dragObjectStart.TryGetValue(obj.Id, out var start)) continue;
                obj.Scale = start.Scale * factors;
                var offset = start.Position - _dragCenter;
                obj.Position = _dragCenter + offset * factors;
            }
        }
        else if (ActiveObject is { } active && _extrudeDragMode &&
                 _mode == ComponentMode.Face)
        {
            // Extrude + scale: each cap face scales around its own center,
            // by the amount the scale handle moved. Vertices shared by
            // several caps average the per-face results.
            var accumulated = new Dictionary<int, (Vector3 Sum, int Count)>();
            foreach (var faceIndex in _selectedFaces)
            {
                if (faceIndex < 0 || faceIndex >= active.Faces.Count) continue;
                var face = active.Faces[faceIndex];
                var center = Vector3.Zero;
                var valid = 0;
                foreach (var i in face)
                {
                    if (i >= _dragVertexStart.Count) continue;
                    center += active.TransformPoint(_dragVertexStart[i]);
                    valid++;
                }
                if (valid == 0) continue;
                center /= valid;
                foreach (var i in face)
                {
                    if (i >= _dragVertexStart.Count) continue;
                    var worldStart = active.TransformPoint(_dragVertexStart[i]);
                    var worldScaled = center + (worldStart - center) * factors;
                    accumulated.TryGetValue(i, out var entry);
                    accumulated[i] = (entry.Sum + worldScaled, entry.Count + 1);
                }
            }
            foreach (var (i, entry) in accumulated)
                active.Vertices[i] = WorldToLocalPoint(active, entry.Sum / entry.Count);
        }
        else if (ActiveObject is { } activeObj)
        {
            foreach (var i in SelectedComponentVertices())
            {
                if (i >= _dragVertexStart.Count) continue;
                var worldStart = activeObj.TransformPoint(_dragVertexStart[i]);
                var worldScaled = _dragCenter
                    + (worldStart - _dragCenter) * factors;
                activeObj.Vertices[i] = WorldToLocalPoint(activeObj, worldScaled);
            }
        }
    }

    private static Vector3 WorldToLocalDirection(MeshObject obj, Vector3 world)
    {
        var matrix = obj.WorldMatrix();
        if (!Matrix4x4.Invert(matrix, out var inverse)) return world;
        return Vector3.TransformNormal(world, inverse);
    }

    private static Vector3 WorldToLocalPoint(MeshObject obj, Vector3 world)
    {
        var matrix = obj.WorldMatrix();
        if (!Matrix4x4.Invert(matrix, out var inverse)) return world;
        return Vector3.Transform(world, inverse);
    }

    private void OnViewportPointerReleased(ViewKind view, PointerRoutedEventArgs e)
    {
        var pane = _panes[_dragView];
        var point = e.GetCurrentPoint(pane.Overlay).Position;
        var kind = _dragKind;
        _dragKind = DragKind.None;
        pane.Overlay.ReleasePointerCapture(e.Pointer);

        if (_loopSelectPending)
        {
            var ring = _loopSelectRing;
            _loopSelectPending = false;
            if (!_dragMoved)
            {
                LoopSelect(_dragView, point, ring, _dragShift);
                RefreshAll();
                e.Handled = true;
                return;
            }
        }

        switch (kind)
        {
            case DragKind.BoxSelect:
                _boxSelecting = false;
                if (_dragMoved) ApplyBoxSelection(_dragView);
                else ClickSelect(_dragView, point, _dragShift);
                RefreshAll();
                break;
            case DragKind.Transform:
                if (_extrudeDragMode)
                {
                    RefreshAll();
                    if (_dragMoved) ConfirmExtrude();
                }
                else
                {
                    if (!_dragMoved) ClickSelect(_dragView, point, _dragShift);
                    RefreshAll();
                }
                break;
            case DragKind.EdgeLoop:
                ConfirmEdgeLoop(_dragMoved ? _edgeLoopFraction : 0.5f);
                break;
            case DragKind.EdgeOffset:
                ConfirmEdgeOffset(_dragMoved ? _edgeOffsetAmount : 0.2f);
                break;
            case DragKind.Bevel:
                ConfirmBevel(_dragMoved ? _bevelDragWidth : _bevelWidth);
                break;
            case DragKind.RingMenu:
            {
                var item = RingItemAt(_dragView, point);
                if (item >= 0)
                {
                    CloseRingMenu();
                    ExecuteRingItem(item);
                }
                else
                {
                    // Released near the center: keep the ring open for a
                    // click selection (Esc or clicking outside cancels).
                    _ringMenuPinned = true;
                }
                break;
            }
        }
        _dragSnapshot = null;
        e.Handled = true;
    }

    /// <summary>
    /// Blender-style loop selection: Alt+click selects the loop
    /// through the clicked vertex/edge/face; Ctrl+Alt+click selects
    /// the other direction (edge ring / perpendicular strip).
    /// Shift adds to the current selection.
    /// </summary>
    private void LoopSelect(ViewKind view, Point point, bool ring,
        bool additive)
    {
        if (ActiveObject is not { } obj) return;
        switch (_mode)
        {
            case ComponentMode.Vertex:
                // Blender: Alt+click on an edge in vertex mode
                // selects the edge loop's vertices.
                if (PickEdge(view, point) is { } vertexEdge)
                {
                    if (!additive) _selectedVertices.Clear();
                    foreach (var e in MeshOps.EdgeLoopSelect(
                                 obj, vertexEdge, ring))
                    {
                        _selectedVertices.Add(e.A);
                        _selectedVertices.Add(e.B);
                    }
                    UpdateStatus($"頂点ループを選択しました" +
                        $"（{_selectedVertices.Count}頂点）。");
                }
                else if (PickVertex(view, point) is { } vertex)
                {
                    if (!additive) _selectedVertices.Clear();
                    foreach (var v in MeshOps.VertexLoopSelect(
                                 obj, vertex, ring))
                        _selectedVertices.Add(v);
                    UpdateStatus($"頂点ループを選択しました" +
                        $"（{_selectedVertices.Count}頂点）。");
                }
                break;
            case ComponentMode.Edge:
                if (PickEdge(view, point) is { } edge)
                {
                    if (!additive) _selectedEdges.Clear();
                    foreach (var e in MeshOps.EdgeLoopSelect(obj, edge, ring))
                        _selectedEdges.Add(e);
                    UpdateStatus(ring
                        ? $"エッジリングを選択しました（{_selectedEdges.Count}エッジ）。"
                        : $"エッジループを選択しました（{_selectedEdges.Count}エッジ）。");
                }
                break;
            case ComponentMode.Face:
            {
                // Blender: Alt+click on an edge in face mode
                // selects the row of faces perpendicular to it.
                if (PickEdge(view, point) is { } faceEdge)
                {
                    var faceIndex = -1;
                    var edgeIndexInFace = 0;
                    for (var i = 0; i < obj.Faces.Count; i++)
                    {
                        var candidate = obj.Faces[i];
                        for (var j = 0; j < candidate.Length; j++)
                        {
                            var a = candidate[j];
                            var b = candidate[(j + 1) % candidate.Length];
                            if ((a == faceEdge.A && b == faceEdge.B) ||
                                (a == faceEdge.B && b == faceEdge.A))
                            {
                                faceIndex = i;
                                edgeIndexInFace = j;
                            }
                        }
                        if (faceIndex >= 0) break;
                    }
                    if (faceIndex >= 0)
                    {
                        var length = obj.Faces[faceIndex].Length;
                        var index = ring
                            ? (edgeIndexInFace + 1) % length
                            : edgeIndexInFace;
                        if (!additive) _selectedFaces.Clear();
                        foreach (var f in MeshOps.FaceLoopSelect(
                                     obj, faceIndex, index))
                            _selectedFaces.Add(f);
                        UpdateStatus($"面ループを選択しました" +
                            $"（{_selectedFaces.Count}面）。");
                        break;
                    }
                }
                var cam = PaneCamera(view);
                var (origin, direction) = ScreenRay(cam, point);
                if (PickMesh(obj, origin, direction) is not { } hit) break;
                var face = obj.Faces[hit.Face];
                // Direction from the face edge nearest the click.
                var nearestEdge = 0;
                var nearestDistance = double.MaxValue;
                for (var i = 0; i < face.Length; i++)
                {
                    if (Project(cam, obj.TransformPoint(
                                obj.Vertices[face[i]])) is not { } pa ||
                        Project(cam, obj.TransformPoint(
                                obj.Vertices[face[(i + 1) % face.Length]]))
                            is not { } pb)
                        continue;
                    var distance = PointSegmentDistance(point,
                        new Point(pa.X, pa.Y), new Point(pb.X, pb.Y));
                    if (distance < nearestDistance)
                    {
                        nearestDistance = distance;
                        nearestEdge = i;
                    }
                }
                var edgeIndex = ring
                    ? (nearestEdge + 1) % face.Length
                    : nearestEdge;
                if (!additive) _selectedFaces.Clear();
                foreach (var f in MeshOps.FaceLoopSelect(
                             obj, hit.Face, edgeIndex))
                    _selectedFaces.Add(f);
                UpdateStatus($"面ループを選択しました" +
                    $"（{_selectedFaces.Count}面）。");
                break;
            }
        }
    }

    private void ClickSelect(ViewKind view, Point point, bool additive)
    {
        if (_mode == ComponentMode.Object)
        {
            if (PickObject(view, point) is { } hit)
            {
                if (additive && _selectedObjects.Contains(hit.Object.Id))
                {
                    _selectedObjects.Remove(hit.Object.Id);
                    if (_activeObjectId == hit.Object.Id)
                        _activeObjectId = _selectedObjects.FirstOrDefault();
                    if (_selectedObjects.Count == 0) _activeObjectId = null;
                }
                else
                {
                    SelectObject(hit.Object.Id, additive);
                }
            }
            else if (!additive)
            {
                _selectedObjects.Clear();
                _activeObjectId = null;
                ClearComponentSelection();
            }
            return;
        }

        var handled = false;
        switch (_mode)
        {
            case ComponentMode.Vertex:
                if (PickVertex(view, point) is { } vertex)
                {
                    ToggleSelection(_selectedVertices, vertex, additive);
                    handled = true;
                }
                break;
            case ComponentMode.Edge:
                if (PickEdge(view, point) is { } edge)
                {
                    ToggleSelection(_selectedEdges, edge, additive);
                    handled = true;
                }
                break;
            case ComponentMode.Face:
                if (ActiveObject is { } active)
                {
                    var cam = PaneCamera(view);
                    var (origin, direction) = ScreenRay(cam, point);
                    if (PickMesh(active, origin, direction) is { } faceHit)
                    {
                        ToggleSelection(_selectedFaces, faceHit.Face, additive);
                        handled = true;
                    }
                }
                break;
        }
        if (!handled)
        {
            if (PickObject(view, point) is { } hit && hit.Object.Id != _activeObjectId)
            {
                SelectObject(hit.Object.Id, additive: false);
            }
            else if (!additive)
            {
                ClearComponentSelection();
            }
        }
    }

    private static void ToggleSelection<T>(HashSet<T> selection, T item, bool additive)
    {
        if (!additive)
        {
            var wasOnly = selection.Count == 1 && selection.Contains(item);
            selection.Clear();
            if (!wasOnly) selection.Add(item);
        }
        else if (!selection.Remove(item))
        {
            selection.Add(item);
        }
    }

    private void ApplyBoxSelection(ViewKind view)
    {
        var minX = Math.Min(_boxStart.X, _boxCurrent.X);
        var maxX = Math.Max(_boxStart.X, _boxCurrent.X);
        var minY = Math.Min(_boxStart.Y, _boxCurrent.Y);
        var maxY = Math.Max(_boxStart.Y, _boxCurrent.Y);
        bool Inside(Point p) => p.X >= minX && p.X <= maxX && p.Y >= minY && p.Y <= maxY;
        var cam = PaneCamera(view);

        if (_mode == ComponentMode.Object)
        {
            if (!_dragShift) _selectedObjects.Clear();
            foreach (var obj in _scene.Objects)
            {
                if (!obj.Visible) continue;
                if (Project(cam, obj.CenterWorld()) is { } p &&
                    Inside(new Point(p.X, p.Y)))
                {
                    _selectedObjects.Add(obj.Id);
                    _activeObjectId = obj.Id;
                }
            }
            return;
        }
        if (ActiveObject is not { } active) return;
        switch (_mode)
        {
            case ComponentMode.Vertex:
                if (!_dragShift) _selectedVertices.Clear();
                for (var i = 0; i < active.Vertices.Count; i++)
                {
                    if (Project(cam, active.TransformPoint(active.Vertices[i]))
                            is { } p && Inside(new Point(p.X, p.Y)))
                        _selectedVertices.Add(i);
                }
                break;
            case ComponentMode.Edge:
                if (!_dragShift) _selectedEdges.Clear();
                foreach (var (a, b) in active.GetEdges())
                {
                    var mid = (active.Vertices[a] + active.Vertices[b]) * 0.5f;
                    if (Project(cam, active.TransformPoint(mid)) is { } p &&
                        Inside(new Point(p.X, p.Y)))
                        _selectedEdges.Add((a, b));
                }
                break;
            case ComponentMode.Face:
                if (!_dragShift) _selectedFaces.Clear();
                for (var i = 0; i < active.Faces.Count; i++)
                {
                    var center = active.TransformPoint(active.FaceCenterLocal(i));
                    if (Project(cam, center) is { } p && Inside(new Point(p.X, p.Y)))
                        _selectedFaces.Add(i);
                }
                break;
        }
    }

    private void OnViewportPointerWheel(ViewKind view, PointerRoutedEventArgs e)
    {
        _hoverView = view;
        var delta = e.GetCurrentPoint(_panes[view].Overlay)
            .Properties.MouseWheelDelta;
        // Maya dolly.
        ZoomView(view, Math.Exp(-delta * 0.0012));
        RenderViewport();
        e.Handled = true;
    }


    // ---------- ring menu (Maya marking menu / curve-flick style) ----------

    private bool _ringMenuOpen;
    private bool _ringMenuPinned;
    private ViewKind _ringMenuView = ViewKind.Perspective;
    private Point _ringMenuCenter;
    private int _ringMenuHighlight = -1;

    private const double RingInnerRadius = 40;
    private const double RingOuterRadius = 112;
    private const double RingLabelRadius = 76;

    // Clockwise from the top: component modes, then tools.
    private (string Label, Action Action)[] RingItems() => new (string, Action)[]
    {
        ("オブジェクト", () => SetComponentMode(ComponentMode.Object)),
        ("頂点", () => SetComponentMode(ComponentMode.Vertex)),
        ("エッジ", () => SetComponentMode(ComponentMode.Edge)),
        ("フェース", () => SetComponentMode(ComponentMode.Face)),
        ("スケール", () => SelectTool(Tool.Scale)),
        ("回転", () => SelectTool(Tool.Rotate)),
        ("移動", () => SelectTool(Tool.Move)),
        ("選択", () => SelectTool(Tool.Select)),
    };

    private void OpenRingMenu(ViewKind view, Point center)
    {
        CloseRingMenu();
        _ringMenuOpen = true;
        _ringMenuPinned = false;
        _ringMenuView = view;
        _ringMenuCenter = center;
        _ringMenuHighlight = -1;
        DrawRingMenu();
    }

    private void CloseRingMenu()
    {
        if (!_ringMenuOpen) return;
        _panes[_ringMenuView].RingCanvas.Children.Clear();
        _ringMenuOpen = false;
        _ringMenuPinned = false;
        _ringMenuHighlight = -1;
    }

    private int RingItemAt(ViewKind view, Point point)
    {
        if (!_ringMenuOpen || view != _ringMenuView) return -1;
        var dx = point.X - _ringMenuCenter.X;
        var dy = point.Y - _ringMenuCenter.Y;
        var distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance < RingInnerRadius - 4) return -1;
        // Angle clockwise from the top, in 45-degree sectors.
        var angle = Math.Atan2(dx, -dy) * 180.0 / Math.PI;
        if (angle < 0) angle += 360;
        return (int)Math.Round(angle / 45.0) % 8;
    }

    private void UpdateRingHighlight(Point point)
    {
        var item = RingItemAt(_ringMenuView, point);
        if (item == _ringMenuHighlight) return;
        _ringMenuHighlight = item;
        DrawRingMenu();
    }

    private void ExecuteRingItem(int item)
    {
        var items = RingItems();
        if (item < 0 || item >= items.Length) return;
        // Like a normal left click: select the object under the pointer
        // (the ring center, where the right button was pressed) before
        // applying the chosen mode/tool. Clicking empty space keeps the
        // current selection, and re-selecting the active object keeps its
        // component selection.
        if (PickObject(_ringMenuView, _ringMenuCenter) is { } hit &&
            hit.Object.Id != _activeObjectId)
        {
            SelectObject(hit.Object.Id, additive: false);
        }
        items[item].Action();
        RefreshAll();
    }

    private void DrawRingMenu()
    {
        var canvas = _panes[_ringMenuView].RingCanvas;
        canvas.Children.Clear();
        if (!_ringMenuOpen) return;
        var center = _ringMenuCenter;
        var items = RingItems();

        for (var i = 0; i < items.Length; i++)
        {
            var highlighted = i == _ringMenuHighlight;
            var sector = new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = RingSectorGeometry(center, i),
                Fill = new SolidColorBrush(highlighted
                    ? Windows.UI.Color.FromArgb(235, 240, 140, 40)
                    : Windows.UI.Color.FromArgb(215, 45, 45, 48)),
                Stroke = new SolidColorBrush(
                    Windows.UI.Color.FromArgb(255, 25, 25, 27)),
                StrokeThickness = 1.5,
            };
            canvas.Children.Add(sector);

            var angle = (-90 + i * 45) * Math.PI / 180.0;
            var label = new TextBlock
            {
                Text = items[i].Label,
                FontSize = 13,
                Width = 84,
                TextAlignment = TextAlignment.Center,
                Foreground = new SolidColorBrush(highlighted
                    ? Colors.Black
                    : Colors.White),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(label,
                center.X + Math.Cos(angle) * RingLabelRadius - 42);
            Canvas.SetTop(label,
                center.Y + Math.Sin(angle) * RingLabelRadius - 10);
            canvas.Children.Add(label);
        }

        var centerCircle = new Ellipse
        {
            Width = RingInnerRadius * 2 - 6,
            Height = RingInnerRadius * 2 - 6,
            Fill = new SolidColorBrush(
                Windows.UI.Color.FromArgb(225, 35, 35, 38)),
            Stroke = new SolidColorBrush(
                Windows.UI.Color.FromArgb(255, 120, 120, 125)),
            StrokeThickness = 1.5,
        };
        Canvas.SetLeft(centerCircle, center.X - RingInnerRadius + 3);
        Canvas.SetTop(centerCircle, center.Y - RingInnerRadius + 3);
        canvas.Children.Add(centerCircle);

        var centerLabel = new TextBlock
        {
            Text = _ringMenuHighlight >= 0
                ? items[_ringMenuHighlight].Label
                : "フリック",
            FontSize = 11,
            Width = 72,
            TextAlignment = TextAlignment.Center,
            Foreground = new SolidColorBrush(Colors.White),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(centerLabel, center.X - 36);
        Canvas.SetTop(centerLabel, center.Y - 8);
        canvas.Children.Add(centerLabel);
    }

    private static PathGeometry RingSectorGeometry(Point center, int index)
    {
        const double gapDegrees = 2.5;
        var startAngle = (-90 + index * 45 - 22.5 + gapDegrees) * Math.PI / 180.0;
        var endAngle = (-90 + index * 45 + 22.5 - gapDegrees) * Math.PI / 180.0;
        Point At(double radius, double angle) => new(
            center.X + Math.Cos(angle) * radius,
            center.Y + Math.Sin(angle) * radius);

        var figure = new PathFigure
        {
            StartPoint = At(RingInnerRadius, startAngle),
            IsClosed = true,
        };
        figure.Segments.Add(new LineSegment
            { Point = At(RingOuterRadius, startAngle) });
        figure.Segments.Add(new ArcSegment
        {
            Point = At(RingOuterRadius, endAngle),
            Size = new Size(RingOuterRadius, RingOuterRadius),
            SweepDirection = SweepDirection.Clockwise,
        });
        figure.Segments.Add(new LineSegment
            { Point = At(RingInnerRadius, endAngle) });
        figure.Segments.Add(new ArcSegment
        {
            Point = At(RingInnerRadius, startAngle),
            Size = new Size(RingInnerRadius, RingInnerRadius),
            SweepDirection = SweepDirection.Counterclockwise,
        });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    // ---------- keyboard (Maya hotkeys) ----------

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (IsTextInputFocused(e)) return;
        var ctrl = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        switch (e.Key)
        {
            case VirtualKey.Z when ctrl:
                Undo();
                break;
            case VirtualKey.Y when ctrl:
                Redo();
                break;
            case VirtualKey.D when ctrl:
                DuplicateSelected();
                break;
            case VirtualKey.S when ctrl:
                _ = SaveProjectAsync(saveAs: false);
                break;
            case VirtualKey.O when ctrl:
                _ = OpenAsync();
                break;
            case VirtualKey.N when ctrl:
                _ = NewSceneAsync();
                break;
            case VirtualKey.Q:
                SelectTool(Tool.Select);
                break;
            case VirtualKey.J:
                ConnectVerticesActive();
                break;
            case VirtualKey.I when _insetMode:
                _insetIndividual = !_insetIndividual;
                SyncInsetSettings();
                UpdateInsetStatus();
                RenderViewport();
                e.Handled = true;
                break;
            case VirtualKey.I:
                InsetActive();
                e.Handled = true;
                break;
            case VirtualKey.O when _insetMode:
                _insetOutset = !_insetOutset;
                SyncInsetSettings();
                UpdateInsetStatus();
                RenderViewport();
                e.Handled = true;
                break;
            case VirtualKey.B when _insetMode:
                _insetBoundary = !_insetBoundary;
                SyncInsetSettings();
                UpdateInsetStatus();
                RenderViewport();
                e.Handled = true;
                break;
            case VirtualKey.G:
                MakeFaceActive();
                e.Handled = true;
                break;
            case VirtualKey.K:
                KnifeActive();
                break;
            case VirtualKey.Enter:
                if (_insetMode) ConfirmInset();
                else if (_knifeMode) ConfirmKnife();
                break;
            case VirtualKey.W:
                SelectTool(Tool.Move);
                break;
            case VirtualKey.E:
                SelectTool(Tool.Rotate);
                break;
            case VirtualKey.R:
                SelectTool(Tool.Scale);
                break;
            case VirtualKey.F:
                FrameSelection();
                break;
            case VirtualKey.A:
                FrameAll();
                break;
            case VirtualKey.F8:
                SetComponentMode(ComponentMode.Object);
                break;
            case VirtualKey.F9:
                SetComponentMode(ComponentMode.Vertex);
                break;
            case VirtualKey.F10:
                SetComponentMode(ComponentMode.Edge);
                break;
            case VirtualKey.F11:
                SetComponentMode(ComponentMode.Face);
                break;
            case VirtualKey.Number4:
                SetShading(ShadingMode.Wireframe);
                break;
            case VirtualKey.Number5:
                SetShading(ShadingMode.Solid);
                break;
            case VirtualKey.Number6:
                SetShading(ShadingMode.Material);
                break;
            case VirtualKey.X:
                _axisConstraint = _axisConstraint == Axis.X ? Axis.None : Axis.X;
                RenderViewport();
                UpdateStatus();
                break;
            case VirtualKey.Y:
                _axisConstraint = _axisConstraint == Axis.Y ? Axis.None : Axis.Y;
                RenderViewport();
                UpdateStatus();
                break;
            case VirtualKey.Z:
                _axisConstraint = _axisConstraint == Axis.Z ? Axis.None : Axis.Z;
                RenderViewport();
                UpdateStatus();
                break;
            case VirtualKey.Delete:
                DeleteSelected();
                break;
            case VirtualKey.Escape:
                if (_ringMenuOpen)
                {
                    CloseRingMenu();
                }
                else if (_edgeLoopMode)
                {
                    CancelEdgeLoop();
                }
                else if (_edgeOffsetMode)
                {
                    CancelEdgeOffset();
                }
                else if (_bevelMode)
                {
                    CancelBevel();
                }
                else if (_insetMode)
                {
                    CancelInset();
                }
                else if (_knifeMode)
                {
                    CancelKnife();
                }
                else if (_extrudeDragMode && _dragKind != DragKind.Transform)
                {
                    CancelExtrude();
                }
                else if (_dragKind == DragKind.Transform && _dragSnapshot != null &&
                    _dragHistoryPushed)
                {
                    _scene = _dragSnapshot;
                    _dragKind = DragKind.None;
                    RefreshAll();
                }
                else
                {
                    _axisConstraint = Axis.None;
                    RenderViewport();
                    UpdateStatus();
                }
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Undo()
    {
        if (_history.TryUndo(_scene, CaptureSelection(),
                out var previous, out var selection))
        {
            _scene = previous;
            RestoreSelection(selection);
            _dirty = true;
            RefreshAll();
        }
    }

    private void Redo()
    {
        if (_history.TryRedo(_scene, CaptureSelection(),
                out var next, out var selection))
        {
            _scene = next;
            RestoreSelection(selection);
            _dirty = true;
            RefreshAll();
        }
    }

    private void PruneSelection()
    {
        _selectedObjects.RemoveWhere(id => _scene.Find(id) == null);
        if (_activeObjectId is { } id && _scene.Find(id) == null)
            _activeObjectId = _selectedObjects.FirstOrDefault();
        if (_selectedObjects.Count == 0) _activeObjectId = null;
        ClearComponentSelection();
    }
}

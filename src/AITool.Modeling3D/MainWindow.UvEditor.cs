using System.Numerics;
using AITool.Modeling3D.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace AITool.Modeling3D;

/// <summary>
/// UV editor window for the active object. UVs are per-vertex, so moving
/// a UV point moves every face corner sharing that vertex.
/// - LMB click: select UV point (Shift adds), drag: move selection
/// - LMB drag on empty space: box select, Ctrl drag: snap 0.05
/// - Wheel: zoom, MMB / RMB drag: pan, F: fit, Ctrl+A: select all
/// Faces selected in the 3D view (face mode) are highlighted.
///
/// Performance: geometry lives in UV coordinates inside a transformed
/// canvas, so pan/zoom only changes the transform. Face/edge/dot
/// geometries are cached and rebuilt only when the mesh, UVs, materials
/// or selection actually change (hash check); dragging UV points updates
/// just the affected path segment endpoints, and dots are two batched
/// paths instead of one element per vertex.
/// </summary>
public sealed partial class MainWindow
{
    private Window? _uvWindow;
    private Canvas? _uvCanvas;       // screen space, receives pointer input
    private Canvas? _uvWorld;        // UV space, transformed to screen
    private Canvas? _uvMeshLayer;    // face fills (cached, UV space)
    private Canvas? _uvScreenLayer;  // edges + dots (screen space)
    private Canvas? _uvEdgesLayer;   // UV edges, constant line width
    private Canvas? _uvDotsLayer;    // UV points (cached, batched)
    private Microsoft.UI.Xaml.Shapes.Path? _uvCheckerPath;
    private Microsoft.UI.Xaml.Shapes.Path? _uvAreaFill;
    private Microsoft.UI.Xaml.Shapes.Path? _uvAreaStroke;
    private Microsoft.UI.Xaml.Shapes.Path? _uvGridPath;
    private Microsoft.UI.Xaml.Shapes.Path? _uvEdgesPath;
    private Rectangle? _uvBoxRect;
    private TextBlock? _uvStatus;
    private readonly HashSet<int> _uvSelection = new();
    private double _uvScale = 500;      // pixels per UV unit
    private Point _uvOffset = new(60, 60); // screen pos of UV (0,1) top-left
    private bool _uvFitted;
    private bool _uvChecker = true;
    private double _uvCheckerWidth;
    private double _uvCheckerHeight;

    // Cached-geometry invalidation keys (0 = nothing built).
    private int _uvMeshKey;
    private int _uvDotsKey;
    private Point _uvScreenOffset; // pan translation of the screen layer

    // Path segment endpoints per vertex, for drag-time point updates.
    private readonly Dictionary<int, List<(PathFigure? Figure,
        LineSegment? Segment, bool Screen)>> _uvCornerRefs = new();
    private readonly Dictionary<int, List<(PathFigure? Figure,
        LineSegment? Segment, int Corner)>> _uvDotRefs = new();

    private enum UvDrag { None, Move, Box, Pan }
    private UvDrag _uvDrag = UvDrag.None;
    private Point _uvDragStart;
    private Point _uvDragCurrent;
    private Dictionary<int, Vector2> _uvDragStartUvs = new();
    private bool _uvDragMoved;
    private bool _uvDragHistoryPushed;

    private void OpenUvEditor()
    {
        if (_uvWindow != null)
        {
            _uvWindow.Activate();
            RefreshUvEditor();
            return;
        }

        var root = new Grid { Background = Brush(38, 38, 40) };
        root.RowDefinitions.Add(new RowDefinition
            { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition
            { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition
            { Height = GridLength.Auto });

        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Padding = new Thickness(6),
            Background = Brush(38, 38, 40),
        };
        Canvas.SetZIndex(toolbar, 10);
        toolbar.Children.Add(UvButton("元に戻す", Undo));
        toolbar.Children.Add(UvButton("やり直し", Redo));
        toolbar.Children.Add(UvButton("ボックス投影", () =>
            UvEdit(obj => UvOps.BoxProject(obj))));
        toolbar.Children.Add(UvButton("平面投影 (上)", () =>
            UvEdit(obj => UvOps.PlanarProjectTop(obj))));
        toolbar.Children.Add(UvButton("平面投影 (正面)", () =>
            UvEdit(obj => UvOps.PlanarProjectFront(obj))));
        toolbar.Children.Add(UvButton("0-1に正規化", () =>
            UvEdit(obj => UvOps.Normalize(obj))));
        toolbar.Children.Add(UvButton("選択を90°回転", () =>
            UvEdit(obj => UvOps.Rotate(obj, _uvSelection, 90f))));
        toolbar.Children.Add(UvButton("選択を拡大", () =>
            UvEdit(obj => UvOps.Scale(obj, _uvSelection, 1.25f))));
        toolbar.Children.Add(UvButton("選択を縮小", () =>
            UvEdit(obj => UvOps.Scale(obj, _uvSelection, 0.8f))));
        toolbar.Children.Add(UvButton("全選択", () =>
        {
            if (ActiveObject is { } obj)
            {
                _uvSelection.Clear();
                for (var i = 0; i < obj.Vertices.Count; i++)
                    _uvSelection.Add(i);
                DrawUvEditor();
            }
        }));
        var checker = new ToggleSwitch
        {
            Header = "チェッカー",
            IsOn = _uvChecker,
            FontSize = 11,
            MinWidth = 0,
        };
        checker.Toggled += (_, _) =>
        {
            _uvChecker = checker.IsOn;
            ApplyUvCheckerVisibility();
        };
        toolbar.Children.Add(checker);
        toolbar.Children.Add(UvButton("全体表示 (F)", FitUvView));
        Grid.SetRow(toolbar, 0);
        root.Children.Add(toolbar);

        _uvCanvas = new Canvas { Background = Brush(30, 30, 32) };
        _uvWorld = new Canvas();
        _uvCanvas.Children.Add(_uvWorld);
        BuildUvStaticLayer();
        _uvCheckerPath = new Microsoft.UI.Xaml.Shapes.Path
        {
            Fill = Brush(70, 70, 74),
            IsHitTestVisible = false,
        };
        _uvCanvas.Children.Add(_uvCheckerPath);
        _uvMeshLayer = new Canvas { IsHitTestVisible = false };
        _uvCanvas.Children.Add(_uvMeshLayer);
        // Edges and dots live in screen space so line width and point
        // size never change with zoom.
        _uvScreenLayer = new Canvas { IsHitTestVisible = false };
        _uvEdgesLayer = new Canvas { IsHitTestVisible = false };
        _uvDotsLayer = new Canvas { IsHitTestVisible = false };
        _uvGridPath = new Microsoft.UI.Xaml.Shapes.Path
        {
            Stroke = Brush(90, 90, 96),
            StrokeThickness = 0.5,
            IsHitTestVisible = false,
        };
        _uvAreaStroke = new Microsoft.UI.Xaml.Shapes.Path
        {
            Stroke = Brush(200, 200, 200),
            StrokeThickness = 1.5,
            IsHitTestVisible = false,
        };
        _uvScreenLayer.Children.Add(_uvGridPath);
        _uvScreenLayer.Children.Add(_uvAreaStroke);
        _uvScreenLayer.Children.Add(_uvEdgesLayer);
        _uvScreenLayer.Children.Add(_uvDotsLayer);
        _uvCanvas.Children.Add(_uvScreenLayer);
        _uvBoxRect = new Rectangle
        {
            Stroke = Brush(255, 160, 40),
            StrokeThickness = 1,
            Fill = new SolidColorBrush(Color.FromArgb(40, 255, 160, 40)),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        _uvCanvas.Children.Add(_uvBoxRect);
        _uvCanvas.PointerPressed += OnUvPointerPressed;
        _uvCanvas.PointerMoved += OnUvPointerMoved;
        _uvCanvas.PointerReleased += OnUvPointerReleased;
        _uvCanvas.PointerWheelChanged += OnUvPointerWheel;
        _uvCanvas.SizeChanged += (_, args) =>
        {
            _uvCanvas.Clip = new RectangleGeometry
            {
                Rect = new Rect(0, 0, args.NewSize.Width, args.NewSize.Height),
            };
            if (!_uvFitted) FitUvView();
        };
        Grid.SetRow(_uvCanvas, 1);
        root.Children.Add(_uvCanvas);

        _uvStatus = new TextBlock
        {
            FontSize = 11,
            Padding = new Thickness(8, 4, 8, 6),
        };
        var statusBar = new Border
        {
            Background = Brush(38, 38, 40),
            Child = _uvStatus,
        };
        Canvas.SetZIndex(statusBar, 10);
        Grid.SetRow(statusBar, 2);
        root.Children.Add(statusBar);

        _uvWindow = new Window
        {
            Title = "UVエディタ - AITool 3DModeling",
            Content = root,
        };
        _uvWindow.AppWindow.Resize(new Windows.Graphics.SizeInt32(960, 760));
        _uvWindow.Closed += (_, _) =>
        {
            _uvWindow = null;
            _uvCanvas = null;
            _uvWorld = null;
            _uvMeshLayer = null;
            _uvScreenLayer = null;
            _uvEdgesLayer = null;
            _uvDotsLayer = null;
            _uvCheckerPath = null;
            _uvAreaFill = null;
            _uvAreaStroke = null;
            _uvGridPath = null;
            _uvEdgesPath = null;
            _uvBoxRect = null;
            _uvStatus = null;
            _uvFitted = false;
            _uvMeshKey = 0;
            _uvDotsKey = 0;
            _uvCornerRefs.Clear();
            _uvDotRefs.Clear();
        };
        root.KeyDown += OnUvKeyDown;
        root.IsTabStop = true;
        _uvWindow.Activate();
        RefreshUvEditor();
    }

    private Button UvButton(string text, Action onClick)
    {
        var button = new Button { Content = text, FontSize = 11 };
        button.Click += (_, _) => onClick();
        return button;
    }

    private void UvEdit(Action<MeshObject> edit)
    {
        if (ActiveObject is not { } obj || obj.Locked)
        {
            if (_uvStatus != null)
                _uvStatus.Text = "編集できるオブジェクトが選択されていません";
            return;
        }
        Execute(() =>
        {
            UvOps.EnsureUvs(obj);
            edit(obj);
        });
    }

    /// <summary>Called from RefreshAll; redraws when the window is open.</summary>
    private void RefreshUvEditor()
    {
        if (_uvWindow == null) return;
        if (ActiveObject is { } obj)
        {
            UvOps.EnsureUvs(obj);
            _uvSelection.RemoveWhere(i => i >= obj.Vertices.Count);
            _uvWindow.Title =
                $"UVエディタ - {obj.Name} - AITool 3DModeling";
        }
        DrawUvEditor();
    }

    // ---------- view transform ----------

    private Point UvToScreen(Vector2 uv) => new(
        _uvOffset.X + uv.X * _uvScale,
        _uvOffset.Y + (1 - uv.Y) * _uvScale);

    private Vector2 ScreenToUv(Point point) => new(
        (float)((point.X - _uvOffset.X) / _uvScale),
        (float)(1 - (point.Y - _uvOffset.Y) / _uvScale));

    private void FitUvView()
    {
        if (_uvCanvas == null) return;
        var width = _uvCanvas.ActualWidth;
        var height = _uvCanvas.ActualHeight;
        if (width < 10 || height < 10) return;
        _uvScale = Math.Min(width, height) * 0.82;
        _uvOffset = new Point((width - _uvScale) / 2, (height - _uvScale) / 2);
        _uvFitted = true;
        ApplyUvTransform();
        ScheduleUvDotsResize();
    }

    /// <summary>Pan/zoom: transform + stroke widths only, no rebuild.</summary>
    private void ApplyUvTransform()
    {
        if (_uvWorld == null) return;
        var transform = new MatrixTransform
        {
            Matrix = new Matrix(
                _uvScale, 0, 0, -_uvScale,
                _uvOffset.X, _uvOffset.Y + _uvScale),
        };
        _uvWorld.RenderTransform = transform;
        if (_uvMeshLayer != null)
            _uvMeshLayer.RenderTransform = transform;
        UpdateUvCheckerClip();
    }

    /// <summary>
    /// Checkerboard at a constant 16px cell size regardless of zoom,
    /// clipped to the 0..1 area.
    /// </summary>
    private void UpdateUvCheckerClip()
    {
        if (_uvCheckerPath == null || _uvCanvas == null) return;
        var topLeft = UvToScreen(new Vector2(0, 1));
        _uvCheckerPath.Clip = new RectangleGeometry
        {
            Rect = new Rect(topLeft.X, topLeft.Y, _uvScale, _uvScale),
        };
        var width = _uvCanvas.ActualWidth;
        var height = _uvCanvas.ActualHeight;
        if (width <= 0 || height <= 0) return;
        if (_uvCheckerPath.Data is PathGeometry existing &&
            existing.Figures.Count > 0 &&
            Math.Abs(_uvCheckerWidth - width) < 1 &&
            Math.Abs(_uvCheckerHeight - height) < 1)
            return;
        _uvCheckerWidth = width;
        _uvCheckerHeight = height;
        const double cell = 16;
        var checker = new PathGeometry();
        for (var y = 0; y * cell < height; y++)
        for (var x = 0; x * cell < width; x++)
        {
            if ((x + y) % 2 == 0) continue;
            checker.Figures.Add(SquareFigure(x * cell, y * cell, cell));
        }
        _uvCheckerPath.Data = checker;
    }

    private void ApplyUvCheckerVisibility()
    {
        if (_uvCheckerPath != null)
            _uvCheckerPath.Visibility = _uvChecker
                ? Visibility.Visible : Visibility.Collapsed;
        if (_uvAreaFill != null)
            _uvAreaFill.Visibility = _uvChecker
                ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>0..1 area fill in UV space (checker is screen-fixed).</summary>
    private void BuildUvStaticLayer()
    {
        if (_uvWorld == null) return;

        _uvAreaFill = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = new PathGeometry { Figures = { SquareFigure(0, 0, 1) } },
            Fill = Brush(45, 45, 48),
            IsHitTestVisible = false,
        };
        _uvWorld.Children.Add(_uvAreaFill);

        ApplyUvCheckerVisibility();
    }

    private static PathFigure SquareFigure(double x, double y, double size)
    {
        var figure = new PathFigure
        {
            StartPoint = new Point(x, y),
            IsClosed = true,
        };
        figure.Segments.Add(new LineSegment { Point = new Point(x + size, y) });
        figure.Segments.Add(new LineSegment
            { Point = new Point(x + size, y + size) });
        figure.Segments.Add(new LineSegment { Point = new Point(x, y + size) });
        return figure;
    }

    private static PathFigure LineFigure(double x1, double y1,
        double x2, double y2)
    {
        var figure = new PathFigure { StartPoint = new Point(x1, y1) };
        figure.Segments.Add(new LineSegment { Point = new Point(x2, y2) });
        return figure;
    }

    // ---------- cached mesh / dot geometry ----------

    private void DrawUvEditor()
    {
        if (_uvCanvas == null || _uvWorld == null) return;
        if (!_uvFitted) FitUvView();
        ApplyUvTransform();
        if (_uvGridPath?.Data == null) UpdateUvGridGeometry();

        if (ActiveObject is not { } obj)
        {
            _uvMeshLayer?.Children.Clear();
            _uvEdgesLayer?.Children.Clear();
            _uvDotsLayer?.Children.Clear();
            _uvMeshKey = 0;
            _uvDotsKey = 0;
            if (_uvStatus != null)
                _uvStatus.Text = "オブジェクトが選択されていません";
            return;
        }
        UvOps.EnsureUvs(obj);
        _scene.EnsureMaterials();

        var meshKey = ComputeUvMeshKey(obj);
        if (meshKey != _uvMeshKey)
        {
            RebuildUvMeshGeometry(obj);
            _uvMeshKey = meshKey;
            _uvDotsKey = 0; // dots follow the mesh
        }
        var dotsKey = ComputeUvDotsKey(obj);
        if (dotsKey != _uvDotsKey)
        {
            RebuildUvDots(obj);
            _uvDotsKey = dotsKey;
        }
        UpdateUvStatus(obj);
    }

    private int ComputeUvMeshKey(MeshObject obj)
    {
        var hash = new HashCode();
        hash.Add(obj.Id);
        hash.Add(obj.Vertices.Count);
        hash.Add(obj.Faces.Count);
        foreach (var uv in obj.Uvs)
        {
            hash.Add(uv.X);
            hash.Add(uv.Y);
        }
        foreach (var face in obj.Faces)
            foreach (var index in face)
                hash.Add(index);
        for (var i = 0; i < obj.Faces.Count; i++)
            hash.Add(obj.FaceSlot(i));
        foreach (var slot in obj.MaterialSlots)
        {
            var material = _scene.FindMaterial(slot);
            if (material == null) continue;
            hash.Add(material.R);
            hash.Add(material.G);
            hash.Add(material.B);
        }
        hash.Add(_mode);
        if (_mode == ComponentMode.Face)
            foreach (var face in _selectedFaces.OrderBy(i => i))
                hash.Add(face);
        return hash.ToHashCode();
    }

    private int ComputeUvDotsKey(MeshObject obj)
    {
        var hash = new HashCode();
        hash.Add(obj.Id);
        hash.Add(obj.Vertices.Count);
        foreach (var index in _uvSelection.OrderBy(i => i))
            hash.Add(index);
        return hash.ToHashCode();
    }

    private void RebuildUvMeshGeometry(MeshObject obj)
    {
        if (_uvMeshLayer == null) return;
        _uvMeshLayer.Children.Clear();
        _uvCornerRefs.Clear();

        var fills = new Dictionary<int, PathGeometry>();
        var selectedFill = new PathGeometry();
        var edges = new PathGeometry();
        for (var faceIndex = 0; faceIndex < obj.Faces.Count; faceIndex++)
        {
            var face = obj.Faces[faceIndex];
            if (face.Length < 3) continue;
            var isSelectedFace = _mode == ComponentMode.Face &&
                                 _selectedFaces.Contains(faceIndex);
            PathGeometry fillGeometry;
            if (isSelectedFace)
            {
                fillGeometry = selectedFill;
            }
            else
            {
                var slot = obj.FaceSlot(faceIndex);
                if (!fills.TryGetValue(slot, out var geometry))
                    fills[slot] = geometry = new PathGeometry();
                fillGeometry = geometry;
            }
            fillGeometry.Figures.Add(UvFaceFigure(obj, face, screen: false));
            edges.Figures.Add(UvFaceFigure(obj, face, screen: true));
        }
        foreach (var (slot, geometry) in fills)
        {
            var material = _scene.SlotMaterial(obj, slot);
            _uvMeshLayer.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = geometry,
                Fill = new SolidColorBrush(Color.FromArgb(40,
                    (byte)(Math.Clamp(material.R, 0, 1) * 255),
                    (byte)(Math.Clamp(material.G, 0, 1) * 255),
                    (byte)(Math.Clamp(material.B, 0, 1) * 255))),
                IsHitTestVisible = false,
            });
        }
        if (selectedFill.Figures.Count > 0)
        {
            _uvMeshLayer.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = selectedFill,
                Fill = new SolidColorBrush(Color.FromArgb(70, 240, 140, 40)),
                IsHitTestVisible = false,
            });
        }
        _uvEdgesPath = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = edges,
            Stroke = Brush(170, 220, 255),
            StrokeThickness = 1,
            IsHitTestVisible = false,
        };
        _uvEdgesLayer?.Children.Clear();
        _uvEdgesLayer?.Children.Add(_uvEdgesPath);
    }

    /// <summary>
    /// Face polygon; fills in UV space, edges in screen space.
    /// Registers segment refs for drag/zoom point updates.
    /// </summary>
    private PathFigure UvFaceFigure(MeshObject obj, int[] face, bool screen)
    {
        var figure = new PathFigure { IsClosed = true };
        for (var i = 0; i < face.Length; i++)
        {
            var vertex = face[i];
            var point = UvCornerPoint(obj.Uvs[vertex], screen);
            if (i == 0)
            {
                figure.StartPoint = point;
                AddUvCornerRef(vertex, figure, null, screen);
            }
            else
            {
                var segment = new LineSegment { Point = point };
                figure.Segments.Add(segment);
                AddUvCornerRef(vertex, null, segment, screen);
            }
        }
        return figure;
    }

    private Point UvCornerPoint(Vector2 uv, bool screen)
    {
        if (!screen) return new Point(uv.X, uv.Y);
        var point = UvToScreen(uv);
        return new Point(point.X - _uvScreenOffset.X,
            point.Y - _uvScreenOffset.Y);
    }

    private void AddUvCornerRef(int vertex, PathFigure? figure,
        LineSegment? segment, bool screen)
    {
        if (!_uvCornerRefs.TryGetValue(vertex, out var list))
            _uvCornerRefs[vertex] = list = new();
        list.Add((figure, segment, screen));
    }

    private void RebuildUvDots(MeshObject obj)
    {
        if (_uvDotsLayer == null) return;
        _uvDotsLayer.Children.Clear();
        _uvDotRefs.Clear();

        var normal = new PathGeometry();
        var selected = new PathGeometry();
        var showAll = obj.Vertices.Count <= 20000;
        for (var i = 0; i < obj.Vertices.Count; i++)
        {
            var isSelected = _uvSelection.Contains(i);
            if (!showAll && !isSelected) continue;
            var radius = isSelected ? 4.5 : 3.0; // constant pixels
            var figure = UvDotFigure(obj, i, radius);
            (isSelected ? selected : normal).Figures.Add(figure);
        }
        if (normal.Figures.Count > 0)
        {
            _uvDotsLayer.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = normal,
                Fill = Brush(230, 230, 230),
                IsHitTestVisible = false,
            });
        }
        if (selected.Figures.Count > 0)
        {
            _uvDotsLayer.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = selected,
                Fill = Brush(255, 160, 40),
                IsHitTestVisible = false,
            });
        }
    }

    private PathFigure UvDotFigure(MeshObject obj, int vertex, double radius)
    {
        var uv = obj.Uvs[vertex];
        var center = UvToScreen(uv);
        center = new Point(center.X - _uvScreenOffset.X,
            center.Y - _uvScreenOffset.Y);
        var figure = new PathFigure { IsClosed = true };
        // Square dot: corners (-r,-r), (r,-r), (r,r), (-r,r).
        for (var corner = 0; corner < 4; corner++)
        {
            var point = DotCornerPoint(center, radius, corner);
            if (corner == 0)
            {
                figure.StartPoint = point;
                AddUvDotRef(vertex, figure, null, corner);
            }
            else
            {
                var segment = new LineSegment { Point = point };
                figure.Segments.Add(segment);
                AddUvDotRef(vertex, null, segment, corner);
            }
        }
        return figure;
    }

    private static Point DotCornerPoint(Point center, double radius, int corner)
    {
        var dx = corner is 1 or 2 ? radius : -radius;
        var dy = corner is 2 or 3 ? radius : -radius;
        return new Point(center.X + dx, center.Y + dy);
    }

    private void AddUvDotRef(int vertex, PathFigure? figure,
        LineSegment? segment, int corner)
    {
        if (!_uvDotRefs.TryGetValue(vertex, out var list))
            _uvDotRefs[vertex] = list = new();
        list.Add((figure, segment, corner));
    }

    /// <summary>Updates only the path points of the given vertices.</summary>
    private void UpdateUvPoints(MeshObject obj, IEnumerable<int> vertices,
        bool dotsOnly = false)
    {
        foreach (var vertex in vertices)
        {
            var uv = obj.Uvs[vertex];
            if (!dotsOnly && _uvCornerRefs.TryGetValue(vertex, out var corners))
            {
                foreach (var (figure, segment, screen) in corners)
                {
                    var point = UvCornerPoint(uv, screen);
                    if (figure != null) figure.StartPoint = point;
                    if (segment != null) segment.Point = point;
                }
            }
            if (_uvDotRefs.TryGetValue(vertex, out var dots))
            {
                var radius = _uvSelection.Contains(vertex) ? 4.5 : 3.0;
                var center = UvToScreen(uv);
                center = new Point(center.X - _uvScreenOffset.X,
                    center.Y - _uvScreenOffset.Y);
                foreach (var (figure, segment, corner) in dots)
                {
                    var dotPoint = DotCornerPoint(center, radius, corner);
                    if (figure != null) figure.StartPoint = dotPoint;
                    if (segment != null) segment.Point = dotPoint;
                }
            }
        }
    }

    /// <summary>
    /// Edges and dots are drawn in screen space at constant line width /
    /// point size; zooming only repositions them.
    /// </summary>
    private void ScheduleUvDotsResize()
    {
        if (ActiveObject is not { } obj || _uvWindow == null ||
            _uvScreenLayer == null)
            return;
        _uvScreenOffset = new Point(0, 0);
        _uvScreenLayer.RenderTransform = null;
        UpdateUvGridGeometry();
        UpdateUvPoints(obj, _uvCornerRefs.Keys);
    }

    /// <summary>0.1 grid + 0..1 border in screen space (constant width).</summary>
    private void UpdateUvGridGeometry()
    {
        if (_uvGridPath == null || _uvAreaStroke == null) return;
        Point Local(Vector2 uv)
        {
            var point = UvToScreen(uv);
            return new Point(point.X - _uvScreenOffset.X,
                point.Y - _uvScreenOffset.Y);
        }
        var grid = new PathGeometry();
        for (var i = 1; i < 10; i++)
        {
            var p = i / 10f;
            grid.Figures.Add(LineFigurePoints(
                Local(new Vector2(p, 0)), Local(new Vector2(p, 1))));
            grid.Figures.Add(LineFigurePoints(
                Local(new Vector2(0, p)), Local(new Vector2(1, p))));
        }
        _uvGridPath.Data = grid;
        var border = new PathFigure
        {
            StartPoint = Local(Vector2.Zero),
            IsClosed = true,
        };
        border.Segments.Add(new LineSegment
            { Point = Local(new Vector2(1, 0)) });
        border.Segments.Add(new LineSegment
            { Point = Local(Vector2.One) });
        border.Segments.Add(new LineSegment
            { Point = Local(new Vector2(0, 1)) });
        _uvAreaStroke.Data = new PathGeometry { Figures = { border } };
    }

    private static PathFigure LineFigurePoints(Point a, Point b)
    {
        var figure = new PathFigure { StartPoint = a };
        figure.Segments.Add(new LineSegment { Point = b });
        return figure;
    }

    private void UpdateUvStatus(MeshObject obj)
    {
        if (_uvStatus == null || _uvDrag != UvDrag.None) return;
        _uvStatus.Text =
            $"{obj.Name}: 頂点 {obj.Vertices.Count} / 面 {obj.Faces.Count}" +
            $" / UV選択 {_uvSelection.Count}" +
            "   左ドラッグ: UV移動 / 空きスペース: 範囲選択 / " +
            "ホイール: ズーム / 中・右ドラッグ: パン / Ctrl: 0.05スナップ";
    }

    // ---------- pointer interaction ----------

    private int? PickUvPoint(Point point)
    {
        if (ActiveObject is not { } obj) return null;
        int? best = null;
        var bestDistance = 10.0;
        for (var i = 0; i < obj.Vertices.Count; i++)
        {
            var p = UvToScreen(obj.Uvs[i]);
            var dx = p.X - point.X;
            var dy = p.Y - point.Y;
            var distance = dx * dx + dy * dy;
            if (distance < bestDistance * bestDistance)
            {
                bestDistance = Math.Sqrt(distance);
                best = i;
            }
        }
        return best;
    }

    private void OnUvPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_uvCanvas == null) return;
        var properties = e.GetCurrentPoint(_uvCanvas).Properties;
        var point = e.GetCurrentPoint(_uvCanvas).Position;
        _uvDragStart = point;
        _uvDragCurrent = point;
        _uvDragMoved = false;
        _uvDragHistoryPushed = false;

        if (properties.IsMiddleButtonPressed ||
            properties.IsRightButtonPressed)
        {
            _uvDrag = UvDrag.Pan;
        }
        else if (properties.IsLeftButtonPressed)
        {
            var shift = (e.KeyModifiers & VirtualKeyModifiers.Shift) != 0;
            if (PickUvPoint(point) is { } index)
            {
                if (!shift && !_uvSelection.Contains(index))
                    _uvSelection.Clear();
                _uvSelection.Add(index);
                _uvDrag = UvDrag.Move;
                _uvDragStartUvs = _uvSelection.ToDictionary(
                    i => i, i => ActiveObject!.Uvs[i]);
            }
            else
            {
                if (!shift) _uvSelection.Clear();
                _uvDrag = UvDrag.Box;
            }
            DrawUvEditor();
        }
        _uvCanvas.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnUvPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_uvCanvas == null || _uvDrag == UvDrag.None) return;
        var point = e.GetCurrentPoint(_uvCanvas).Position;
        if (Math.Abs(point.X - _uvDragStart.X) +
            Math.Abs(point.Y - _uvDragStart.Y) > 3)
            _uvDragMoved = true;
        _uvDragCurrent = point;

        switch (_uvDrag)
        {
            case UvDrag.Pan:
                var panDelta = new Point(
                    point.X - _uvDragStart.X, point.Y - _uvDragStart.Y);
                _uvOffset = new Point(
                    _uvOffset.X + panDelta.X, _uvOffset.Y + panDelta.Y);
                _uvDragStart = point;
                ApplyUvTransform();
                if (_uvScreenLayer != null)
                {
                    _uvScreenOffset = new Point(
                        _uvScreenOffset.X + panDelta.X,
                        _uvScreenOffset.Y + panDelta.Y);
                    _uvScreenLayer.RenderTransform = new TranslateTransform
                    {
                        X = _uvScreenOffset.X,
                        Y = _uvScreenOffset.Y,
                    };
                }
                break;
            case UvDrag.Move:
                if (ActiveObject is not { } obj || obj.Locked) break;
                if (!_uvDragHistoryPushed)
                {
                    _history.Push(_scene, $"{obj.Name}:UV点を移動", _lastSelection);
                    _uvDragHistoryPushed = true;
                }
                var delta = ScreenToUv(point) - ScreenToUv(_uvDragStart);
                var snap = (e.KeyModifiers & VirtualKeyModifiers.Control) != 0;
                foreach (var (index, startUv) in _uvDragStartUvs)
                {
                    var uv = startUv + delta;
                    if (snap)
                    {
                        uv = new Vector2(
                            MathF.Round(uv.X / 0.05f) * 0.05f,
                            MathF.Round(uv.Y / 0.05f) * 0.05f);
                    }
                    obj.Uvs[index] = uv;
                }
                UpdateUvPoints(obj, _uvDragStartUvs.Keys);
                break;
            case UvDrag.Box:
                if (_uvBoxRect != null)
                {
                    _uvBoxRect.Visibility = Visibility.Visible;
                    _uvBoxRect.Width = Math.Abs(point.X - _uvDragStart.X);
                    _uvBoxRect.Height = Math.Abs(point.Y - _uvDragStart.Y);
                    Canvas.SetLeft(_uvBoxRect,
                        Math.Min(_uvDragStart.X, point.X));
                    Canvas.SetTop(_uvBoxRect,
                        Math.Min(_uvDragStart.Y, point.Y));
                }
                break;
        }
        e.Handled = true;
    }

    private void OnUvPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_uvCanvas == null) return;
        var point = e.GetCurrentPoint(_uvCanvas).Position;
        switch (_uvDrag)
        {
            case UvDrag.Move:
                if (_uvDragMoved && ActiveObject is { } moved)
                {
                    _dirty = true;
                    // Geometry already reflects the drag; keep the cache.
                    _uvMeshKey = ComputeUvMeshKey(moved);
                    RefreshAll();
                }
                break;
            case UvDrag.Box:
                if (_uvBoxRect != null)
                    _uvBoxRect.Visibility = Visibility.Collapsed;
                if (_uvDragMoved && ActiveObject is { } obj)
                {
                    var minX = Math.Min(_uvDragStart.X, point.X);
                    var maxX = Math.Max(_uvDragStart.X, point.X);
                    var minY = Math.Min(_uvDragStart.Y, point.Y);
                    var maxY = Math.Max(_uvDragStart.Y, point.Y);
                    for (var i = 0; i < obj.Vertices.Count; i++)
                    {
                        var p = UvToScreen(obj.Uvs[i]);
                        if (p.X >= minX && p.X <= maxX &&
                            p.Y >= minY && p.Y <= maxY)
                            _uvSelection.Add(i);
                    }
                }
                DrawUvEditor();
                break;
        }
        _uvDrag = UvDrag.None;
        _uvCanvas.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnUvPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_uvCanvas == null) return;
        var point = e.GetCurrentPoint(_uvCanvas).Position;
        var delta = e.GetCurrentPoint(_uvCanvas).Properties.MouseWheelDelta;
        var before = ScreenToUv(point);
        _uvScale = Math.Clamp(
            _uvScale * Math.Exp(delta * 0.0012), 40, 20000);
        var after = UvToScreen(before);
        _uvOffset = new Point(
            _uvOffset.X + point.X - after.X,
            _uvOffset.Y + point.Y - after.Y);
        ApplyUvTransform();
        ScheduleUvDotsResize();
        e.Handled = true;
    }

    private void OnUvKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var shift = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        switch (e.Key)
        {
            case VirtualKey.Z when ctrl && !shift:
                Undo();
                e.Handled = true;
                break;
            case VirtualKey.Z when ctrl && shift:
            case VirtualKey.Y when ctrl:
                Redo();
                e.Handled = true;
                break;
            case VirtualKey.F:
                FitUvView();
                e.Handled = true;
                break;
            case VirtualKey.A when ctrl:
                if (ActiveObject is { } obj)
                {
                    _uvSelection.Clear();
                    for (var i = 0; i < obj.Vertices.Count; i++)
                        _uvSelection.Add(i);
                    DrawUvEditor();
                }
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                _uvSelection.Clear();
                DrawUvEditor();
                e.Handled = true;
                break;
        }
    }
}

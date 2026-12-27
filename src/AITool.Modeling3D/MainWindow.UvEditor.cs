using System.Numerics;
using AITool.Modeling3D.Core;
using Microsoft.UI;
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
/// </summary>
public sealed partial class MainWindow
{
    private Window? _uvWindow;
    private Canvas? _uvCanvas;
    private TextBlock? _uvStatus;
    private readonly HashSet<int> _uvSelection = new();
    private double _uvScale = 500;      // pixels per UV unit
    private Point _uvOffset = new(60, 60); // screen pos of UV (0,1) top-left
    private bool _uvFitted;
    private bool _uvChecker = true;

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
        };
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
            DrawUvEditor();
        };
        toolbar.Children.Add(checker);
        toolbar.Children.Add(UvButton("全体表示 (F)", () =>
        {
            _uvFitted = false;
            DrawUvEditor();
        }));
        Grid.SetRow(toolbar, 0);
        root.Children.Add(toolbar);

        _uvCanvas = new Canvas { Background = Brush(30, 30, 32) };
        _uvCanvas.PointerPressed += OnUvPointerPressed;
        _uvCanvas.PointerMoved += OnUvPointerMoved;
        _uvCanvas.PointerReleased += OnUvPointerReleased;
        _uvCanvas.PointerWheelChanged += OnUvPointerWheel;
        _uvCanvas.SizeChanged += (_, _) => DrawUvEditor();
        Grid.SetRow(_uvCanvas, 1);
        root.Children.Add(_uvCanvas);

        _uvStatus = new TextBlock
        {
            FontSize = 11,
            Padding = new Thickness(8, 4, 8, 6),
            Text = "左ドラッグ: UV移動 / 空きスペース: 範囲選択 / " +
                   "ホイール: ズーム / 中・右ドラッグ: パン / Ctrl: 0.05スナップ",
        };
        Grid.SetRow(_uvStatus, 2);
        root.Children.Add(_uvStatus);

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
            _uvStatus = null;
            _uvFitted = false;
        };
        if (root is FrameworkElement element)
        {
            element.KeyDown += OnUvKeyDown;
            element.IsTabStop = true;
        }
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

    private Point UvToScreen(Vector2 uv) => new(
        _uvOffset.X + uv.X * _uvScale,
        _uvOffset.Y + (1 - uv.Y) * _uvScale);

    private Vector2 ScreenToUv(Point point) => new(
        (float)((point.X - _uvOffset.X) / _uvScale),
        (float)(1 - (point.Y - _uvOffset.Y) / _uvScale));

    private void DrawUvEditor()
    {
        if (_uvCanvas == null) return;
        var width = _uvCanvas.ActualWidth;
        var height = _uvCanvas.ActualHeight;
        if (width < 10 || height < 10) return;
        if (!_uvFitted)
        {
            _uvScale = Math.Min(width, height) * 0.82;
            _uvOffset = new Point(
                (width - _uvScale) / 2, (height - _uvScale) / 2);
            _uvFitted = true;
        }

        _uvCanvas.Children.Clear();
        var origin = UvToScreen(Vector2.Zero);
        var corner = UvToScreen(Vector2.One);
        var left = Math.Min(origin.X, corner.X);
        var top = Math.Min(origin.Y, corner.Y);

        // 0..1 area: checkerboard or flat, with 0.1 grid.
        if (_uvChecker)
        {
            const int cells = 8;
            var cell = _uvScale / cells;
            for (var y = 0; y < cells; y++)
            for (var x = 0; x < cells; x++)
            {
                if ((x + y) % 2 == 0) continue;
                var rect = new Rectangle
                {
                    Width = cell,
                    Height = cell,
                    Fill = Brush(70, 70, 74),
                };
                Canvas.SetLeft(rect, left + x * cell);
                Canvas.SetTop(rect, top + y * cell);
                _uvCanvas.Children.Add(rect);
            }
        }
        var area = new Rectangle
        {
            Width = _uvScale,
            Height = _uvScale,
            Stroke = Brush(200, 200, 200),
            StrokeThickness = 1.5,
            Fill = _uvChecker ? null : Brush(45, 45, 48),
        };
        Canvas.SetLeft(area, left);
        Canvas.SetTop(area, top);
        _uvCanvas.Children.Add(area);
        for (var i = 1; i < 10; i++)
        {
            var p = i / 10.0;
            AddUvLine(UvToScreen(new Vector2((float)p, 0)),
                UvToScreen(new Vector2((float)p, 1)), Brush(90, 90, 96), 0.5);
            AddUvLine(UvToScreen(new Vector2(0, (float)p)),
                UvToScreen(new Vector2(1, (float)p)), Brush(90, 90, 96), 0.5);
        }

        if (ActiveObject is not { } obj)
        {
            if (_uvStatus != null)
                _uvStatus.Text = "オブジェクトが選択されていません";
            return;
        }
        UvOps.EnsureUvs(obj);
        _scene.EnsureMaterials();

        // Face fills grouped by material slot; 3D-selected faces orange.
        var fills = new Dictionary<int, PathGeometry>();
        var selectedFill = new PathGeometry();
        var edges = new PathGeometry();
        for (var faceIndex = 0; faceIndex < obj.Faces.Count; faceIndex++)
        {
            var face = obj.Faces[faceIndex];
            if (face.Length < 3) continue;
            var figure = new PathFigure { IsClosed = true };
            for (var i = 0; i < face.Length; i++)
            {
                var point = UvToScreen(obj.Uvs[face[i]]);
                if (i == 0) figure.StartPoint = point;
                else figure.Segments.Add(new LineSegment { Point = point });
            }
            var isSelectedFace = _mode == ComponentMode.Face &&
                                 _selectedFaces.Contains(faceIndex);
            if (isSelectedFace)
            {
                selectedFill.Figures.Add(figure);
            }
            else
            {
                var slot = obj.FaceSlot(faceIndex);
                if (!fills.TryGetValue(slot, out var geometry))
                    fills[slot] = geometry = new PathGeometry();
                geometry.Figures.Add(figure);
            }
            var edgeFigure = new PathFigure { IsClosed = true };
            for (var i = 0; i < face.Length; i++)
            {
                var point = UvToScreen(obj.Uvs[face[i]]);
                if (i == 0) edgeFigure.StartPoint = point;
                else edgeFigure.Segments.Add(
                    new LineSegment { Point = point });
            }
            edges.Figures.Add(edgeFigure);
        }
        foreach (var (slot, geometry) in fills)
        {
            var material = _scene.SlotMaterial(obj, slot);
            _uvCanvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = geometry,
                Fill = new SolidColorBrush(Color.FromArgb(110,
                    (byte)(Math.Clamp(material.R, 0, 1) * 255),
                    (byte)(Math.Clamp(material.G, 0, 1) * 255),
                    (byte)(Math.Clamp(material.B, 0, 1) * 255))),
            });
        }
        if (selectedFill.Figures.Count > 0)
        {
            _uvCanvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = selectedFill,
                Fill = new SolidColorBrush(
                    Color.FromArgb(140, 240, 140, 40)),
            });
        }
        _uvCanvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = edges,
            Stroke = Brush(170, 220, 255),
            StrokeThickness = 1,
        });

        // UV points (skip unselected dots on very dense meshes).
        var showAll = obj.Vertices.Count <= 4000;
        for (var i = 0; i < obj.Vertices.Count; i++)
        {
            var selected = _uvSelection.Contains(i);
            if (!showAll && !selected) continue;
            var point = UvToScreen(obj.Uvs[i]);
            var dot = new Ellipse
            {
                Width = selected ? 8 : 5,
                Height = selected ? 8 : 5,
                Fill = selected ? Brush(255, 160, 40) : Brush(230, 230, 230),
                Stroke = Brush(20, 20, 20),
                StrokeThickness = 0.5,
            };
            Canvas.SetLeft(dot, point.X - dot.Width / 2);
            Canvas.SetTop(dot, point.Y - dot.Height / 2);
            _uvCanvas.Children.Add(dot);
        }

        if (_uvDrag == UvDrag.Box)
        {
            var box = new Rectangle
            {
                Width = Math.Abs(_uvDragCurrent.X - _uvDragStart.X),
                Height = Math.Abs(_uvDragCurrent.Y - _uvDragStart.Y),
                Stroke = Brush(255, 160, 40),
                StrokeThickness = 1,
                Fill = new SolidColorBrush(
                    Color.FromArgb(40, 255, 160, 40)),
            };
            Canvas.SetLeft(box,
                Math.Min(_uvDragStart.X, _uvDragCurrent.X));
            Canvas.SetTop(box,
                Math.Min(_uvDragStart.Y, _uvDragCurrent.Y));
            _uvCanvas.Children.Add(box);
        }

        if (_uvStatus != null && _uvDrag == UvDrag.None)
        {
            _uvStatus.Text =
                $"{obj.Name}: 頂点 {obj.Vertices.Count} / 面 {obj.Faces.Count}" +
                $" / UV選択 {_uvSelection.Count}" +
                "   左ドラッグ: UV移動 / 空きスペース: 範囲選択 / " +
                "ホイール: ズーム / 中・右ドラッグ: パン / Ctrl: 0.05スナップ";
        }
    }

    private void AddUvLine(Point a, Point b, Brush brush, double thickness)
    {
        _uvCanvas!.Children.Add(new Line
        {
            X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y,
            Stroke = brush,
            StrokeThickness = thickness,
        });
    }

    private int? PickUvPoint(Point point)
    {
        if (ActiveObject is not { } obj) return null;
        int? best = null;
        var bestDistance = 10.0;
        for (var i = 0; i < obj.Vertices.Count; i++)
        {
            var p = UvToScreen(obj.Uvs[i]);
            var distance = Math.Sqrt(
                (p.X - point.X) * (p.X - point.X) +
                (p.Y - point.Y) * (p.Y - point.Y));
            if (distance < bestDistance)
            {
                bestDistance = distance;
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
                _uvOffset = new Point(
                    _uvOffset.X + point.X - _uvDragStart.X,
                    _uvOffset.Y + point.Y - _uvDragStart.Y);
                _uvDragStart = point;
                DrawUvEditor();
                break;
            case UvDrag.Move:
                if (ActiveObject is not { } obj || obj.Locked) break;
                if (!_uvDragHistoryPushed)
                {
                    _history.Push(_scene);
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
                DrawUvEditor();
                break;
            case UvDrag.Box:
                DrawUvEditor();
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
                if (_uvDragMoved)
                {
                    _dirty = true;
                    RefreshAll();
                }
                break;
            case UvDrag.Box:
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
        DrawUvEditor();
        e.Handled = true;
    }

    private void OnUvKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        switch (e.Key)
        {
            case VirtualKey.F:
                _uvFitted = false;
                DrawUvEditor();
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

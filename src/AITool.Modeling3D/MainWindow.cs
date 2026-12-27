using System.Numerics;
using AITool.Modeling3D.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI;

namespace AITool.Modeling3D;

/// <summary>
/// Blender-like layout, Maya-style operation, Unity coordinates.
/// - Maya navigation: Alt+LMB orbit, Alt+MMB pan, Alt+RMB / wheel dolly
/// - Maya tools: Q select, W move, E rotate, R scale, F frame selected,
///   A frame all, F8/F9/F10/F11 object/vertex/edge/face, 4/5/6 shading
/// - Unity axes: X right (red), Y up (green), Z forward (blue), meters
/// </summary>
public sealed partial class MainWindow : Window
{
    private enum Tool
    {
        Select, // Q
        Move,   // W
        Rotate, // E
        Scale,  // R
    }

    private enum ShadingMode
    {
        Wireframe, // Maya: 4
        Solid,     // Maya: 5
        Material,  // Maya: 6
    }

    private SceneDocument _scene = new();
    private readonly History _history = new();
    private string? _filePath;
    private bool _dirty;

    private Tool _tool = Tool.Select;
    private ComponentMode _mode = ComponentMode.Object;
    private ShadingMode _shading = ShadingMode.Material;
    private Axis _axisConstraint = Axis.None;
    private bool _showGrid = true;
    private bool _backfaceCulling;

    private readonly HashSet<Guid> _selectedObjects = new();
    private Guid? _activeObjectId;
    private readonly HashSet<int> _selectedVertices = new();
    private readonly HashSet<(int A, int B)> _selectedEdges = new();
    private readonly HashSet<int> _selectedFaces = new();

    // Camera (orbit around _camTarget).
    private double _camYawDeg = 35;
    private double _camPitchDeg = 24;
    private double _camDistance = 8;
    private Vector3 _camTarget = new(0, 0.5f, 0);

    private Grid _root = null!;
    private Border _viewportBorder = null!;
    private Image _viewportImage = null!;
    private WriteableBitmap? _bitmap;
    private byte[] _pixels = Array.Empty<byte>();
    private float[] _depth = Array.Empty<float>();
    private int _renderWidth;
    private int _renderHeight;

    private ListView _outliner = null!;
    private TextBlock _statusText = null!;
    private TextBlock _statsText = null!;
    private TextBox _nameBox = null!;
    private readonly NumberBox[] _positionBoxes = new NumberBox[3];
    private readonly NumberBox[] _rotationBoxes = new NumberBox[3];
    private readonly NumberBox[] _scaleBoxes = new NumberBox[3];
    private Border _materialSwatch = null!;
    private ToggleSwitch _smoothToggle = null!;
    private ToggleSwitch _visibleToggle = null!;
    private readonly Dictionary<Tool, ToggleButton> _toolButtons = new();
    private readonly Dictionary<ComponentMode, ToggleButton> _modeButtons = new();
    private bool _refreshingPanel;

    private nint WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    private MeshObject? ActiveObject =>
        _activeObjectId is { } id ? _scene.Find(id) : null;

    private List<MeshObject> SelectedObjects =>
        _scene.Objects.Where(o => _selectedObjects.Contains(o.Id)).ToList();

    public MainWindow()
    {
        Title = "AITool 3DModeling";
        AppWindow.Resize(new SizeInt32(1440, 900));

        // Starter scene: a cube on a ground plane, like Blender's default.
        var cube = Primitives.Cube("Cube");
        cube.Position = new Vector3(0, 0.5f, 0);
        cube.Material = new MaterialDef { Name = "CubeMaterial", R = 0.8, G = 0.45, B = 0.2 };
        var ground = Primitives.Plane("Ground", size: 10f);
        ground.Material = new MaterialDef { Name = "GroundMaterial", R = 0.35, G = 0.38, B = 0.42 };
        _scene.Objects.Add(cube);
        _scene.Objects.Add(ground);
        _selectedObjects.Add(cube.Id);
        _activeObjectId = cube.Id;

        BuildLayout();
        RefreshAll();
        DispatcherQueue.TryEnqueue(() =>
        {
            RenderViewport();
            _root.Focus(FocusState.Programmatic);
        });
    }

    // ---------- layout ----------

    private static SolidColorBrush Brush(byte r, byte g, byte b) =>
        new(Color.FromArgb(255, r, g, b));

    private void BuildLayout()
    {
        _root = new Grid
        {
            RequestedTheme = ElementTheme.Dark,
            Background = Brush(43, 43, 43),
            IsTabStop = true,
        };
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition
            { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _root.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        _root.KeyDown += OnKeyDown;

        var menuBar = BuildMenuBar();
        Grid.SetRow(menuBar, 0);
        Grid.SetColumnSpan(menuBar, 3);
        _root.Children.Add(menuBar);

        var optionsBar = BuildOptionsBar();
        Grid.SetRow(optionsBar, 1);
        Grid.SetColumnSpan(optionsBar, 3);
        _root.Children.Add(optionsBar);

        var toolbar = BuildToolbar();
        Grid.SetRow(toolbar, 2);
        Grid.SetColumn(toolbar, 0);
        _root.Children.Add(toolbar);

        _viewportImage = new Image
        {
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        _viewportBorder = new Border
        {
            Background = Brush(64, 64, 64),
            Child = _viewportImage,
        };
        _viewportBorder.SizeChanged += (_, _) => RenderViewport();
        _viewportBorder.PointerPressed += OnViewportPointerPressed;
        _viewportBorder.PointerMoved += OnViewportPointerMoved;
        _viewportBorder.PointerReleased += OnViewportPointerReleased;
        _viewportBorder.PointerWheelChanged += OnViewportPointerWheel;
        Grid.SetRow(_viewportBorder, 2);
        Grid.SetColumn(_viewportBorder, 1);
        _root.Children.Add(_viewportBorder);

        var sidePanel = BuildSidePanel();
        Grid.SetRow(sidePanel, 2);
        Grid.SetColumn(sidePanel, 2);
        _root.Children.Add(sidePanel);

        _statusText = new TextBlock
        {
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var statusBar = new Border
        {
            Background = Brush(37, 37, 37),
            Child = _statusText,
        };
        Grid.SetRow(statusBar, 3);
        Grid.SetColumnSpan(statusBar, 3);
        _root.Children.Add(statusBar);

        Content = _root;
    }

    private StackPanel BuildOptionsBar()
    {
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Padding = new Thickness(8, 4, 8, 4),
            Background = Brush(51, 51, 51),
        };

        bar.Children.Add(new TextBlock
        {
            Text = "モード:",
            VerticalAlignment = VerticalAlignment.Center,
        });
        foreach (var (mode, label) in new[]
                 {
                     (ComponentMode.Object, "オブジェクト F8"),
                     (ComponentMode.Vertex, "頂点 F9"),
                     (ComponentMode.Edge, "エッジ F10"),
                     (ComponentMode.Face, "フェース F11"),
                 })
        {
            var button = new ToggleButton { Content = label, FontSize = 12 };
            var captured = mode;
            button.Click += (_, _) => SetComponentMode(captured);
            _modeButtons[mode] = button;
            bar.Children.Add(button);
        }

        bar.Children.Add(new TextBlock
        {
            Text = "表示:",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        });
        var shadingBox = new ComboBox { FontSize = 12, MinWidth = 130 };
        shadingBox.Items.Add("ワイヤーフレーム (4)");
        shadingBox.Items.Add("ソリッド (5)");
        shadingBox.Items.Add("マテリアル (6)");
        shadingBox.SelectedIndex = 2;
        shadingBox.SelectionChanged += (_, _) =>
        {
            _shading = (ShadingMode)Math.Max(0, shadingBox.SelectedIndex);
            RenderViewport();
            UpdateStatus();
        };
        bar.Children.Add(shadingBox);

        var gridToggle = new ToggleButton
        {
            Content = "グリッド",
            FontSize = 12,
            IsChecked = true,
        };
        gridToggle.Click += (_, _) =>
        {
            _showGrid = gridToggle.IsChecked == true;
            RenderViewport();
        };
        bar.Children.Add(gridToggle);

        var cullingToggle = new ToggleButton { Content = "背面カリング", FontSize = 12 };
        cullingToggle.Click += (_, _) =>
        {
            _backfaceCulling = cullingToggle.IsChecked == true;
            RenderViewport();
        };
        bar.Children.Add(cullingToggle);

        bar.Children.Add(new TextBlock
        {
            Text = "ビュー:",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        });
        foreach (var (label, yaw, pitch) in new[]
                 {
                     ("パース", 35.0, 24.0),
                     ("正面", 0.0, 0.0),
                     ("背面", 180.0, 0.0),
                     ("右側面", 90.0, 0.0),
                     ("左側面", -90.0, 0.0),
                     ("上面", 0.0, 89.0),
                 })
        {
            var button = new Button { Content = label, FontSize = 12 };
            var capturedYaw = yaw;
            var capturedPitch = pitch;
            button.Click += (_, _) =>
            {
                _camYawDeg = capturedYaw;
                _camPitchDeg = capturedPitch;
                RenderViewport();
            };
            bar.Children.Add(button);
        }
        return bar;
    }

    private StackPanel BuildToolbar()
    {
        var bar = new StackPanel
        {
            Spacing = 4,
            Padding = new Thickness(6),
            Background = Brush(51, 51, 51),
            Width = 104,
        };
        bar.Children.Add(new TextBlock { Text = "ツール", FontSize = 12 });
        foreach (var (tool, label) in new[]
                 {
                     (Tool.Select, "選択 Q"),
                     (Tool.Move, "移動 W"),
                     (Tool.Rotate, "回転 E"),
                     (Tool.Scale, "スケール R"),
                 })
        {
            var button = new ToggleButton
            {
                Content = label,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            var captured = tool;
            button.Click += (_, _) => SelectTool(captured);
            _toolButtons[tool] = button;
            bar.Children.Add(button);
        }

        bar.Children.Add(new TextBlock
        {
            Text = "作成",
            FontSize = 12,
            Margin = new Thickness(0, 10, 0, 0),
        });
        foreach (var (label, baseName, factory) in PrimitiveFactories())
        {
            var button = new Button
            {
                Content = label,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            var captured = factory;
            var capturedName = baseName;
            button.Click += (_, _) => AddPrimitive(capturedName, captured);
            bar.Children.Add(button);
        }

        bar.Children.Add(new TextBlock
        {
            Text = "軸制限: X / Y / Z\nスナップ: Ctrl\n視点: Alt+ドラッグ",
            FontSize = 11,
            Margin = new Thickness(0, 12, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        });
        return bar;
    }

    private static (string Label, string BaseName, Func<string, MeshObject> Factory)[]
        PrimitiveFactories() =>
        new (string, string, Func<string, MeshObject>)[]
        {
            ("立方体", "Cube", name => Primitives.Cube(name)),
            ("平面", "Plane", name => Primitives.Plane(name)),
            ("球", "Sphere", name => Primitives.Sphere(name)),
            ("円柱", "Cylinder", name => Primitives.Cylinder(name)),
            ("円錐", "Cone", name => Primitives.Cone(name)),
            ("トーラス", "Torus", name => Primitives.Torus(name)),
            ("カプセル", "Capsule", name => Primitives.Capsule(name)),
            ("ピラミッド", "Pyramid", name => Primitives.Pyramid(name)),
        };

    private ScrollViewer BuildSidePanel()
    {
        var panel = new StackPanel
        {
            Spacing = 6,
            Padding = new Thickness(10),
            Background = Brush(51, 51, 51),
        };

        panel.Children.Add(new TextBlock { Text = "アウトライナ", FontSize = 13 });
        _outliner = new ListView
        {
            Height = 180,
            SelectionMode = ListViewSelectionMode.Extended,
            Background = Brush(43, 43, 43),
        };
        _outliner.SelectionChanged += OnOutlinerSelectionChanged;
        panel.Children.Add(_outliner);

        panel.Children.Add(new TextBlock
        {
            Text = "プロパティ",
            FontSize = 13,
            Margin = new Thickness(0, 8, 0, 0),
        });
        _nameBox = new TextBox { Header = "名前", FontSize = 12 };
        _nameBox.LostFocus += (_, _) => RenameActiveObject();
        _nameBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) RenameActiveObject();
        };
        panel.Children.Add(_nameBox);

        panel.Children.Add(TransformRow("位置 (m)", _positionBoxes,
            () => ApplyTransformFromPanel()));
        panel.Children.Add(TransformRow("回転 (°)", _rotationBoxes,
            () => ApplyTransformFromPanel()));
        panel.Children.Add(TransformRow("スケール", _scaleBoxes,
            () => ApplyTransformFromPanel()));

        var materialRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 6, 0, 0),
        };
        materialRow.Children.Add(new TextBlock
        {
            Text = "マテリアル色:",
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
        });
        _materialSwatch = new Border
        {
            Width = 44,
            Height = 24,
            BorderBrush = Brush(120, 120, 120),
            BorderThickness = new Thickness(1),
        };
        _materialSwatch.PointerPressed += (_, _) => ShowMaterialColorPicker();
        materialRow.Children.Add(_materialSwatch);
        panel.Children.Add(materialRow);

        _smoothToggle = new ToggleSwitch
        {
            Header = "スムーズシェーディング",
            FontSize = 12,
        };
        _smoothToggle.Toggled += (_, _) =>
        {
            if (_refreshingPanel || ActiveObject is not { } obj) return;
            Execute(() => obj.SmoothShading = _smoothToggle.IsOn);
        };
        panel.Children.Add(_smoothToggle);

        _visibleToggle = new ToggleSwitch { Header = "表示", FontSize = 12 };
        _visibleToggle.Toggled += (_, _) =>
        {
            if (_refreshingPanel || ActiveObject is not { } obj) return;
            Execute(() => obj.Visible = _visibleToggle.IsOn);
        };
        panel.Children.Add(_visibleToggle);

        _statsText = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(_statsText);

        panel.Children.Add(new TextBlock
        {
            Text = "メッシュ編集",
            FontSize = 13,
            Margin = new Thickness(0, 8, 0, 0),
        });
        var ops = new Grid { ColumnSpacing = 4, RowSpacing = 4 };
        ops.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        ops.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        var opButtons = new (string Label, Action Action)[]
        {
            ("押し出し", () => _ = ExtrudeAsync()),
            ("インセット", () => _ = InsetAsync()),
            ("細分化", SubdivideActive),
            ("法線反転", FlipActive),
            ("三角化", TriangulateActive),
            ("頂点マージ", () => _ = MergeAsync()),
            ("ミラー X", () => MirrorActive(Axis.X)),
            ("ミラー Z", () => MirrorActive(Axis.Z)),
            ("分離", SeparateSelectedFaces),
            ("結合", CombineSelected),
            ("原点を中心へ", CenterOriginActive),
            ("複製 Ctrl+D", DuplicateSelected),
        };
        for (var i = 0; i < opButtons.Length; i++)
        {
            ops.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var (label, action) = opButtons[i];
            var button = new Button
            {
                Content = label,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var captured = action;
            button.Click += (_, _) => captured();
            Grid.SetRow(button, i / 2);
            Grid.SetColumn(button, i % 2);
            ops.Children.Add(button);
        }
        panel.Children.Add(ops);

        return new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
    }

    private Grid TransformRow(string header, NumberBox[] boxes, Action onChanged)
    {
        var grid = new Grid { ColumnSpacing = 4 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock { Text = header, FontSize = 12 };
        Grid.SetColumnSpan(label, 3);
        grid.Children.Add(label);
        var axisLabels = new[] { "X", "Y", "Z" };
        for (var i = 0; i < 3; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition
                { Width = new GridLength(1, GridUnitType.Star) });
            var box = new NumberBox
            {
                Header = axisLabels[i],
                FontSize = 12,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
                SmallChange = 0.1,
            };
            box.ValueChanged += (_, _) =>
            {
                if (!_refreshingPanel) onChanged();
            };
            boxes[i] = box;
            Grid.SetRow(box, 1);
            Grid.SetColumn(box, i);
            grid.Children.Add(box);
        }
        return grid;
    }

    // ---------- state / refresh ----------

    private void Execute(Action action)
    {
        _history.Push(_scene);
        action();
        _dirty = true;
        RefreshAll();
    }

    private void RefreshAll()
    {
        RefreshOutliner();
        RefreshProperties();
        UpdateToolButtons();
        RenderViewport();
        UpdateStatus();
        UpdateTitle();
    }

    private void UpdateTitle() =>
        Title = $"AITool 3DModeling - {_scene.Name}{(_dirty ? " *" : "")}";

    private void UpdateToolButtons()
    {
        foreach (var (tool, button) in _toolButtons)
            button.IsChecked = tool == _tool;
        foreach (var (mode, button) in _modeButtons)
            button.IsChecked = mode == _mode;
    }

    private void SelectTool(Tool tool)
    {
        _tool = tool;
        UpdateToolButtons();
        RenderViewport();
        UpdateStatus();
    }

    private void SetComponentMode(ComponentMode mode)
    {
        _mode = mode;
        if (mode != ComponentMode.Object && ActiveObject == null &&
            _scene.Objects.Count > 0)
        {
            _activeObjectId = _scene.Objects[0].Id;
            _selectedObjects.Clear();
            _selectedObjects.Add(_activeObjectId.Value);
        }
        ClearComponentSelection();
        RefreshAll();
    }

    private void ClearComponentSelection()
    {
        _selectedVertices.Clear();
        _selectedEdges.Clear();
        _selectedFaces.Clear();
    }

    private void SelectObject(Guid id, bool additive)
    {
        if (!additive) _selectedObjects.Clear();
        _selectedObjects.Add(id);
        _activeObjectId = id;
        ClearComponentSelection();
    }

    private void RefreshOutliner()
    {
        _refreshingPanel = true;
        try
        {
            _outliner.Items.Clear();
            foreach (var obj in _scene.Objects)
            {
                var item = new ListViewItem
                {
                    Content = $"{(obj.Visible ? "◉" : "○")} {obj.Name}" +
                              $"  ({obj.Vertices.Count}頂点 / {obj.Faces.Count}面)",
                    Tag = obj.Id,
                    FontSize = 12,
                };
                _outliner.Items.Add(item);
                if (_selectedObjects.Contains(obj.Id))
                    _outliner.SelectedItems.Add(item);
            }
        }
        finally
        {
            _refreshingPanel = false;
        }
    }

    private void OnOutlinerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingPanel) return;
        _selectedObjects.Clear();
        foreach (var item in _outliner.SelectedItems.OfType<ListViewItem>())
        {
            if (item.Tag is Guid id) _selectedObjects.Add(id);
        }
        _activeObjectId = _outliner.SelectedItem is ListViewItem { Tag: Guid active }
            ? active
            : _selectedObjects.FirstOrDefault();
        if (_selectedObjects.Count == 0) _activeObjectId = null;
        ClearComponentSelection();
        RefreshProperties();
        RenderViewport();
        UpdateStatus();
    }

    private void RefreshProperties()
    {
        _refreshingPanel = true;
        try
        {
            var obj = ActiveObject;
            _nameBox.Text = obj?.Name ?? "";
            _nameBox.IsEnabled = obj != null;
            SetBoxes(_positionBoxes, obj?.Position ?? Vector3.Zero);
            SetBoxes(_rotationBoxes, obj?.RotationDegrees ?? Vector3.Zero);
            SetBoxes(_scaleBoxes, obj?.Scale ?? Vector3.One);
            foreach (var box in _positionBoxes.Concat(_rotationBoxes).Concat(_scaleBoxes))
                box.IsEnabled = obj != null;
            _materialSwatch.Background = obj == null
                ? Brush(80, 80, 80)
                : new SolidColorBrush(Color.FromArgb(255,
                    (byte)(Math.Clamp(obj.Material.R, 0, 1) * 255),
                    (byte)(Math.Clamp(obj.Material.G, 0, 1) * 255),
                    (byte)(Math.Clamp(obj.Material.B, 0, 1) * 255)));
            _smoothToggle.IsOn = obj?.SmoothShading ?? false;
            _visibleToggle.IsOn = obj?.Visible ?? false;
            _smoothToggle.IsEnabled = obj != null;
            _visibleToggle.IsEnabled = obj != null;
            var totalVertices = _scene.Objects.Sum(o => o.Vertices.Count);
            var totalTriangles = _scene.Objects.Sum(o => o.TriangleCount);
            _statsText.Text =
                $"オブジェクト: {_scene.Objects.Count} / 頂点: {totalVertices} / " +
                $"三角形: {totalTriangles}\n座標系: Unity (Y-up 左手系, m)";
        }
        finally
        {
            _refreshingPanel = false;
        }
    }

    private static void SetBoxes(NumberBox[] boxes, Vector3 value)
    {
        boxes[0].Value = value.X;
        boxes[1].Value = value.Y;
        boxes[2].Value = value.Z;
    }

    private static Vector3 ReadBoxes(NumberBox[] boxes, Vector3 fallback) => new(
        float.IsNaN((float)boxes[0].Value) ? fallback.X : (float)boxes[0].Value,
        float.IsNaN((float)boxes[1].Value) ? fallback.Y : (float)boxes[1].Value,
        float.IsNaN((float)boxes[2].Value) ? fallback.Z : (float)boxes[2].Value);

    private void ApplyTransformFromPanel()
    {
        if (ActiveObject is not { } obj) return;
        // Panel edits are continuous; record one history entry per edit burst
        // is overkill here, so apply directly and mark dirty.
        obj.Position = ReadBoxes(_positionBoxes, obj.Position);
        obj.RotationDegrees = ReadBoxes(_rotationBoxes, obj.RotationDegrees);
        obj.Scale = ReadBoxes(_scaleBoxes, obj.Scale);
        _dirty = true;
        RenderViewport();
        UpdateTitle();
    }

    private void RenameActiveObject()
    {
        if (_refreshingPanel || ActiveObject is not { } obj) return;
        var name = _nameBox.Text.Trim();
        if (name.Length == 0 || name == obj.Name) return;
        Execute(() => obj.Name = _scene.UniqueName(name));
    }

    private void ShowMaterialColorPicker()
    {
        if (ActiveObject is not { } obj) return;
        var picker = new ColorPicker
        {
            Color = Color.FromArgb(255,
                (byte)(Math.Clamp(obj.Material.R, 0, 1) * 255),
                (byte)(Math.Clamp(obj.Material.G, 0, 1) * 255),
                (byte)(Math.Clamp(obj.Material.B, 0, 1) * 255)),
            IsAlphaEnabled = false,
        };
        var flyout = new Flyout { Content = picker };
        picker.ColorChanged += (_, args) =>
        {
            obj.Material.R = args.NewColor.R / 255.0;
            obj.Material.G = args.NewColor.G / 255.0;
            obj.Material.B = args.NewColor.B / 255.0;
            _dirty = true;
            RefreshProperties();
            RenderViewport();
            UpdateTitle();
        };
        flyout.ShowAt(_materialSwatch);
    }

    private void UpdateStatus(string? message = null)
    {
        if (_statusText == null) return;
        var modeLabel = _mode switch
        {
            ComponentMode.Object => "オブジェクト",
            ComponentMode.Vertex => $"頂点 ({_selectedVertices.Count}選択)",
            ComponentMode.Edge => $"エッジ ({_selectedEdges.Count}選択)",
            _ => $"フェース ({_selectedFaces.Count}選択)",
        };
        var toolLabel = _tool switch
        {
            Tool.Select => "選択 Q",
            Tool.Move => "移動 W",
            Tool.Rotate => "回転 E",
            _ => "スケール R",
        };
        var axisLabel = _axisConstraint == Axis.None
            ? ""
            : $" / 軸制限: {_axisConstraint}";
        _statusText.Text = message ??
            $"{modeLabel} / {toolLabel}{axisLabel} / 選択: {_selectedObjects.Count}オブジェクト" +
            " | Alt+LMB:回転 Alt+MMB:パン Alt+RMB/ホイール:ズーム F:選択にフォーカス";
    }
}

using System.Numerics;
using AITool.Modeling3D.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI;

namespace AITool.Modeling3D;

/// <summary>
/// Blender-like layout, Maya-style operation, Unity coordinates.
/// - Maya navigation: Alt+LMB orbit, Alt+MMB pan, Alt+RMB / wheel dolly
/// - Maya tools: Q select, W move, E rotate, R scale, F frame selected,
///   A frame all, F8/F9/F10/F11 object/vertex/edge/face, 4/5/6 shading,
///   Space toggles QuadView / the view under the mouse cursor
/// - Rendering: Direct3D 11 GPU (SwapChainPanel per pane)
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
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly History _history = new();
    private string? _filePath;
    private bool _dirty;
    private bool _closeConfirmed;

    private Tool _tool = Tool.Select;
    private ComponentMode _mode = ComponentMode.Object;
    private ShadingMode _shading = ShadingMode.Material;
    private ComboBox? _shadingBox;

    /// <summary>Sets shading and keeps the 表示 combo in sync.</summary>
    private void SetShading(ShadingMode mode)
    {
        _shading = mode;
        if (_shadingBox != null && _shadingBox.SelectedIndex != (int)mode)
            _shadingBox.SelectedIndex = (int)mode;
        RenderViewport();
        UpdateStatus();
    }
    private Axis _axisConstraint = Axis.None;
    private bool _snapEnabled;
    private float _snapMove = 0.25f;
    private float _bevelWidth = 0.05f;
    private int _bevelSegments = 2;
    private float _bevelProfile = 0.5f;
    private float _snapRotate = 15f;
    private float _snapScale = 0.1f;
    private bool _pivotWorldOrigin;
    private float _gizmoScale = 1f;
    private bool _extrudeDragMode;
    private SceneDocument? _extrudeSnapshot;
    private HashSet<int> _extrudeFacesBefore = new();
    private int _extrudeStartVertexCount;
    private HashSet<(int A, int B)> _extrudeEdgesBefore = new();
    private bool _extrudeEdgesMode;
    private bool _edgeLoopMode;
    private (int A, int B)? _edgeLoopEdge;
    private float _edgeLoopFraction = 0.5f;
    private bool _edgeOffsetMode;
    private readonly List<(int A, int B)> _edgeOffsetEdges = new();
    private float _edgeOffsetAmount = 0.2f;
    private bool _bevelMode;
    private bool _insetMode;
    private readonly List<int> _insetFaces = new();
    private float _insetThickness;
    private float _insetDepth;
    private bool _insetIndividual;
    private bool _insetOutset;
    private bool _insetBoundary = true;
    private Point _insetStartPoint;
    private bool _knifeMode;
    private readonly List<Vector3> _knifePoints = new();
    private Vector3? _knifeHover;
    private readonly List<(int A, int B)> _bevelEdges = new();
    private float _bevelDragWidth = 0.05f;
    private TextBlock? _toolSettingsLabel;
    private StackPanel? _transformSettingsPanel;
    private StackPanel? _bevelSettingsPanel;
    private StackPanel? _insetSettingsPanel;
    private NumberBox? _insetThicknessBox;
    private NumberBox? _insetDepthBox;
    private ToggleButton? _insetIndividualButton;
    private ToggleButton? _insetOutsetButton;
    private ToggleButton? _insetBoundaryButton;
    private bool _syncingInsetSettings;
    private readonly Dictionary<Axis, ToggleButton> _axisButtons = new();
    private bool _showGrid = true;
    private bool _backfaceCulling;

    private readonly HashSet<Guid> _selectedObjects = new();
    private Guid? _activeObjectId;
    private readonly HashSet<int> _selectedVertices = new();
    private readonly HashSet<(int A, int B)> _selectedEdges = new();
    private readonly HashSet<int> _selectedFaces = new();

    // Perspective camera (orbit around _camTarget).
    private double _camYawDeg = 35;
    private double _camPitchDeg = 24;
    private double _camDistance = 8;
    private Vector3 _camTarget = new(0, 0.5f, 0);

    // QuadView state (Maya: Space toggles quad / single view).
    private bool _quadView;
    private ViewKind _activeView = ViewKind.Perspective;
    private ViewKind _hoverView = ViewKind.Perspective;
    private readonly Dictionary<ViewKind, OrthoState> _orthoStates = new()
    {
        [ViewKind.Top] = new OrthoState(),
        [ViewKind.Front] = new OrthoState(),
        [ViewKind.Side] = new OrthoState(),
    };

    private readonly GpuRenderer _gpu = new();
    private Grid _root = null!;
    private Grid _viewportGrid = null!;
    private readonly Dictionary<ViewKind, ViewPane> _panes = new();

    private ListView _outliner = null!;
    private string? _outlinerStructureSignature;
    private string _outlinerFilter = "";
    private int _outlinerVisibleRows;
    private readonly HashSet<string> _outlinerCollapsed = new();
    private string? _historySignature;
    private TextBlock _statusText = null!;
    private TextBlock _statsText = null!;
    private TextBlock _propertiesHeader = null!;
    private StackPanel _objectPropsPanel = null!;
    private StackPanel _componentPropsPanel = null!;
    private TextBlock _componentInfoText = null!;
    private readonly NumberBox[] _localPositionBoxes = new NumberBox[3];
    private readonly NumberBox[] _worldCenterBoxes = new NumberBox[3];
    private readonly NumberBox[] _localCenterBoxes = new NumberBox[3];
    private TextBlock _polygonCountText = null!;
    private TextBox _nameBox = null!;
    private readonly NumberBox[] _positionBoxes = new NumberBox[3];
    private readonly NumberBox[] _rotationBoxes = new NumberBox[3];
    private readonly NumberBox[] _scaleBoxes = new NumberBox[3];
    private Border _materialSwatch = null!;
    private ToggleSwitch _smoothToggle = null!;
    private StackPanel _modifierStack = null!;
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
        _history.Capacity = _settings.HistoryCapacity;
        // Mica for the long-lived main window (ui-ux-pro-max WinUI
        // guidance); custom title bar so it flows into the chrome.
        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption =
            Microsoft.UI.Windowing.TitleBarHeightOption.Tall;
        AppWindow.Resize(new SizeInt32(1440, 900));
        AppWindow.Closing += OnAppWindowClosing;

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

    // Theme-following chrome: actions re-run on ActualThemeChanged so
    // panel/card colors track the system light/dark setting live.
    private readonly List<Action<bool>> _themedActions = new();

    private void Themed(Action<bool> apply)
    {
        _themedActions.Add(apply);
        apply(_root?.ActualTheme == ElementTheme.Dark);
    }

    private void ApplyTheme()
    {
        var isDark = _root.ActualTheme == ElementTheme.Dark;
        foreach (var apply in _themedActions) apply(isDark);
    }

    private static TextBlock SectionHeader(string text) => new()
    {
        Text = text,
        FontSize = 13,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
    };

    private Grid BuildTitleBar()
    {
        var bar = new Grid
        {
            Height = 48,
            Padding = new Thickness(12, 0, 0, 0),
        };
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var icon = MenuIcon(Icons.ModeObject);
        icon.Width = 18;
        icon.Height = 18;
        icon.Foreground = FluentTheme.Accent;
        content.Children.Add(icon);
        content.Children.Add(new TextBlock
        {
            Text = "AITool 3DModeling",
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(new TextBlock
        {
            Text = "v" + typeof(MainWindow).Assembly.GetName().Version?
                .ToString(3),
            FontSize = 11,
            FontFamily = FluentTheme.NumericFont,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.65,
        });
        bar.ColumnDefinitions.Add(new ColumnDefinition
            { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(content, 0);
        bar.Children.Add(content);

        // Menu bar items live inside the title bar, right of the
        // app name (no separate menu row).
        var menuBar = BuildMenuBar();
        menuBar.VerticalAlignment = VerticalAlignment.Center;
        menuBar.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(menuBar, 1);
        bar.Children.Add(menuBar);
        return bar;
    }

    private void BuildLayout()
    {
        _root = new Grid
        {
            // Follow the system light/dark theme; Mica shows through.
            RequestedTheme = ElementTheme.Default,
            IsTabStop = true,
        };
        _root.ActualThemeChanged += (_, _) => ApplyTheme();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition
            { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        _root.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        _root.KeyDown += OnKeyDown;

        var titleBar = BuildTitleBar();
        Grid.SetRow(titleBar, 0);
        Grid.SetColumnSpan(titleBar, 3);
        _root.Children.Add(titleBar);
        SetTitleBar(titleBar);

        var optionsBar = BuildOptionsBar();
        Grid.SetRow(optionsBar, 1);
        Grid.SetColumnSpan(optionsBar, 3);
        _root.Children.Add(optionsBar);

        var outlinerPanel = BuildOutlinerPanel();
        Grid.SetRow(outlinerPanel, 2);
        Grid.SetColumn(outlinerPanel, 0);
        _root.Children.Add(outlinerPanel);

        _viewportGrid = BuildViewportGrid();
        var viewportHost = new Grid();
        viewportHost.Children.Add(_viewportGrid);
        // Tools float over the left side of the viewport (Blender T-panel style).
        viewportHost.Children.Add(BuildToolbar());
        viewportHost.Children.Add(BuildToolSettings());
        viewportHost.Children.Add(BuildViewportMenus());
        _polygonCountText = new TextBlock
        {
            FontSize = 12,
            FontFamily = FluentTheme.NumericFont,
            Foreground = new SolidColorBrush(Colors.White),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        viewportHost.Children.Add(new Border
        {
            Background = new SolidColorBrush(
                Windows.UI.Color.FromArgb(140, 30, 30, 30)),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(8, 0, 8, 0),
            Height = 26,
            Margin = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Child = _polygonCountText,
        });
        Grid.SetRow(viewportHost, 2);
        Grid.SetColumn(viewportHost, 1);
        _root.Children.Add(viewportHost);

        var sidePanel = BuildSidePanel();
        Grid.SetRow(sidePanel, 2);
        Grid.SetColumn(sidePanel, 2);
        _root.Children.Add(sidePanel);

        _statusText = new TextBlock
        {
            FontSize = 12,
            FontFamily = FluentTheme.NumericFont,
            Padding = new Thickness(10, 4, 10, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var statusBar = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = _statusText,
        };
        Themed(dark =>
        {
            statusBar.Background = FluentTheme.PanelBackground(dark);
            statusBar.BorderBrush = FluentTheme.CardStroke(dark);
        });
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
        };
        Themed(dark => bar.Background = FluentTheme.PanelBackground(dark));

        bar.Children.Add(BuildToolButtons());
        bar.Children.Add(new TextBlock
        {
            Text = "モード:",
            VerticalAlignment = VerticalAlignment.Center,
        });
        foreach (var (mode, label, shortcut, icon) in new[]
                 {
                     (ComponentMode.Object, "オブジェクト", "F8", Icons.ModeObject),
                     (ComponentMode.Vertex, "頂点", "F9", Icons.ModeVertex),
                     (ComponentMode.Edge, "エッジ", "F10", Icons.ModeEdge),
                     (ComponentMode.Face, "フェース", "F11", Icons.ModeFace),
                 })
        {
            var button = new ToggleButton
            {
                Content = MenuIcon(icon),
                Padding = new Thickness(7, 5, 7, 5),
            };
            ToolTipService.SetToolTip(button, $"{label} ({shortcut})");
            Microsoft.UI.Xaml.Automation.AutomationProperties
                .SetName(button, $"{label} ({shortcut})");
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
        _shadingBox = new ComboBox { FontSize = 12, MinWidth = 130 };
        _shadingBox.Items.Add("ワイヤーフレーム (4)");
        _shadingBox.Items.Add("ソリッド (5)");
        _shadingBox.Items.Add("マテリアル (6)");
        _shadingBox.SelectedIndex = (int)_shading;
        _shadingBox.SelectionChanged += (_, _) =>
        {
            var mode = (ShadingMode)Math.Max(0, _shadingBox.SelectedIndex);
            if (mode != _shading) SetShading(mode);
        };
        bar.Children.Add(_shadingBox);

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

        return bar;
    }

    // Small filled-shape icons (16x16 path data) for the tool menu and
    // the mesh-edit menu/panel.
    private static PathIcon MenuIcon(string pathData) => new()
    {
        Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper
            .ConvertValue(typeof(Geometry), pathData),
        Width = 14,
        Height = 14,
    };

    private static StackPanel IconLabel(string pathData, string label)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
        };
        panel.Children.Add(MenuIcon(pathData));
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return panel;
    }

    private static class Icons
    {
        // Tools
        public const string Select =
            "M3,1 L13,8 L8,9 L10.5,14 L8,15 L5.5,10 L3,13 Z";
        public const string Move =
            "M8,0 L10.5,3 L9,3 L9,7 L13,7 L13,5.5 L16,8 L13,10.5 L13,9 " +
            "L9,9 L9,13 L10.5,13 L8,16 L5.5,13 L7,13 L7,9 L3,9 L3,10.5 " +
            "L0,8 L3,5.5 L3,7 L7,7 L7,3 L5.5,3 Z";
        public const string Rotate =
            "M8,1 A7,7 0 1 1 1,8 L3.2,8 A4.8,4.8 0 1 0 8,3.2 Z " +
            "M7.5,0 L12,2.5 L7,5 Z";
        public const string Scale =
            "M1,15 L1,8 L3,8 L3,13 L8,13 L8,15 Z " +
            "M15,1 L15,8 L13,8 L13,3 L8,3 L8,1 Z";

        // Component modes
        public const string ModeObject =
            "F0 M8,1 L14,4.5 L14,11.5 L8,15 L2,11.5 L2,4.5 Z " +
            "M8,3.2 L4,5.5 L8,7.8 L12,5.5 Z " +
            "M3.6,7 L7.2,9 L7.2,13 L3.6,11 Z " +
            "M12.4,7 L8.8,9 L8.8,13 L12.4,11 Z";
        public const string ModeVertex =
            "M8,5.5 A2.5,2.5 0 1 1 8,10.5 A2.5,2.5 0 1 1 8,5.5 Z " +
            "M1,1 A1.6,1.6 0 1 1 1,4.2 A1.6,1.6 0 1 1 1,1 Z " +
            "M15,1 A1.6,1.6 0 1 1 15,4.2 A1.6,1.6 0 1 1 15,1 Z " +
            "M1,11.8 A1.6,1.6 0 1 1 1,15 A1.6,1.6 0 1 1 1,11.8 Z " +
            "M15,11.8 A1.6,1.6 0 1 1 15,15 A1.6,1.6 0 1 1 15,11.8 Z " +
            "M2.4,3.4 L6,6.4 L5.2,7.4 L1.6,4.4 Z " +
            "M13.6,3.4 L10,6.4 L10.8,7.4 L14.4,4.4 Z " +
            "M2.4,12.6 L6,9.6 L5.2,8.6 L1.6,11.6 Z " +
            "M13.6,12.6 L10,9.6 L10.8,8.6 L14.4,11.6 Z";
        public const string ModeEdge =
            "M3,11 A2.4,2.4 0 1 1 3,15.8 A2.4,2.4 0 1 1 3,11 Z " +
            "M13,0.2 A2.4,2.4 0 1 1 13,5 A2.4,2.4 0 1 1 13,0.2 Z " +
            "M4.6,11.8 L11.4,5 L12.6,6.2 L5.8,13 Z";
        public const string ModeFace =
            "M3,2 L13,2 L15,13 L1,13 Z " +
            "M3,2 A1.7,1.7 0 1 1 3,5.4 A1.7,1.7 0 1 1 3,2 Z " +
            "M13,2 A1.7,1.7 0 1 1 13,5.4 A1.7,1.7 0 1 1 13,2 Z " +
            "M1,11.3 A1.7,1.7 0 1 1 1,14.7 A1.7,1.7 0 1 1 1,11.3 Z " +
            "M15,11.3 A1.7,1.7 0 1 1 15,14.7 A1.7,1.7 0 1 1 15,11.3 Z";

        // Mesh edit
        public const string Extrude =
            "M3,10 L13,10 L13,15 L3,15 Z " +
            "M8,0 L12,4.5 L9.5,4.5 L9.5,9 L6.5,9 L6.5,4.5 L4,4.5 Z";
        public const string Inset =
            "F0 M1,1 L15,1 L15,15 L1,15 Z M3,3 L3,13 L13,13 L13,3 Z " +
            "M5.5,5.5 L10.5,5.5 L10.5,10.5 L5.5,10.5 Z";
        public const string EdgeLoop =
            "F0 M1,1 L15,1 L15,15 L1,15 Z M3,3 L3,13 L13,13 L13,3 Z " +
            "M7,1 L9,1 L9,15 L7,15 Z";
        public const string Knife =
            "F0 M3,13 L11,3 L13,3 L13,5 L6,12 L4,14 Z " +
            "M11,3 L13,5 L12,6 L10,4 Z";
        public const string Bevel =
            "F0 M2,14 L2,6 L6,2 L14,2 L14,14 Z " +
            "M5,14 L5,8 L8,5 L14,5 L14,8 L9.5,8 L8,9.5 L8,14 Z";
        public const string EdgeOffset =
            "F0 M1,1 L15,1 L15,15 L1,15 Z M3,3 L3,13 L13,13 L13,3 Z " +
            "M4.5,1 L6,1 L6,15 L4.5,15 Z M10,1 L11.5,1 L11.5,15 L10,15 Z";
        public const string Connect =
            "M4,1 A2.5,2.5 0 1 1 4,6 A2.5,2.5 0 1 1 4,1 Z " +
            "M12,10 A2.5,2.5 0 1 1 12,15 A2.5,2.5 0 1 1 12,10 Z " +
            "M5,5 L11,11 L9.8,12.2 L3.8,6.2 Z";
        public const string MakeFace =
            "F0 M2,2 L14,2 L14,14 L2,14 Z M2,2 L14,14 L14,2 Z";
        public const string Subdivide =
            "F0 M1,1 L15,1 L15,15 L1,15 Z M3,3 L3,13 L13,13 L13,3 Z " +
            "M7,1 L9,1 L9,15 L7,15 Z M1,7 L15,7 L15,9 L1,9 Z";
        public const string Flip =
            "M8,1 L14,7 L2,7 Z M8,15 L2,9 L14,9 Z";
        public const string Triangulate =
            "F0 M1,1 L15,1 L15,15 L1,15 Z M3,3 L3,13 L13,13 L13,3 Z " +
            "M3,13 L13,3 L14.4,4.4 L4.4,14.4 Z";
        public const string Merge =
            "M3,1 A2.2,2.2 0 1 1 3,5.4 A2.2,2.2 0 1 1 3,1 Z " +
            "M13,1 A2.2,2.2 0 1 1 13,5.4 A2.2,2.2 0 1 1 13,1 Z " +
            "M8,10.6 A2.7,2.7 0 1 1 8,16 A2.7,2.7 0 1 1 8,10.6 Z " +
            "M4,6 L7,11 L5.8,11.8 L2.8,6.8 Z M12,6 L9,11 L10.2,11.8 " +
            "L13.2,6.8 Z";
        public const string MirrorX =
            "M6,3 L1,8 L6,13 Z M10,3 L15,8 L10,13 Z " +
            "M7.4,1 L8.6,1 L8.6,15 L7.4,15 Z";
        public const string MirrorZ =
            "M3,6 L8,1 L13,6 Z M3,10 L8,15 L13,10 Z " +
            "M1,7.4 L15,7.4 L15,8.6 L1,8.6 Z";
        public const string Separate =
            "M1,4 L6,4 L6,12 L1,12 Z M10,4 L15,4 L15,12 L10,12 Z " +
            "M0,1 L3,0 L3,3 Z M16,1 L13,0 L13,3 Z";
        public const string Combine =
            "F0 M1,5 L10,5 L10,14 L1,14 Z M3,7 L3,12 L8,12 L8,7 Z " +
            "M6,2 L15,2 L15,11 L6,11 Z";
        public const string CenterOrigin =
            "F0 M8,2 A6,6 0 1 1 8,14 A6,6 0 1 1 8,2 Z " +
            "M8,4 A4,4 0 1 0 8,12 A4,4 0 1 0 8,4 Z " +
            "M7.3,0 L8.7,0 L8.7,16 L7.3,16 Z M0,7.3 L16,7.3 L16,8.7 " +
            "L0,8.7 Z";
        // Primitives
        public const string Cube = ModeObject;
        public const string Plane =
            "M8,2 L15,6 L8,10 L1,6 Z M8,10 L15,6 L15,8.5 L8,12.5 L1,8.5 L1,6 Z";
        public const string Sphere =
            "F0 M8,1 A7,7 0 1 1 8,15 A7,7 0 1 1 8,1 Z " +
            "M8,3 A5,5 0 1 0 8,13 A5,5 0 1 0 8,3 Z " +
            "M1.5,7 L14.5,7 L14.5,9 L1.5,9 Z";
        public const string Cylinder =
            "F0 M3,3 A5,2 0 1 1 13,3 A5,2 0 1 1 3,3 Z " +
            "M3,3 L3,13 A5,2 0 0 0 13,13 L13,3 L11.5,3 L11.5,12 " +
            "A3.5,1.3 0 0 1 4.5,12 L4.5,3 Z";
        public const string Cone =
            "M8,1 L13.5,12.5 A5.5,2 0 0 1 2.5,12.5 Z " +
            "M8,1 L10.5,12.8 A3,1.2 0 0 1 5.5,12.8 Z";
        public const string Torus =
            "F0 M8,1.5 A6.5,6.5 0 1 1 8,14.5 A6.5,6.5 0 1 1 8,1.5 Z " +
            "M8,5.5 A2.5,2.5 0 1 0 8,10.5 A2.5,2.5 0 1 0 8,5.5 Z";
        public const string Capsule =
            "F0 M5.5,1 L10.5,1 A4.5,4.5 0 0 1 15,5.5 L15,10.5 " +
            "A4.5,4.5 0 0 1 10.5,15 L5.5,15 A4.5,4.5 0 0 1 1,10.5 " +
            "L1,5.5 A4.5,4.5 0 0 1 5.5,1 Z " +
            "M5.5,3 L5.5,13 L10.5,13 L10.5,3 Z";
        public const string Pyramid =
            "M8,1 L15,13 L1,13 Z M8,1 L11,13 L5,13 Z";
        public const string Folder =
            "M1,3 L6,3 L8,5 L15,5 L15,13 L1,13 Z " +
            "M1,7 L15,7 L13.5,13 L2.5,13 Z";
        public const string Duplicate =
            "F0 M5,1 L15,1 L15,11 L5,11 Z M7,3 L7,9 L13,9 L13,3 Z " +
            "M1,5 L11,5 L11,15 L1,15 Z";
    }

    // Tool menu (select/move/rotate/scale) in the top options bar,
    // left of the component-mode controls.
    private StackPanel BuildToolButtons()
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        panel.Children.Add(new TextBlock
        {
            Text = "ツール:",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        });
        foreach (var (tool, label, shortcut, icon) in new[]
                 {
                     (Tool.Select, "選択", "Q", Icons.Select),
                     (Tool.Move, "移動", "W", Icons.Move),
                     (Tool.Rotate, "回転", "E", Icons.Rotate),
                     (Tool.Scale, "スケール", "R", Icons.Scale),
                 })
        {
            var button = new ToggleButton
            {
                Content = MenuIcon(icon),
                Padding = new Thickness(7, 5, 7, 5),
            };
            ToolTipService.SetToolTip(button, $"{label} ({shortcut})");
            Microsoft.UI.Xaml.Automation.AutomationProperties
                .SetName(button, $"{label} ({shortcut})");
            var captured = tool;
            button.Click += (_, _) => SelectTool(captured);
            _toolButtons[tool] = button;
            panel.Children.Add(button);
        }
        return panel;
    }

    /// <summary>
    /// Adds a title header with a collapse/expand chevron to a
    /// floating viewport panel. Collapsed, only the chevron strip
    /// remains at the viewport edge.
    /// </summary>
    private bool _toolSettingsCollapsed;

    private static void MakeCollapsible(StackPanel panel, string title,
        bool leftSide, Action<bool>? onToggle = null,
        FrameworkElement? headerContent = null)
    {
        var expandedWidth = panel.Width;
        FrameworkElement titleText = headerContent ?? new TextBlock
        {
            Text = title,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var toggle = new Button
        {
            Content = leftSide ? "◀" : "▶",
            FontSize = 11,
            Width = 24,
            Height = 24,
            MinWidth = 0,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(toggle, "パネルを畳む / 展開");
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition
            { Width = GridLength.Auto });
        Grid.SetColumn(titleText, 0);
        Grid.SetColumn(toggle, 1);
        header.Children.Add(titleText);
        header.Children.Add(toggle);
        panel.Children.Insert(0, header);

        var collapsed = false;
        toggle.Click += (_, _) =>
        {
            collapsed = !collapsed;
            foreach (var child in panel.Children)
            {
                if (!ReferenceEquals(child, header))
                    child.Visibility = collapsed
                        ? Visibility.Collapsed : Visibility.Visible;
            }
            titleText.Visibility = collapsed
                ? Visibility.Collapsed : Visibility.Visible;
            panel.Width = collapsed ? 36 : expandedWidth;
            toggle.Content = collapsed
                ? (leftSide ? "▶" : "◀")
                : (leftSide ? "◀" : "▶");
            onToggle?.Invoke(collapsed);
        };
    }

    // Left viewport panel with switchable pages matching the top
    // viewport menus: 作成 (primitives) / メッシュ編集 (operations).
    private readonly Dictionary<string, StackPanel> _leftPages = new();
    private DropDownButton? _leftPageButton;
    private string _leftPanelPage = "メッシュ編集";
    private bool _leftPanelCollapsed;

    private void SyncLeftPanel()
    {
        foreach (var (name, page) in _leftPages)
            page.Visibility = !_leftPanelCollapsed && name == _leftPanelPage
                ? Visibility.Visible : Visibility.Collapsed;
        if (_leftPageButton != null)
            _leftPageButton.Content = _leftPanelPage;
    }

    private Border BuildToolbar()
    {
        var bar = new StackPanel
        {
            Spacing = 4,
            Padding = new Thickness(6),
            Width = 140,
        };

        // 作成 page: same primitives as the top viewport create menu.
        var createPage = new StackPanel { Spacing = 4 };
        foreach (var (label, baseName, factory, icon) in PrimitiveFactories())
        {
            var button = new Button
            {
                Content = IconLabel(icon, label),
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            var captured = factory;
            var capturedName = baseName;
            button.Click += (_, _) => AddPrimitive(capturedName, captured);
            createPage.Children.Add(button);
        }
        _leftPages["作成"] = createPage;
        bar.Children.Add(createPage);

        // メッシュ編集 page: same operations as the top viewport menu.
        var meshPage = new StackPanel { Spacing = 4 };
        foreach (var (label, action, icon) in MeshEditOperations())
        {
            var button = new Button
            {
                Content = IconLabel(icon, label),
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            var captured = action;
            var capturedLabel = label;
            button.Click += (_, _) =>
            {
                _nextHistoryLabel = "@:" + capturedLabel;
                captured();
                _nextHistoryLabel = null;
            };
            meshPage.Children.Add(button);
        }
        _leftPages["メッシュ編集"] = meshPage;
        bar.Children.Add(meshPage);

        // オブジェクト page: same operations as the top object menu.
        var objectPage = new StackPanel { Spacing = 4 };
        foreach (var (label, action, icon) in ObjectOperations())
        {
            var button = new Button
            {
                Content = IconLabel(icon, label),
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            var captured = action;
            var capturedLabel = label;
            button.Click += (_, _) =>
            {
                _nextHistoryLabel = "@:" + capturedLabel;
                captured();
                _nextHistoryLabel = null;
            };
            objectPage.Children.Add(button);
        }
        foreach (var (section, operations) in new[]
                 {
                     ("頂点", VertexOperations()),
                     ("面", FaceOperations()),
                 })
        {
            objectPage.Children.Add(new TextBlock
            {
                Text = section,
                FontSize = 12,
                Margin = new Thickness(0, 8, 0, 0),
                Foreground = new SolidColorBrush(Colors.Orange),
            });
            foreach (var (label, action, icon) in operations)
            {
                var button = new Button
                {
                    Content = IconLabel(icon, label),
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                };
                var captured = action;
                var capturedLabel = label;
                button.Click += (_, _) =>
                {
                    _nextHistoryLabel = "@:" + capturedLabel;
                    captured();
                    _nextHistoryLabel = null;
                };
                objectPage.Children.Add(button);
            }
        }
        _leftPages["オブジェクト"] = objectPage;
        bar.Children.Add(objectPage);

        bar.Children.Add(new TextBlock
        {
            Text = "軸制限: X / Y / Z\nスナップ: Ctrl\n視点: Alt+ドラッグ",
            FontSize = 11,
            Margin = new Thickness(0, 12, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        });
        // Header shows the current page name like the old title,
        // as a pull-down to switch pages.
        _leftPageButton = new DropDownButton
        {
            Content = "メッシュ編集",
            FontSize = 12,
            MinWidth = 0,
            Padding = new Thickness(4, 2, 4, 2),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var pageFlyout = new MenuFlyout();
        foreach (var label in new[] { "作成", "メッシュ編集", "オブジェクト" })
        {
            var item = new MenuFlyoutItem { Text = label, FontSize = 12 };
            var captured = label;
            item.Click += (_, _) =>
            {
                _leftPanelPage = captured;
                SyncLeftPanel();
            };
            pageFlyout.Items.Add(item);
        }
        _leftPageButton.Flyout = pageFlyout;
        MakeCollapsible(bar, "", leftSide: true, collapsed =>
        {
            _leftPanelCollapsed = collapsed;
            SyncLeftPanel();
        }, _leftPageButton);
        SyncLeftPanel();
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(8, 42, 8, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = new ScrollViewer
            {
                Content = bar,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        };
        Themed(dark =>
        {
            border.Background = FluentTheme.OverlayBackground(dark);
            border.BorderBrush = FluentTheme.CardStroke(dark);
        });
        return border;
    }

    // Tool settings panel on the right edge of the viewport, paired with
    // the mesh-edit panel on the left edge.
    private Border BuildToolSettings()
    {
        var panel = new StackPanel
        {
            Spacing = 4,
            Padding = new Thickness(6),
            Width = 150,
        };
        _toolSettingsLabel = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Colors.Orange),
        };
        panel.Children.Add(_toolSettingsLabel);

        // Only the selected tool's settings are shown. Bevel is a
        // mesh-edit operation but is treated like a tool here.
        _transformSettingsPanel = new StackPanel { Spacing = 4 };
        _bevelSettingsPanel = new StackPanel { Spacing = 4 };
        _insetSettingsPanel = new StackPanel { Spacing = 4 };
        panel.Children.Add(_transformSettingsPanel);
        panel.Children.Add(_bevelSettingsPanel);
        panel.Children.Add(_insetSettingsPanel);

        _transformSettingsPanel.Children.Add(new TextBlock
        {
            Text = "軸制限",
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
        });
        var axisRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
        };
        foreach (var (axis, label) in new[]
                 {
                     (Axis.None, "なし"), (Axis.X, "X"),
                     (Axis.Y, "Y"), (Axis.Z, "Z"),
                 })
        {
            var button = new ToggleButton
            {
                Content = label,
                FontSize = 12,
                MinWidth = 0,
                Padding = new Thickness(7, 3, 7, 3),
            };
            var captured = axis;
            button.Click += (_, _) =>
            {
                _axisConstraint = captured;
                SyncToolSettings();
                RenderViewport();
                UpdateStatus();
            };
            _axisButtons[axis] = button;
            axisRow.Children.Add(button);
        }
        _transformSettingsPanel.Children.Add(axisRow);

        _transformSettingsPanel.Children.Add(new TextBlock
        {
            Text = "スナップ",
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
        });
        var snapToggle = new ToggleSwitch
        {
            Header = "常時有効 (Ctrlでも可)",
            FontSize = 12,
            MinWidth = 0,
        };
        snapToggle.Toggled += (_, _) => _snapEnabled = snapToggle.IsOn;
        _transformSettingsPanel.Children.Add(snapToggle);
        _transformSettingsPanel.Children.Add(SnapRow("移動 (m)", _snapMove,
            v => _snapMove = v));
        _transformSettingsPanel.Children.Add(SnapRow("回転 (°)", _snapRotate,
            v => _snapRotate = v));
        _transformSettingsPanel.Children.Add(SnapRow("スケール", _snapScale,
            v => _snapScale = v));

        _transformSettingsPanel.Children.Add(new TextBlock
        {
            Text = "ピボット",
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
        });
        var pivotCenter = new ToggleButton
        {
            Content = "選択中心",
            FontSize = 12,
            IsChecked = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        var pivotOrigin = new ToggleButton
        {
            Content = "ワールド原点",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        pivotCenter.Click += (_, _) =>
        {
            _pivotWorldOrigin = false;
            pivotCenter.IsChecked = true;
            pivotOrigin.IsChecked = false;
            RenderViewport();
        };
        pivotOrigin.Click += (_, _) =>
        {
            _pivotWorldOrigin = true;
            pivotCenter.IsChecked = false;
            pivotOrigin.IsChecked = true;
            RenderViewport();
        };
        _transformSettingsPanel.Children.Add(pivotCenter);
        _transformSettingsPanel.Children.Add(pivotOrigin);

        _transformSettingsPanel.Children.Add(new TextBlock
        {
            Text = "ハンドルサイズ",
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
        });
        var gizmoSlider = new Slider
        {
            Minimum = 0.5,
            Maximum = 2.0,
            StepFrequency = 0.1,
            Value = 1.0,
        };
        gizmoSlider.ValueChanged += (_, e) =>
        {
            _gizmoScale = (float)e.NewValue;
            RenderViewport();
        };
        _transformSettingsPanel.Children.Add(gizmoSlider);

        _bevelSettingsPanel.Children.Add(new TextBlock
        {
            Text = "ベベル",
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
        });
        _bevelSettingsPanel.Children.Add(SnapRow("幅 (m)", _bevelWidth,
            v => _bevelWidth = Math.Clamp(v, 0.001f, 10f)));
        var segmentRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
        };
        segmentRow.Children.Add(new TextBlock
        {
            Text = "セグメント",
            FontSize = 12,
            Width = 62,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var segmentBox = new NumberBox
        {
            Value = _bevelSegments,
            Minimum = 1,
            Maximum = 16,
            FontSize = 12,
            Width = 72,
            MinWidth = 0,
            SpinButtonPlacementMode =
                NumberBoxSpinButtonPlacementMode.Compact,
        };
        HideClearButton(segmentBox);
        segmentBox.ValueChanged += (_, e) =>
        {
            if (!double.IsNaN(e.NewValue))
                _bevelSegments = Math.Clamp(
                    (int)Math.Round(e.NewValue), 1, 16);
        };
        segmentRow.Children.Add(segmentBox);
        _bevelSettingsPanel.Children.Add(segmentRow);
        _bevelSettingsPanel.Children.Add(new TextBlock
        {
            Text = "プロファイル (0=平面, 1=円弧)",
            FontSize = 11,
        });
        var profileSlider = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            StepFrequency = 0.05,
            Value = _bevelProfile,
        };
        profileSlider.ValueChanged += (_, e) =>
            _bevelProfile = (float)e.NewValue;
        _bevelSettingsPanel.Children.Add(profileSlider);
        // Inset settings (shown while inset modal is active, like bevel).
        _insetSettingsPanel.Children.Add(new TextBlock
        {
            Text = "面を差し込む",
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
        });
        StackPanel InsetRow(string label, NumberBox box)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
            };
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                Width = 62,
                VerticalAlignment = VerticalAlignment.Center,
            });
            HideClearButton(box);
            row.Children.Add(box);
            return row;
        }
        _insetThicknessBox = new NumberBox
        {
            Value = _insetThickness,
            Minimum = 0,
            Maximum = 2,
            FontSize = 12,
            Width = 72,
            MinWidth = 0,
            SpinButtonPlacementMode =
                NumberBoxSpinButtonPlacementMode.Compact,
        };
        _insetThicknessBox.ValueChanged += (_, e) =>
        {
            if (_syncingInsetSettings || double.IsNaN(e.NewValue))
                return;
            _insetThickness = Math.Clamp((float)e.NewValue, 0f, 2f);
            UpdateInsetStatus();
            RenderViewport();
        };
        _insetSettingsPanel.Children.Add(
            InsetRow("厚み (m)", _insetThicknessBox));
        _insetDepthBox = new NumberBox
        {
            Value = _insetDepth,
            Minimum = -2,
            Maximum = 2,
            FontSize = 12,
            Width = 72,
            MinWidth = 0,
            SpinButtonPlacementMode =
                NumberBoxSpinButtonPlacementMode.Compact,
        };
        _insetDepthBox.ValueChanged += (_, e) =>
        {
            if (_syncingInsetSettings || double.IsNaN(e.NewValue))
                return;
            _insetDepth = Math.Clamp((float)e.NewValue, -2f, 2f);
            UpdateInsetStatus();
            RenderViewport();
        };
        _insetSettingsPanel.Children.Add(
            InsetRow("深さ (m)", _insetDepthBox));
        ToggleButton InsetToggle(string label, Func<bool> get,
            Action<bool> set)
        {
            var button = new ToggleButton
            {
                Content = label,
                FontSize = 12,
                IsChecked = get(),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            button.Click += (_, _) =>
            {
                set(button.IsChecked == true);
                UpdateInsetStatus();
                RenderViewport();
            };
            _insetSettingsPanel.Children.Add(button);
            return button;
        }
        _insetIndividualButton = InsetToggle("個別 (I)",
            () => _insetIndividual, v => _insetIndividual = v);
        _insetOutsetButton = InsetToggle("外側 (O)",
            () => _insetOutset, v => _insetOutset = v);
        _insetBoundaryButton = InsetToggle("境界 (B)",
            () => _insetBoundary, v => _insetBoundary = v);
        var insetConfirmButton = new Button
        {
            Content = "確定 (Enter)",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        insetConfirmButton.Click += (_, _) => ConfirmInset();
        _insetSettingsPanel.Children.Add(insetConfirmButton);
        var insetCancelButton = new Button
        {
            Content = "キャンセル (Esc)",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        insetCancelButton.Click += (_, _) => CancelInset();
        _insetSettingsPanel.Children.Add(insetCancelButton);

        var bevelButton = new Button
        {
            Content = "ベベルを開始",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        bevelButton.Click += (_, _) => BevelActive();
        _bevelSettingsPanel.Children.Add(bevelButton);

        MakeCollapsible(panel, "ツール設定", leftSide: false,
            collapsed =>
            {
                _toolSettingsCollapsed = collapsed;
                SyncToolSettings();
            });
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(8, 42, 8, 8),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = new ScrollViewer
            {
                Content = panel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        };
        Themed(dark =>
        {
            border.Background = FluentTheme.OverlayBackground(dark);
            border.BorderBrush = FluentTheme.CardStroke(dark);
        });
        return border;
    }

    private StackPanel SnapRow(string label, float initial, Action<float> apply)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
        };
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            Width = 62,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var box = new NumberBox
        {
            Value = initial,
            FontSize = 12,
            Width = 72,
            MinWidth = 0,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
        };
        HideClearButton(box);
        box.ValueChanged += (_, e) =>
        {
            if (!double.IsNaN(e.NewValue) && e.NewValue > 0)
                apply((float)e.NewValue);
        };
        row.Children.Add(box);
        return row;
    }

    /// <summary>
    /// Hides the clear (x) button inside a NumberBox: the app-wide
    /// TextBox style does not reach its inner text box, so set
    /// TextWrapping on it (and collapse the DeleteButton part)
    /// once the template is applied.
    /// </summary>
    private static void HideClearButton(NumberBox box)
    {
        void Apply()
        {
            void Walk(DependencyObject node)
            {
                if (node is TextBox textBox)
                    textBox.TextWrapping = TextWrapping.Wrap;
                if (node is FrameworkElement { Name: "DeleteButton" } part)
                    part.Visibility = Visibility.Collapsed;
                for (var i = 0;
                     i < VisualTreeHelper.GetChildrenCount(node); i++)
                    Walk(VisualTreeHelper.GetChild(node, i));
            }
            Walk(box);
        }
        box.Loaded += (_, _) => Apply();
        box.GotFocus += (_, _) => Apply();
    }

    private void SyncToolSettings()
    {
        if (_toolSettingsLabel != null)
        {
            _toolSettingsLabel.Text = _insetMode ? "インセット I"
                : _bevelMode ? "ベベル" : _tool switch
            {
                Tool.Select => "選択 Q",
                Tool.Move => "移動 W",
                Tool.Rotate => "回転 E",
                _ => "スケール R",
            };
        }
        if (_transformSettingsPanel != null)
            _transformSettingsPanel.Visibility =
                !_toolSettingsCollapsed && !_bevelMode && !_insetMode &&
                _tool != Tool.Select
                    ? Visibility.Visible : Visibility.Collapsed;
        if (_bevelSettingsPanel != null)
            _bevelSettingsPanel.Visibility =
                !_toolSettingsCollapsed && _bevelMode && !_insetMode
                    ? Visibility.Visible : Visibility.Collapsed;
        if (_insetSettingsPanel != null)
            _insetSettingsPanel.Visibility =
                !_toolSettingsCollapsed && _insetMode
                    ? Visibility.Visible : Visibility.Collapsed;
        SyncInsetSettings();
        foreach (var (axis, button) in _axisButtons)
            button.IsChecked = axis == _axisConstraint;
    }

    /// <summary>Reflect inset modal state into the tool-settings panel.</summary>
    private void SyncInsetSettings()
    {
        _syncingInsetSettings = true;
        if (_insetThicknessBox != null)
            _insetThicknessBox.Value = _insetThickness;
        if (_insetDepthBox != null)
            _insetDepthBox.Value = _insetDepth;
        if (_insetIndividualButton != null)
            _insetIndividualButton.IsChecked = _insetIndividual;
        if (_insetOutsetButton != null)
            _insetOutsetButton.IsChecked = _insetOutset;
        if (_insetBoundaryButton != null)
            _insetBoundaryButton.IsChecked = _insetBoundary;
        _syncingInsetSettings = false;
    }

    private (string Label, Action Action, string Icon)[] MeshEditOperations() => new[]
    {
        ("押し出し", (Action)StartExtrude, Icons.Extrude),
        ("インセット I", (Action)InsetActive, Icons.Inset),
        ("エッジループ", (Action)EdgeLoopActive, Icons.EdgeLoop),
        ("エッジオフセット", (Action)EdgeOffsetActive, Icons.EdgeOffset),
        ("ベベル", (Action)BevelActive, Icons.Bevel),
        ("ナイフ K", (Action)KnifeActive, Icons.Knife),
    };

    private (string Label, Action Action, string Icon)[] VertexOperations() => new[]
    {
        ("頂点を接続 J", (Action)ConnectVerticesActive, Icons.Connect),
        ("頂点マージ", (Action)(() => _ = MergeAsync()), Icons.Merge),
    };

    private (string Label, Action Action, string Icon)[] FaceOperations() => new[]
    {
        ("面を張る G", (Action)MakeFaceActive, Icons.MakeFace),
        ("細分化", (Action)SubdivideActive, Icons.Subdivide),
        ("三角化", (Action)TriangulateActive, Icons.Triangulate),
        ("法線反転", (Action)FlipActive, Icons.Flip),
    };

    private (string Label, Action Action, string Icon)[] ObjectOperations() => new[]
    {
        ("ミラー X", (Action)(() => MirrorActive(Axis.X)), Icons.MirrorX),
        ("ミラー Z", (Action)(() => MirrorActive(Axis.Z)), Icons.MirrorZ),
        ("分離", (Action)SeparateSelectedFaces, Icons.Separate),
        ("結合", (Action)CombineSelected, Icons.Combine),
        ("原点を中心へ", (Action)CenterOriginActive, Icons.CenterOrigin),
    };

    // Creation and mesh-edit menus at the top of the viewport; both open
    // vertically (dropdown). Height matches the view-name label (26).
    // Mesh-edit items call the same operations as the viewport toolbox.
    private Border BuildViewportMenus()
    {
        DropDownButton MenuButton(string text) => new()
        {
            Content = text,
            FontSize = 12,
            Height = 26,
            MinWidth = 0,
            Padding = new Thickness(8, 0, 8, 0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(Colors.White),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var createButton = MenuButton("作成");
        var createFlyout = new MenuFlyout();
        foreach (var (label, baseName, factory, icon) in PrimitiveFactories())
        {
            var item = new MenuFlyoutItem
            {
                Text = label,
                FontSize = 12,
                Icon = MenuIcon(icon),
            };
            var captured = factory;
            var capturedName = baseName;
            item.Click += (_, _) => AddPrimitive(capturedName, captured);
            createFlyout.Items.Add(item);
        }
        createButton.Flyout = createFlyout;

        var meshButton = MenuButton("メッシュ編集");
        var meshFlyout = new MenuFlyout();
        foreach (var (label, action, icon) in MeshEditOperations())
        {
            var item = new MenuFlyoutItem
            {
                Text = label,
                FontSize = 12,
                Icon = MenuIcon(icon),
            };
            var captured = action;
            var capturedLabel = label;
            item.Click += (_, _) =>
            {
                _nextHistoryLabel = "@:" + capturedLabel;
                captured();
                _nextHistoryLabel = null;
            };
            meshFlyout.Items.Add(item);
        }
        meshButton.Flyout = meshFlyout;

        var objectButton = MenuButton("オブジェクト");
        var objectFlyout = new MenuFlyout();
        foreach (var (label, action, icon) in ObjectOperations())
        {
            var item = new MenuFlyoutItem
            {
                Text = label,
                FontSize = 12,
                Icon = MenuIcon(icon),
            };
            var captured = action;
            var capturedLabel = label;
            item.Click += (_, _) =>
            {
                _nextHistoryLabel = "@:" + capturedLabel;
                captured();
                _nextHistoryLabel = null;
            };
            objectFlyout.Items.Add(item);
        }
        foreach (var (section, operations) in new[]
                 {
                     ("頂点", VertexOperations()),
                     ("面", FaceOperations()),
                 })
        {
            var sub = new MenuFlyoutSubItem { Text = section, FontSize = 12 };
            foreach (var (label, action, icon) in operations)
            {
                var item = new MenuFlyoutItem
                {
                    Text = label,
                    FontSize = 12,
                    Icon = MenuIcon(icon),
                };
                var captured = action;
                var capturedLabel = label;
                item.Click += (_, _) =>
                {
                    _nextHistoryLabel = "@:" + capturedLabel;
                    captured();
                    _nextHistoryLabel = null;
                };
                sub.Items.Add(item);
            }
            objectFlyout.Items.Add(sub);
        }
        objectButton.Flyout = objectFlyout;

        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        bar.Children.Add(createButton);
        bar.Children.Add(meshButton);
        bar.Children.Add(objectButton);
        return new Border
        {
            Background = new SolidColorBrush(
                Windows.UI.Color.FromArgb(140, 30, 30, 30)),
            CornerRadius = new CornerRadius(3),
            Height = 26,
            Margin = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Child = bar,
        };
    }

    private ListView _historyList = null!;
    private Button _historyUndoButton = null!;
    private Button _historyRedoButton = null!;

    /// <summary>Left pane with pages like the right pane: outliner/history.</summary>
    private Grid BuildOutlinerPanel()
    {
        _outliner = new ListView
        {
            SelectionMode = ListViewSelectionMode.Extended,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        _outliner.SelectionChanged += OnOutlinerSelectionChanged;

        _historyList = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = true,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        _historyList.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is ListViewItem { Tag: int index })
                JumpHistory(index);
        };
        _historyUndoButton = new Button
        {
            Content = "元に戻す",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _historyUndoButton.Click += (_, _) => Undo();
        _historyRedoButton = new Button
        {
            Content = "やり直し",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _historyRedoButton.Click += (_, _) => Redo();
        var historyButtons = new Grid { ColumnSpacing = 4 };
        historyButtons.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        historyButtons.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_historyUndoButton, 0);
        Grid.SetColumn(_historyRedoButton, 1);
        historyButtons.Children.Add(_historyUndoButton);
        historyButtons.Children.Add(_historyRedoButton);
        var historyPage = new Grid { RowSpacing = 6 };
        historyPage.RowDefinitions.Add(new RowDefinition
            { Height = GridLength.Auto });
        historyPage.RowDefinitions.Add(new RowDefinition
            { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(historyButtons, 0);
        Grid.SetRow(_historyList, 1);
        historyPage.Children.Add(historyButtons);
        historyPage.Children.Add(_historyList);

        var outlinerButton = new ToggleButton
        {
            Content = "アウトライナ",
            FontSize = 12,
            IsChecked = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var historyButton = new ToggleButton
        {
            Content = "ヒストリー",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var searchBox = new TextBox
        {
            PlaceholderText = "検索",
            FontSize = 12,
        };
        searchBox.TextChanged += (_, _) =>
        {
            _outlinerFilter = searchBox.Text.Trim();
            _outlinerStructureSignature = null;
            RefreshOutliner();
        };
        var outlinerPage = new Grid { RowSpacing = 6 };
        outlinerPage.RowDefinitions.Add(new RowDefinition
            { Height = GridLength.Auto });
        outlinerPage.RowDefinitions.Add(new RowDefinition
            { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(searchBox, 0);
        Grid.SetRow(_outliner, 1);
        outlinerPage.Children.Add(searchBox);
        outlinerPage.Children.Add(_outliner);

        void ShowPage(int page)
        {
            outlinerPage.Visibility = page == 0
                ? Visibility.Visible : Visibility.Collapsed;
            historyPage.Visibility = page == 1
                ? Visibility.Visible : Visibility.Collapsed;
            outlinerButton.IsChecked = page == 0;
            historyButton.IsChecked = page == 1;
        }
        outlinerButton.Click += (_, _) => ShowPage(0);
        historyButton.Click += (_, _) => ShowPage(1);
        historyPage.Visibility = Visibility.Collapsed;

        var tabBar = new Grid { ColumnSpacing = 4 };
        tabBar.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        tabBar.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(outlinerButton, 0);
        Grid.SetColumn(historyButton, 1);
        tabBar.Children.Add(outlinerButton);
        tabBar.Children.Add(historyButton);

        var panel = new Grid
        {
            Padding = new Thickness(10),
            RowSpacing = 6,
        };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition
            { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(tabBar, 0);
        Grid.SetRow(outlinerPage, 1);
        Grid.SetRow(historyPage, 1);
        panel.Children.Add(tabBar);
        panel.Children.Add(outlinerPage);
        panel.Children.Add(historyPage);
        Themed(dark => panel.Background = FluentTheme.PanelBackground(dark));
        return panel;
    }

    private void RefreshHistory()
    {
        if (_historyList == null) return;
        var entries = _history.Entries;
        var current = _history.CurrentIndex;
        var signature = current + "|" + string.Join(";", entries);
        if (signature == _historySignature) return;
        _historySignature = signature;
        _historyList.Items.Clear();
        for (var i = 0; i < entries.Count; i++)
        {
            var isCurrent = i == current;
            var isFuture = i > current;
            var text = new TextBlock
            {
                Text = $"{i}. {entries[i]}",
                FontSize = 12,
                Foreground = isCurrent
                    ? Brush(240, 140, 40)
                    : isFuture ? Brush(140, 140, 140) : Brush(230, 230, 230),
            };
            _historyList.Items.Add(new ListViewItem
            {
                Content = text,
                Tag = i,
                IsSelected = isCurrent,
            });
        }
        _historyUndoButton.IsEnabled = _history.CanUndo;
        _historyRedoButton.IsEnabled = _history.CanRedo;
    }

    private void JumpHistory(int index)
    {
        if (_history.TryJumpTo(_scene, CaptureSelection(), index,
                out var state, out var selection))
        {
            _scene = state;
            RestoreSelection(selection);
            _dirty = true;
            RefreshAll();
        }
    }

    private static (string Label, string BaseName,
        Func<string, MeshObject> Factory, string Icon)[]
        PrimitiveFactories() =>
        new (string, string, Func<string, MeshObject>, string)[]
        {
            ("立方体", "Cube", name => Primitives.Cube(name), Icons.Cube),
            ("平面", "Plane", name => Primitives.Plane(name), Icons.Plane),
            ("球", "Sphere", name => Primitives.Sphere(name), Icons.Sphere),
            ("円柱", "Cylinder", name => Primitives.Cylinder(name),
                Icons.Cylinder),
            ("円錐", "Cone", name => Primitives.Cone(name), Icons.Cone),
            ("トーラス", "Torus", name => Primitives.Torus(name),
                Icons.Torus),
            ("カプセル", "Capsule", name => Primitives.Capsule(name),
                Icons.Capsule),
            ("ピラミッド", "Pyramid", name => Primitives.Pyramid(name),
                Icons.Pyramid),
        };

    /// <summary>Outliner icon guessed from the object name.</summary>
    private static string ObjectIcon(string name)
    {
        foreach (var (_, baseName, _, icon) in PrimitiveFactories())
            if (name.StartsWith(baseName, StringComparison.OrdinalIgnoreCase))
                return icon;
        if (name.StartsWith("Ground", StringComparison.OrdinalIgnoreCase))
            return Icons.Plane;
        return Icons.ModeObject;
    }

    private Grid BuildSidePanel()
    {
        // Page 1: properties. Page 2: material. Mesh editing is in the tool panel.
        var page1 = new StackPanel
        {
            Spacing = 6,
            Padding = new Thickness(10),
        };
        var page2 = new StackPanel
        {
            Spacing = 6,
            Padding = new Thickness(10),
        };
        var page3 = new StackPanel
        {
            Spacing = 6,
            Padding = new Thickness(10),
        };

        _propertiesHeader = SectionHeader("プロパティ");
        page1.Children.Add(_propertiesHeader);

        // Object properties (object mode / nothing selected).
        _objectPropsPanel = new StackPanel { Spacing = 6 };
        _nameBox = new TextBox { Header = "名前", FontSize = 12 };
        _nameBox.LostFocus += (_, _) => RenameActiveObject();
        _nameBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) RenameActiveObject();
        };
        _objectPropsPanel.Children.Add(_nameBox);
        _objectPropsPanel.Children.Add(TransformRow("ワールド位置 (m)",
            _positionBoxes, () => ApplyTransformFromPanel()));
        _objectPropsPanel.Children.Add(TransformRow("回転 (°)", _rotationBoxes,
            () => ApplyTransformFromPanel()));
        _objectPropsPanel.Children.Add(TransformRow("スケール", _scaleBoxes,
            () => ApplyTransformFromPanel()));
        _objectPropsPanel.Children.Add(TransformRow("ローカル位置 (m)",
            _localPositionBoxes, () => ApplyLocalPositionFromPanel()));
        page1.Children.Add(_objectPropsPanel);

        // Component properties (vertex/edge/face selection).
        _componentPropsPanel = new StackPanel
        {
            Spacing = 6,
            Visibility = Visibility.Collapsed,
        };
        _componentInfoText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        _componentPropsPanel.Children.Add(_componentInfoText);
        _componentPropsPanel.Children.Add(TransformRow("ワールド座標 (中心, m)",
            _worldCenterBoxes, () => ApplyComponentCenter(world: true)));
        _componentPropsPanel.Children.Add(TransformRow("ローカル座標 (中心, m)",
            _localCenterBoxes, () => ApplyComponentCenter(world: false)));
        page1.Children.Add(_componentPropsPanel);

        _statsText = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap };
        page1.Children.Add(_statsText);

        // Page 2: material library / slots / assignment.
        BuildMaterialPanel(page2);

        // Page 3: modifier stack (non-destructive, evaluated in order).
        page3.Children.Add(SectionHeader("モディファイア"));
        var addMirror = new Button
        {
            Style = FluentTheme.AccentButtonStyle,
            Content = "ミラーを追加",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        addMirror.Click += (_, _) =>
        {
            if (ActiveObject is not { } obj || obj.Locked) return;
            Execute(() => obj.Modifiers.Add(new MirrorModifier()));
        };
        page3.Children.Add(addMirror);
        var addSmooth = new Button
        {
            Style = FluentTheme.AccentButtonStyle,
            Content = "スムージングを追加",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        addSmooth.Click += (_, _) =>
        {
            if (ActiveObject is not { } obj || obj.Locked) return;
            Execute(() => obj.Modifiers.Add(new SmoothModifier()));
        };
        page3.Children.Add(addSmooth);
        _modifierStack = new StackPanel { Spacing = 8 };
        page3.Children.Add(_modifierStack);

        var page1Scroll = new ScrollViewer
        {
            Content = page1,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var page2Scroll = new ScrollViewer
        {
            Content = page2,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Visibility = Visibility.Collapsed,
        };
        var page3Scroll = new ScrollViewer
        {
            Content = page3,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Visibility = Visibility.Collapsed,
        };

        var page1Button = new ToggleButton
        {
            Content = "プロパティ",
            FontSize = 12,
            IsChecked = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var page2Button = new ToggleButton
        {
            Content = "マテリアル",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var page3Button = new ToggleButton
        {
            Content = "モディファイア",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        void ShowPage(int page)
        {
            page1Scroll.Visibility = page == 0
                ? Visibility.Visible : Visibility.Collapsed;
            page2Scroll.Visibility = page == 1
                ? Visibility.Visible : Visibility.Collapsed;
            page3Scroll.Visibility = page == 2
                ? Visibility.Visible : Visibility.Collapsed;
            page1Button.IsChecked = page == 0;
            page2Button.IsChecked = page == 1;
            page3Button.IsChecked = page == 2;
        }
        page1Button.Click += (_, _) => ShowPage(0);
        page2Button.Click += (_, _) => ShowPage(1);
        page3Button.Click += (_, _) => ShowPage(2);

        var tabBar = new Grid
        {
            ColumnSpacing = 4,
            Padding = new Thickness(8, 8, 8, 0),
        };
        for (var i = 0; i < 3; i++)
        {
            tabBar.ColumnDefinitions.Add(new ColumnDefinition
                { Width = new GridLength(1, GridUnitType.Star) });
        }
        Grid.SetColumn(page1Button, 0);
        Grid.SetColumn(page2Button, 1);
        Grid.SetColumn(page3Button, 2);
        tabBar.Children.Add(page1Button);
        tabBar.Children.Add(page2Button);
        tabBar.Children.Add(page3Button);

        var root = new Grid();
        Themed(dark =>
        {
            var panel = FluentTheme.PanelBackground(dark);
            root.Background = panel;
            tabBar.Background = panel;
            page1.Background = panel;
            page2.Background = panel;
            page3.Background = panel;
        });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition
            { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(tabBar, 0);
        Grid.SetRow(page1Scroll, 1);
        Grid.SetRow(page2Scroll, 1);
        Grid.SetRow(page3Scroll, 1);
        root.Children.Add(tabBar);
        root.Children.Add(page1Scroll);
        root.Children.Add(page2Scroll);
        root.Children.Add(page3Scroll);
        return root;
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
            HideClearButton(box);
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

    private string? _nextHistoryLabel;

    private sealed record SelectionSnapshot(
        ComponentMode Mode,
        HashSet<Guid> Objects,
        Guid? Active,
        HashSet<int> Vertices,
        HashSet<(int A, int B)> Edges,
        HashSet<int> Faces)
    {
        public bool SameAs(SelectionSnapshot other) =>
            Mode == other.Mode && Active == other.Active &&
            Objects.SetEquals(other.Objects) &&
            Vertices.SetEquals(other.Vertices) &&
            Edges.SetEquals(other.Edges) &&
            Faces.SetEquals(other.Faces);
    }

    private SelectionSnapshot? _lastSelection;
    private bool _suppressSelectionHistory;

    private SelectionSnapshot CaptureSelection() => new(
        _mode,
        new HashSet<Guid>(_selectedObjects),
        _activeObjectId,
        new HashSet<int>(_selectedVertices),
        new HashSet<(int A, int B)>(_selectedEdges),
        new HashSet<int>(_selectedFaces));

    private void RestoreSelection(object? state)
    {
        if (state is not SelectionSnapshot snapshot)
        {
            PruneSelection();
            _lastSelection = CaptureSelection();
            return;
        }
        _mode = snapshot.Mode;
        _selectedObjects.Clear();
        foreach (var id in snapshot.Objects)
            if (_scene.Find(id) != null) _selectedObjects.Add(id);
        _activeObjectId = snapshot.Active is { } active &&
            _scene.Find(active) != null ? active : null;
        ClearComponentSelection();
        if (ActiveObject is { } obj)
        {
            foreach (var v in snapshot.Vertices)
                if (v >= 0 && v < obj.Vertices.Count)
                    _selectedVertices.Add(v);
            foreach (var e in snapshot.Edges)
                if (e.A >= 0 && e.A < obj.Vertices.Count &&
                    e.B >= 0 && e.B < obj.Vertices.Count)
                    _selectedEdges.Add(e);
            foreach (var f in snapshot.Faces)
                if (f >= 0 && f < obj.Faces.Count)
                    _selectedFaces.Add(f);
        }
        _lastSelection = CaptureSelection();
    }

    /// <summary>
    /// Selection changes (object/vertex/edge/face, mode) become
    /// history entries so they undo/redo like other operations.
    /// Detected centrally on refresh; Execute/undo suppress it.
    /// </summary>
    private void RecordSelectionChangeIfNeeded()
    {
        var current = CaptureSelection();
        if (_lastSelection == null)
        {
            _lastSelection = current;
            _history.SetCurrentState(current);
            return;
        }
        if (_suppressSelectionHistory || current.SameAs(_lastSelection))
        {
            _lastSelection = current;
            return;
        }
        var component = _mode switch
        {
            ComponentMode.Vertex => "頂点",
            ComponentMode.Edge => "辺",
            ComponentMode.Face => "面",
            _ => "オブジェクト",
        };
        _history.Push(_scene,
            $"{ActiveObject?.Name ?? "シーン"}:{component}を選択",
            _lastSelection);
        _history.SetCurrentState(current);
        _lastSelection = current;
    }

    /// <summary>
    /// Runs a mutating action inside the undo history. The history
    /// label is "オブジェクト名:操作"; "@" in the label is replaced
    /// with the active object's name after the action (so creation
    /// labels name the new object).
    /// </summary>
    private void Execute(Action action, string label = "@:操作")
    {
        var effective = _nextHistoryLabel ?? label;
        _nextHistoryLabel = null;
        _history.Push(_scene, effective, _lastSelection);
        _suppressSelectionHistory = true;
        try { action(); }
        finally { _suppressSelectionHistory = false; }
        _lastSelection = CaptureSelection();
        _history.SetCurrentState(_lastSelection);
        if (effective.Contains('@'))
            _history.RenameCurrent(effective.Replace("@",
                ActiveObject?.Name ?? "シーン"));
        _dirty = true;
        RefreshAll();
    }

    /// <summary>History label for a transform drag, e.g. "Cube:頂点を移動".</summary>
    private string TransformHistoryLabel()
    {
        var component = _mode switch
        {
            ComponentMode.Vertex => "頂点",
            ComponentMode.Edge => "辺",
            ComponentMode.Face => "面",
            _ => "オブジェクト",
        };
        var operation = _extrudeDragMode
            ? "押し出し"
            : _tool switch
            {
                Tool.Move => "移動",
                Tool.Scale => "スケール変更",
                Tool.Rotate => "回転",
                _ => "操作",
            };
        return $"{ActiveObject?.Name ?? "シーン"}:{component}を{operation}";
    }

    private void RefreshAll()
    {
        RecordSelectionChangeIfNeeded();
        RefreshOutliner();
        RefreshHistory();
        RefreshProperties();
        RefreshUvEditor();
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
        // Hierarchy display: objects with a parent nest under it;
        // root objects sharing a name prefix (Lobby_*, Terminal_*)
        // group under a folder row. The search box filters by name
        // (matching objects and their ancestors/groups stay visible).
        // Rows rebuild only when structure/filter/collapse changes;
        // a plain viewport click syncs selection in place.
        var signature = _outlinerFilter + "#" +
            string.Join(",", _outlinerCollapsed.OrderBy(k => k)) + "#" +
            string.Join(";", _scene.Objects.Select(o =>
                $"{o.Id}|{o.ParentId}|{o.Name}|{o.Vertices.Count}|" +
                $"{o.Faces.Count}|{o.Visible}|{o.Locked}"));
        _refreshingPanel = true;
        try
        {
            if (signature == _outlinerStructureSignature &&
                _outliner.Items.Count == _outlinerVisibleRows)
            {
                foreach (var item in _outliner.Items.OfType<ListViewItem>())
                {
                    var selected = item.Tag is Guid id &&
                        _selectedObjects.Contains(id);
                    var isSelected = _outliner.SelectedItems.Contains(item);
                    if (selected && !isSelected)
                        _outliner.SelectedItems.Add(item);
                    else if (!selected && isSelected)
                        _outliner.SelectedItems.Remove(item);
                }
                return;
            }
            _outlinerStructureSignature = signature;
            _outliner.Items.Clear();

            var byId = _scene.Objects.ToDictionary(o => o.Id);
            var children = _scene.Objects
                .Where(o => o.ParentId is { } pid && byId.ContainsKey(pid) &&
                            pid != o.Id)
                .GroupBy(o => o.ParentId!.Value)
                .ToDictionary(g => g.Key, g => g.ToList());
            bool HasParent(MeshObject o) =>
                o.ParentId is { } pid && byId.ContainsKey(pid) && pid != o.Id;
            var roots = _scene.Objects.Where(o => !HasParent(o)).ToList();
            string Prefix(MeshObject o)
            {
                var i = o.Name.IndexOf('_');
                return i > 0 ? o.Name[..i] : "";
            }
            var prefixCounts = roots
                .Where(o => !children.ContainsKey(o.Id))
                .GroupBy(Prefix)
                .Where(g => g.Key.Length > 0 && g.Count() >= 2)
                .ToDictionary(g => g.Key, g => g.Count());

            var query = _outlinerFilter;
            bool Matches(string name) => query.Length == 0 ||
                name.Contains(query, StringComparison.OrdinalIgnoreCase);
            bool SubtreeMatches(MeshObject o) => Matches(o.Name) ||
                (children.TryGetValue(o.Id, out var kids) &&
                 kids.Any(SubtreeMatches));

            void AddRow(object tag, string text, int depth, bool bold,
                double opacity, string? collapseKey, bool hasChildren,
                MeshObject? obj)
            {
                var row = new Grid { ColumnSpacing = 2 };
                row.ColumnDefinitions.Add(new ColumnDefinition
                    { Width = new GridLength(20) });
                row.ColumnDefinitions.Add(new ColumnDefinition
                    { Width = new GridLength(18) });
                row.ColumnDefinitions.Add(new ColumnDefinition
                    { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition
                    { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition
                    { Width = GridLength.Auto });
                var rowIcon = MenuIcon(obj != null
                    ? ObjectIcon(obj.Name) : Icons.Folder);
                rowIcon.Opacity = opacity;
                rowIcon.Margin = new Thickness(depth * 14, 0, 0, 0);
                rowIcon.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(rowIcon, 1);
                row.Children.Add(rowIcon);
                if (hasChildren && collapseKey != null)
                {
                    var collapsed = query.Length == 0 &&
                        _outlinerCollapsed.Contains(collapseKey);
                    var toggle = new Button
                    {
                        Content = collapsed ? "▶" : "▼",
                        FontSize = 10,
                        Width = 20,
                        Height = 24,
                        MinWidth = 0,
                        Padding = new Thickness(0),
                        Background = new SolidColorBrush(Colors.Transparent),
                        BorderThickness = new Thickness(0),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    var key = collapseKey;
                    toggle.Click += (_, _) =>
                    {
                        if (!_outlinerCollapsed.Remove(key))
                            _outlinerCollapsed.Add(key);
                        _outlinerStructureSignature = null;
                        RefreshOutliner();
                    };
                    Grid.SetColumn(toggle, 0);
                    row.Children.Add(toggle);
                }
                var name = new TextBlock
                {
                    Text = text,
                    FontSize = 12,
                    FontWeight = bold
                        ? Microsoft.UI.Text.FontWeights.SemiBold
                        : Microsoft.UI.Text.FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Opacity = opacity,
                };
                Grid.SetColumn(name, 2);
                row.Children.Add(name);
                if (obj != null)
                {
                    var captured = obj;
                    var lockButton = OutlinerIconButton(
                        obj.Locked ? "\uE72E" : "\uE785",
                        obj.Locked ? "編集ロック解除" : "編集ロック",
                        obj.Locked ? 1.0 : 0.45,
                        obj.Locked ? Colors.Orange : Colors.White,
                        () => Execute(() =>
                        {
                            captured.Locked = !captured.Locked;
                            if (captured.Locked) ClearComponentSelection();
                        }));
                    Grid.SetColumn(lockButton, 3);
                    row.Children.Add(lockButton);
                    var eyeButton = OutlinerIconButton(
                        obj.Visible ? "\uE890" : "\uE891",
                        obj.Visible ? "非表示" : "表示",
                        obj.Visible ? 1.0 : 0.45,
                        Colors.White,
                        () => Execute(() =>
                            captured.Visible = !captured.Visible));
                    Grid.SetColumn(eyeButton, 4);
                    row.Children.Add(eyeButton);
                }
                var item = new ListViewItem
                {
                    Content = row,
                    Tag = tag,
                    FontSize = 12,
                    HorizontalContentAlignment =
                        HorizontalAlignment.Stretch,
                };
                _outliner.Items.Add(item);
                if (tag is Guid id && _selectedObjects.Contains(id))
                    _outliner.SelectedItems.Add(item);
            }

            void AddObject(MeshObject obj, int depth, bool ancestorMatches)
            {
                var kids = children.TryGetValue(obj.Id, out var list)
                    ? list : new List<MeshObject>();
                if (!ancestorMatches && !SubtreeMatches(obj)) return;
                AddRow(obj.Id,
                    $"{obj.Name}  ({obj.Vertices.Count}頂点 / {obj.Faces.Count}面)",
                    depth, false, obj.Visible ? 1.0 : 0.45,
                    "o:" + obj.Id, kids.Count > 0, obj);
                var collapsed = query.Length == 0 &&
                    _outlinerCollapsed.Contains("o:" + obj.Id);
                if (collapsed) return;
                foreach (var kid in kids)
                    AddObject(kid, depth + 1,
                        ancestorMatches || Matches(obj.Name));
            }

            var grouped = new HashSet<string>();
            foreach (var root in roots)
            {
                var prefix = Prefix(root);
                if (!children.ContainsKey(root.Id) &&
                    prefixCounts.ContainsKey(prefix))
                {
                    if (!grouped.Add(prefix)) continue;
                    var members = roots
                        .Where(o => Prefix(o) == prefix &&
                                    !children.ContainsKey(o.Id))
                        .ToList();
                    var groupMatches = Matches(prefix);
                    var visibleMembers = members
                        .Where(o => groupMatches || Matches(o.Name))
                        .ToList();
                    if (visibleMembers.Count == 0) continue;
                    AddRow("group:" + prefix,
                        $"{prefix}  ({members.Count}オブジェクト)",
                        0, true, 1.0, "g:" + prefix, true, null);
                    var collapsed = query.Length == 0 &&
                        _outlinerCollapsed.Contains("g:" + prefix);
                    if (collapsed) continue;
                    foreach (var member in visibleMembers)
                        AddObject(member, 1, groupMatches);
                }
                else
                {
                    AddObject(root, 0, false);
                }
            }
            _outlinerVisibleRows = _outliner.Items.Count;
        }
        finally
        {
            _refreshingPanel = false;
        }
    }

    private Button OutlinerIconButton(string glyph, string tooltip,
        double opacity, Windows.UI.Color color, Action action)
    {
        var button = new Button
        {
            Content = new FontIcon
            {
                Glyph = glyph,
                FontSize = 13,
                Foreground = new SolidColorBrush(color),
            },
            Width = 28,
            Height = 24,
            MinWidth = 0,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Opacity = opacity,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(button, tooltip);
        // Toggling an icon must not change the outliner selection: snapshot
        // it on press (before the ListView reacts) and restore on click.
        HashSet<Guid>? savedSelection = null;
        Guid? savedActive = null;
        button.PointerPressed += (_, _) =>
        {
            savedSelection = new HashSet<Guid>(_selectedObjects);
            savedActive = _activeObjectId;
        };
        button.Click += (_, _) =>
        {
            if (savedSelection != null)
            {
                _selectedObjects.Clear();
                _selectedObjects.UnionWith(savedSelection);
                _activeObjectId = savedActive;
            }
            action();
        };
        return button;
    }

    private void OnOutlinerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingPanel) return;
        _selectedObjects.Clear();
        foreach (var item in _outliner.SelectedItems.OfType<ListViewItem>())
        {
            if (item.Tag is Guid id) _selectedObjects.Add(id);
            else if (item.Tag is string tag &&
                     tag.StartsWith("group:"))
            {
                var prefix = tag["group:".Length..] + "_";
                foreach (var obj in _scene.Objects)
                    if (obj.Name.StartsWith(prefix))
                        _selectedObjects.Add(obj.Id);
            }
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
            SetBoxes(_localPositionBoxes, obj?.Position ?? Vector3.Zero);
            SetBoxes(_rotationBoxes, obj?.RotationDegrees ?? Vector3.Zero);
            SetBoxes(_scaleBoxes, obj?.Scale ?? Vector3.One);
            foreach (var box in _positionBoxes.Concat(_rotationBoxes)
                         .Concat(_scaleBoxes).Concat(_localPositionBoxes))
                box.IsEnabled = obj != null;
            RefreshComponentProperties(obj);
            RefreshMaterialPanel(obj);
            _smoothToggle.IsOn = obj?.SmoothShading ?? false;
            _smoothToggle.IsEnabled = obj != null;
            var totalVertices = _scene.Objects.Sum(o => o.Vertices.Count);
            var totalTriangles = _scene.Objects.Sum(o => o.TriangleCount);
            _statsText.Text =
                $"オブジェクト: {_scene.Objects.Count} / 頂点: {totalVertices} / " +
                $"三角形: {totalTriangles}\n座標系: Unity (Y-up 左手系, m)";
            if (_polygonCountText != null)
                _polygonCountText.Text = $"総ポリゴン数: {totalTriangles:N0} 三角";
            RefreshModifierPanel(obj);
        }
        finally
        {
            _refreshingPanel = false;
        }
    }

    /// <summary>
    /// Right-pane properties follow the selection: object info in
    /// object mode, vertex/edge/face info (world + local center) when
    /// components are selected.
    /// </summary>
    private void RefreshComponentProperties(MeshObject? obj)
    {
        var vertices = SelectedComponentVertices();
        var showComponent = obj != null && _mode != ComponentMode.Object &&
            vertices.Count > 0;
        _objectPropsPanel.Visibility = showComponent
            ? Visibility.Collapsed : Visibility.Visible;
        _componentPropsPanel.Visibility = showComponent
            ? Visibility.Visible : Visibility.Collapsed;
        if (!showComponent || obj == null)
        {
            _propertiesHeader.Text = "プロパティ";
            return;
        }

        var localCenter = vertices.Aggregate(Vector3.Zero,
            (sum, i) => sum + obj.Vertices[i]) / vertices.Count;
        var worldCenter = obj.TransformPoint(localCenter);
        SetBoxes(_worldCenterBoxes, worldCenter);
        SetBoxes(_localCenterBoxes, localCenter);
        foreach (var box in _worldCenterBoxes.Concat(_localCenterBoxes))
            box.IsEnabled = !obj.Locked;

        string F(Vector3 v) => $"({v.X:0.###}, {v.Y:0.###}, {v.Z:0.###})";
        var lines = new List<string> { $"オブジェクト: {obj.Name}" };
        switch (_mode)
        {
            case ComponentMode.Vertex:
                _propertiesHeader.Text = "プロパティ（頂点）";
                lines.Add($"選択頂点: {_selectedVertices.Count} 個");
                if (_selectedVertices.Count == 1)
                {
                    var index = _selectedVertices.First();
                    lines.Add($"頂点番号: {index}");
                    if (index < obj.Uvs.Count)
                        lines.Add($"UV: ({obj.Uvs[index].X:0.###}, " +
                                  $"{obj.Uvs[index].Y:0.###})");
                }
                break;
            case ComponentMode.Edge:
                _propertiesHeader.Text = "プロパティ（辺）";
                lines.Add($"選択辺: {_selectedEdges.Count} 本");
                if (_selectedEdges.Count == 1)
                {
                    var edge = _selectedEdges.First();
                    var a = obj.Vertices[edge.A];
                    var b = obj.Vertices[edge.B];
                    lines.Add($"頂点: {edge.A} - {edge.B}");
                    lines.Add($"長さ (ローカル): {(b - a).Length():0.###} m");
                    lines.Add("長さ (ワールド): " +
                        $"{(obj.TransformPoint(b) - obj.TransformPoint(a)).Length():0.###} m");
                }
                break;
            case ComponentMode.Face:
                _propertiesHeader.Text = "プロパティ（面）";
                lines.Add($"選択面: {_selectedFaces.Count} 枚");
                if (_selectedFaces.Count == 1)
                {
                    var faceIndex = _selectedFaces.First();
                    var face = obj.Faces[faceIndex];
                    lines.Add($"面番号: {faceIndex} / 頂点数: {face.Length}");
                    lines.Add($"頂点: {string.Join(", ", face)}");
                    var normal = obj.FaceNormalLocal(faceIndex);
                    lines.Add($"法線 (ローカル): {F(normal)}");
                    var worldNormal = Vector3.Normalize(Vector3.TransformNormal(
                        normal, obj.WorldMatrix()));
                    lines.Add($"法線 (ワールド): {F(worldNormal)}");
                    var slot = obj.FaceSlot(faceIndex);
                    var material = _scene.SlotMaterial(obj, slot);
                    lines.Add($"マテリアル: {material?.Name ?? "-"} (スロット {slot})");
                }
                break;
        }
        _componentInfoText.Text = string.Join("\n", lines);
    }

    private void ApplyComponentCenter(bool world)
    {
        if (_refreshingPanel || ActiveObject is not { } obj || obj.Locked)
            return;
        var vertices = SelectedComponentVertices();
        if (vertices.Count == 0) return;
        var localCenter = vertices.Aggregate(Vector3.Zero,
            (sum, i) => sum + obj.Vertices[i]) / vertices.Count;
        Vector3 deltaLocal;
        if (world)
        {
            var target = ReadBoxes(_worldCenterBoxes,
                obj.TransformPoint(localCenter));
            if (!Matrix4x4.Invert(obj.WorldMatrix(), out var inverse))
                return;
            deltaLocal = Vector3.Transform(target, inverse) - localCenter;
        }
        else
        {
            deltaLocal = ReadBoxes(_localCenterBoxes, localCenter) -
                localCenter;
        }
        if (deltaLocal.LengthSquared() < 1e-12f) return;
        var component = _mode switch
        {
            ComponentMode.Vertex => "頂点",
            ComponentMode.Edge => "辺",
            ComponentMode.Face => "面",
            _ => "オブジェクト",
        };
        Execute(() =>
        {
            foreach (var index in vertices)
                obj.Vertices[index] += deltaLocal;
        }, $"{obj.Name}:{component}を移動");
    }

    private void ApplyLocalPositionFromPanel()
    {
        if (_refreshingPanel || ActiveObject is not { } obj || obj.Locked)
            return;
        // No parent hierarchy yet: local position equals world position.
        obj.Position = ReadBoxes(_localPositionBoxes, obj.Position);
        _dirty = true;
        RenderViewport();
        UpdateTitle();
        _refreshingPanel = true;
        SetBoxes(_positionBoxes, obj.Position);
        _refreshingPanel = false;
    }

    private void RefreshModifierPanel(MeshObject? obj)
    {
        if (_modifierStack == null) return;
        _modifierStack.Children.Clear();
        if (obj == null)
        {
            _modifierStack.Children.Add(new TextBlock
                { Text = "(未選択)", FontSize = 12 });
            return;
        }
        if (obj.Modifiers.Count == 0)
        {
            _modifierStack.Children.Add(new TextBlock
            {
                Text = "モディファイアはありません",
                FontSize = 12,
            });
            return;
        }
        for (var i = 0; i < obj.Modifiers.Count; i++)
        {
            var modifier = obj.Modifiers[i];
            var index = i;
            var card = new StackPanel
            {
                Spacing = 4,
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
            };
            Themed(dark =>
            {
                card.Background = FluentTheme.CardBackground(dark);
                card.BorderBrush = FluentTheme.CardStroke(dark);
            });
            var header = new Grid { ColumnSpacing = 4 };
            header.ColumnDefinitions.Add(new ColumnDefinition
                { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition
                { Width = GridLength.Auto });
            var title = new TextBlock
            {
                Text = modifier.Name,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(title, 0);
            header.Children.Add(title);
            var enabled = new ToggleSwitch
            {
                IsOn = modifier.Enabled,
                FontSize = 11,
                MinWidth = 0,
            };
            enabled.Toggled += (_, _) =>
            {
                if (_refreshingPanel) return;
                Execute(() => modifier.Enabled = enabled.IsOn);
            };
            Grid.SetColumn(enabled, 1);
            header.Children.Add(enabled);
            card.Children.Add(header);

            if (modifier is MirrorModifier mirror)
            {
                var axisRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                };
                axisRow.Children.Add(new TextBlock
                {
                    Text = "軸:",
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                foreach (var axis in new[] { Axis.X, Axis.Y, Axis.Z })
                {
                    var axisButton = new ToggleButton
                    {
                        Content = axis.ToString(),
                        FontSize = 12,
                        IsChecked = mirror.MirrorAxis == axis,
                    };
                    var captured = axis;
                    axisButton.Click += (_, _) =>
                        Execute(() => mirror.MirrorAxis = captured);
                    axisRow.Children.Add(axisButton);
                }
                card.Children.Add(axisRow);
                var merge = new ToggleSwitch
                {
                    Header = "平面上の頂点をマージ",
                    FontSize = 11,
                    IsOn = mirror.Merge,
                };
                merge.Toggled += (_, _) =>
                {
                    if (_refreshingPanel) return;
                    Execute(() => mirror.Merge = merge.IsOn);
                };
                card.Children.Add(merge);
            }
            if (modifier is SmoothModifier smooth)
            {
                var factorRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                };
                factorRow.Children.Add(new TextBlock
                {
                    Text = "係数:",
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                var factorBox = new NumberBox
                {
                    Value = smooth.Factor,
                    Minimum = 0,
                    Maximum = 1,
                    SmallChange = 0.05,
                    SpinButtonPlacementMode =
                        NumberBoxSpinButtonPlacementMode.Compact,
                    Width = 110,
                    FontSize = 12,
                };
                HideClearButton(factorBox);
                factorBox.ValueChanged += (_, _) =>
                {
                    if (_refreshingPanel || double.IsNaN(factorBox.Value))
                        return;
                    var value = (float)factorBox.Value;
                    Execute(() => smooth.Factor = value);
                };
                factorRow.Children.Add(factorBox);
                card.Children.Add(factorRow);

                var iterRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                };
                iterRow.Children.Add(new TextBlock
                {
                    Text = "繰り返し:",
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                var iterBox = new NumberBox
                {
                    Value = smooth.Iterations,
                    Minimum = 0,
                    Maximum = 100,
                    SmallChange = 1,
                    SpinButtonPlacementMode =
                        NumberBoxSpinButtonPlacementMode.Compact,
                    Width = 110,
                    FontSize = 12,
                };
                HideClearButton(iterBox);
                iterBox.ValueChanged += (_, _) =>
                {
                    if (_refreshingPanel || double.IsNaN(iterBox.Value))
                        return;
                    var value = (int)Math.Round(iterBox.Value);
                    Execute(() => smooth.Iterations = value);
                };
                iterRow.Children.Add(iterBox);
                card.Children.Add(iterRow);

                var axisRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                };
                axisRow.Children.Add(new TextBlock
                {
                    Text = "軸:",
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                foreach (var (label, isOn) in new[]
                         {
                             ("X", smooth.AxisX),
                             ("Y", smooth.AxisY),
                             ("Z", smooth.AxisZ),
                         })
                {
                    var axisButton = new ToggleButton
                    {
                        Content = label,
                        FontSize = 12,
                        IsChecked = isOn,
                    };
                    var captured = label;
                    axisButton.Click += (_, _) =>
                    {
                        var on = axisButton.IsChecked == true;
                        Execute(() =>
                        {
                            if (captured == "X") smooth.AxisX = on;
                            else if (captured == "Y") smooth.AxisY = on;
                            else smooth.AxisZ = on;
                        });
                    };
                    axisRow.Children.Add(axisButton);
                }
                card.Children.Add(axisRow);
            }

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
            };
            Button SmallButton(string text, Action onClick)
            {
                var button = new Button { Content = text, FontSize = 11 };
                button.Click += (_, _) => onClick();
                return button;
            }
            actions.Children.Add(SmallButton("適用", () =>
            {
                if (obj.Locked) return;
                Execute(() =>
                {
                    ModifierEvaluation.ApplyToBase(obj, modifier);
                    ClearComponentSelection();
                });
            }));
            actions.Children.Add(SmallButton("↑", () =>
            {
                if (index == 0) return;
                Execute(() =>
                {
                    obj.Modifiers.RemoveAt(index);
                    obj.Modifiers.Insert(index - 1, modifier);
                });
            }));
            actions.Children.Add(SmallButton("↓", () =>
            {
                if (index >= obj.Modifiers.Count - 1) return;
                Execute(() =>
                {
                    obj.Modifiers.RemoveAt(index);
                    obj.Modifiers.Insert(index + 1, modifier);
                });
            }));
            actions.Children.Add(SmallButton("削除", () =>
                Execute(() => obj.Modifiers.Remove(modifier))));
            card.Children.Add(actions);
            _modifierStack.Children.Add(card);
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
        if (ActiveObject is not { } obj || obj.Locked) return;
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
        if (_refreshingPanel || ActiveObject is not { } obj || obj.Locked) return;
        var name = _nameBox.Text.Trim();
        if (name.Length == 0 || name == obj.Name) return;
        Execute(() => obj.Name = _scene.UniqueName(name));
    }

    private void ShowMaterialColorPicker()
    {
        if (SelectedMaterial is not { } material) return;
        var picker = new ColorPicker
        {
            Color = Color.FromArgb(255,
                (byte)(Math.Clamp(material.R, 0, 1) * 255),
                (byte)(Math.Clamp(material.G, 0, 1) * 255),
                (byte)(Math.Clamp(material.B, 0, 1) * 255)),
            IsAlphaEnabled = false,
        };
        var flyout = new Flyout { Content = picker };
        picker.ColorChanged += (_, args) =>
        {
            material.R = args.NewColor.R / 255.0;
            material.G = args.NewColor.G / 255.0;
            material.B = args.NewColor.B / 255.0;
            _scene.EnsureMaterials();
            _dirty = true;
            RefreshProperties();
            RenderViewport();
            UpdateTitle();
        };
        flyout.ShowAt(_materialSwatch);
    }

    private void UpdateStatus(string? message = null)
    {
        SyncToolSettings();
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
        var viewLabel = _quadView ? "QuadView" : ViewLabel(_activeView);
        _statusText.Text = message ??
            $"{viewLabel} / {modeLabel} / {toolLabel}{axisLabel} / 選択: {_selectedObjects.Count}オブジェクト" +
            " | Space:QuadView切替 Alt+LMB:回転 Alt+MMB:パン Alt+RMB/ホイール:ズーム F:選択にフォーカス";
    }
}

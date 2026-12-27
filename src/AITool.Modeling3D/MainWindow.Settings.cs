using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace AITool.Modeling3D;

public sealed partial class MainWindow
{
    private Window? _settingsWindow;

    /// <summary>
    /// Settings window (設定 menu): two panes, category list on the
    /// left and the selected category's items on the right.
    /// </summary>
    private void OpenSettings()
    {
        if (_settingsWindow != null)
        {
            _settingsWindow.Activate();
            return;
        }

        var historyBox = new NumberBox
        {
            Header = "ヒストリーの保持数",
            Value = _settings.HistoryCapacity,
            Minimum = 1,
            Maximum = 1000,
            SmallChange = 1,
            LargeChange = 10,
            SpinButtonPlacementMode =
                NumberBoxSpinButtonPlacementMode.Inline,
            Width = 220,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        HideClearButton(historyBox);

        var historyPage = new StackPanel { Spacing = 8, Padding = new Thickness(16) };
        historyPage.Children.Add(SectionHeader("ヒストリー"));
        historyPage.Children.Add(historyBox);
        historyPage.Children.Add(new TextBlock
        {
            Text = "Undoで戻れる状態の最大数です（1〜1000）。" +
                   "減らすと古いヒストリーから削除されます。",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
        });

        var fbxScaleBox = new NumberBox
        {
            Header = "スケール倍率",
            Value = _settings.FbxExportScale,
            Minimum = 0.0001,
            Maximum = 10000,
            SmallChange = 0.1,
            SpinButtonPlacementMode =
                NumberBoxSpinButtonPlacementMode.Inline,
            Width = 220,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        HideClearButton(fbxScaleBox);
        var fbxModifiersToggle = new ToggleSwitch
        {
            Header = "モディファイアを適用",
            IsOn = _settings.FbxApplyModifiers,
        };
        var fbxHiddenToggle = new ToggleSwitch
        {
            Header = "非表示オブジェクトを含める",
            IsOn = _settings.FbxIncludeHiddenObjects,
        };
        var fbxTriangulateToggle = new ToggleSwitch
        {
            Header = "三角化して書き出す",
            IsOn = _settings.FbxTriangulate,
        };
        var fbxPage = new StackPanel
        {
            Spacing = 8,
            Padding = new Thickness(16),
        };
        fbxPage.Children.Add(SectionHeader("FBXエクスポート"));
        fbxPage.Children.Add(fbxScaleBox);
        fbxPage.Children.Add(new TextBlock
        {
            Text = "頂点とオブジェクト位置に掛ける倍率です（1 = メートルそのまま）。",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
        });
        fbxPage.Children.Add(fbxModifiersToggle);
        fbxPage.Children.Add(fbxHiddenToggle);
        fbxPage.Children.Add(fbxTriangulateToggle);

        var pages = new Dictionary<string, UIElement>
        {
            ["ヒストリー"] = historyPage,
            ["FBXエクスポート"] = fbxPage,
        };

        var nav = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            Background = new SolidColorBrush(
                Microsoft.UI.Colors.Transparent),
            Padding = new Thickness(8),
        };
        foreach (var category in pages.Keys)
            nav.Items.Add(new ListViewItem { Content = category });
        nav.SelectedIndex = 0;

        var pageHost = new Grid();
        foreach (var page in pages.Values)
        {
            page.Visibility = Visibility.Collapsed;
            pageHost.Children.Add(page);
        }
        historyPage.Visibility = Visibility.Visible;
        nav.SelectionChanged += (_, _) =>
        {
            if (nav.SelectedItem is not ListViewItem { Content: string name })
                return;
            foreach (var (category, page) in pages)
                page.Visibility = category == name
                    ? Visibility.Visible : Visibility.Collapsed;
        };

        var saveButton = new Button
        {
            Content = "保存",
            Style = FluentTheme.AccentButtonStyle,
            MinWidth = 96,
        };
        var closeButton = new Button { Content = "閉じる", MinWidth = 96 };
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Padding = new Thickness(16, 8, 16, 16),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        footer.Children.Add(saveButton);
        footer.Children.Add(closeButton);

        var root = new Grid
        {
            RequestedTheme = ElementTheme.Default,
        };
        root.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(180) });
        root.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition
            { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition
            { Height = GridLength.Auto });
        var navBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = nav,
        };
        void ApplySettingsTheme()
        {
            var dark = root.ActualTheme == ElementTheme.Dark;
            navBorder.Background = FluentTheme.PanelBackground(dark);
            navBorder.BorderBrush = FluentTheme.CardStroke(dark);
        }
        root.ActualThemeChanged += (_, _) => ApplySettingsTheme();
        Grid.SetColumn(navBorder, 0);
        Grid.SetRowSpan(navBorder, 2);
        root.Children.Add(navBorder);
        var scroller = new ScrollViewer { Content = pageHost };
        Grid.SetColumn(scroller, 1);
        Grid.SetRow(scroller, 0);
        root.Children.Add(scroller);
        Grid.SetColumn(footer, 1);
        Grid.SetRow(footer, 1);
        root.Children.Add(footer);

        var window = new Window
        {
            Title = "設定 - AITool 3DModeling",
            SystemBackdrop = new MicaBackdrop(),
            Content = root,
        };
        window.AppWindow.Resize(new SizeInt32(720, 520));
        saveButton.Click += (_, _) =>
        {
            if (double.IsNaN(historyBox.Value)) return;
            _settings.HistoryCapacity =
                Math.Clamp((int)Math.Round(historyBox.Value), 1, 1000);
            if (!double.IsNaN(fbxScaleBox.Value) && fbxScaleBox.Value > 0)
                _settings.FbxExportScale = fbxScaleBox.Value;
            _settings.FbxApplyModifiers = fbxModifiersToggle.IsOn;
            _settings.FbxIncludeHiddenObjects = fbxHiddenToggle.IsOn;
            _settings.FbxTriangulate = fbxTriangulateToggle.IsOn;
            _settings.Save();
            _history.Capacity = _settings.HistoryCapacity;
            RefreshHistory();
            UpdateStatus("設定を保存しました");
            window.Close();
        };
        closeButton.Click += (_, _) => window.Close();
        window.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow = window;
        ApplySettingsTheme();
        window.Activate();
    }
}

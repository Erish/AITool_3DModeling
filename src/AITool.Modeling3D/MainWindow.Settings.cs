using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AITool.Modeling3D;

public sealed partial class MainWindow
{
    /// <summary>Settings screen (設定 menu). Items apply on 保存.</summary>
    private async Task ShowSettingsAsync()
    {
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

        var content = new StackPanel { Spacing = 8, MinWidth = 320 };
        content.Children.Add(SectionHeader("ヒストリー"));
        content.Children.Add(historyBox);
        content.Children.Add(new TextBlock
        {
            Text = "Undoで戻れる状態の最大数です（1〜1000）。" +
                   "減らすと古いヒストリーから削除されます。",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
        });

        var dialog = new ContentDialog
        {
            Title = "設定",
            Content = content,
            PrimaryButtonText = "保存",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = _root.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (double.IsNaN(historyBox.Value)) return;

        _settings.HistoryCapacity =
            Math.Clamp((int)Math.Round(historyBox.Value), 1, 1000);
        _settings.Save();
        _history.Capacity = _settings.HistoryCapacity;
        RefreshHistory();
        UpdateStatus(
            $"設定を保存しました（ヒストリー保持数: {_settings.HistoryCapacity}）");
    }
}

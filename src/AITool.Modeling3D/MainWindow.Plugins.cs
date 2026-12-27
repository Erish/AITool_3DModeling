using System.Diagnostics;
using AITool.Modeling3D.Core;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace AITool.Modeling3D;

/// <summary>
/// Python plugin integration: .py files in the plugins folder are loaded
/// at startup (IronPython, embedded); operators they register appear in
/// the プラグイン menu and run inside the undo history.
/// </summary>
public sealed partial class MainWindow
{
    private PluginHost? _pluginHost;
    private MenuBarItem? _pluginMenu;

    private static string PluginDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AITool.Modeling3D", "plugins");

    private PluginHost PluginHost => _pluginHost ??= new PluginHost(
        () => new PluginApi(
            () => _scene,
            () => ActiveObject,
            () => SelectedObjects,
            obj =>
            {
                _selectedObjects.Clear();
                _selectedObjects.Add(obj.Id);
                _activeObjectId = obj.Id;
            },
            message => UpdateStatus(message)),
        message => UpdateStatus(message));

    private MenuBarItem BuildPluginMenu()
    {
        _pluginMenu = new MenuBarItem { Title = "プラグイン" };
        ReloadPlugins();
        return _pluginMenu;
    }

    private void ReloadPlugins()
    {
        if (_pluginMenu == null) return;
        try
        {
            Directory.CreateDirectory(PluginDirectory);
            WriteSamplePluginIfEmpty();
            PluginHost.LoadDirectory(PluginDirectory);
            // Also load plugins shipped next to the executable.
            var local = Path.Combine(AppContext.BaseDirectory, "plugins");
            if (Directory.Exists(local) &&
                !string.Equals(local, PluginDirectory,
                    StringComparison.OrdinalIgnoreCase))
            {
                foreach (var file in Directory.GetFiles(local, "*.py")
                             .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    PluginHost.LoadFile(file);
                }
            }
        }
        catch (Exception ex)
        {
            UpdateStatus($"プラグインの読み込みに失敗しました: {ex.Message}");
        }

        _pluginMenu.Items.Clear();
        foreach (var op in PluginHost.Operators)
        {
            var captured = op;
            _pluginMenu.Items.Add(MenuItem(captured.Label,
                () => RunPluginOperator(captured)));
        }
        if (PluginHost.Operators.Count > 0)
            _pluginMenu.Items.Add(new MenuFlyoutSeparator());
        _pluginMenu.Items.Add(MenuItem("スクリプトを実行...",
            () => _ = RunPluginScriptAsync()));
        _pluginMenu.Items.Add(MenuItem("プラグインを再読み込み", () =>
        {
            ReloadPlugins();
            UpdateStatus(
                $"プラグインを再読み込みしました: {PluginHost.Operators.Count}件の" +
                $"オペレーター" +
                (PluginHost.Errors.Count > 0
                    ? $"（エラー {PluginHost.Errors.Count}件）" : ""));
        }));
        _pluginMenu.Items.Add(MenuItem("プラグインフォルダを開く",
            OpenPluginFolder));
    }

    private void RunPluginOperator(PluginHost.Operator op)
    {
        try
        {
            Execute(() => PluginHost.RunOperator(op));
            UpdateStatus($"プラグインを実行しました: {op.Label}");
        }
        catch
        {
            // Error already reported to the status bar by the host;
            // partial changes can be undone (Ctrl+Z).
            RefreshAll();
        }
    }

    private async Task RunPluginScriptAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add(".py");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;
        var operatorsBefore = PluginHost.Operators.Count;
        var ok = false;
        Execute(() => ok = PluginHost.LoadFile(file.Path));
        // A script may register new operators; refresh the menu.
        if (PluginHost.Operators.Count != operatorsBefore) ReloadPluginMenuOnly();
        UpdateStatus(ok
            ? $"スクリプトを実行しました: {file.Name}"
            : $"スクリプトでエラーが発生しました: {file.Name}");
    }

    private void ReloadPluginMenuOnly()
    {
        // Rebuild menu items without reloading plugin files.
        if (_pluginMenu == null) return;
        var operators = PluginHost.Operators.ToList();
        _pluginMenu.Items.Clear();
        foreach (var op in operators)
        {
            var captured = op;
            _pluginMenu.Items.Add(MenuItem(captured.Label,
                () => RunPluginOperator(captured)));
        }
        if (operators.Count > 0)
            _pluginMenu.Items.Add(new MenuFlyoutSeparator());
        _pluginMenu.Items.Add(MenuItem("スクリプトを実行...",
            () => _ = RunPluginScriptAsync()));
        _pluginMenu.Items.Add(MenuItem("プラグインを再読み込み",
            ReloadPlugins));
        _pluginMenu.Items.Add(MenuItem("プラグインフォルダを開く",
            OpenPluginFolder));
    }

    private void OpenPluginFolder()
    {
        try
        {
            Directory.CreateDirectory(PluginDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", PluginDirectory)
                { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            UpdateStatus($"フォルダを開けませんでした: {ex.Message}");
        }
    }

    private static void WriteSamplePluginIfEmpty()
    {
        if (Directory.GetFiles(PluginDirectory, "*.py").Length > 0) return;
        File.WriteAllText(
            Path.Combine(PluginDirectory, "sample_ring.py"),
            """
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
            """);
    }
}

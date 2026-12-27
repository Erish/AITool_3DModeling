using System.Text.Json;

namespace AITool.Modeling3D;

/// <summary>
/// App settings persisted to
/// %LocalAppData%\AITool.Modeling3D\settings.json.
/// </summary>
public sealed class AppSettings
{
    /// <summary>How many undo states the history keeps.</summary>
    public int HistoryCapacity { get; set; } = 60;

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AITool.Modeling3D", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(
                    File.ReadAllText(SettingsPath));
                if (loaded != null)
                {
                    loaded.HistoryCapacity =
                        Math.Clamp(loaded.HistoryCapacity, 1, 1000);
                    return loaded;
                }
            }
        }
        catch
        {
            // Corrupt settings fall back to defaults.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Settings persistence is best-effort.
        }
    }
}

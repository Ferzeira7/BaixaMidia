using System.IO;
using System.Text.Json;

namespace BaixaMidia.Windows.Services;

public sealed class HistoryEntry
{
    public string FilePath { get; set; } = "";
    public string Title { get; set; } = "";
    public string Kind { get; set; } = "";
    public DateTime Date { get; set; }
}

/// <summary>Preferências do usuário salvas em %LOCALAPPDATA%\BaixaMidia\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static string SettingsPath => Path.Combine(ToolManager.AppDataDirectory, "settings.json");

    public string? OutputFolder { get; set; }
    public string? CookiesFile { get; set; }
    public string? PreferredCookieBrowser { get; set; }
    public bool PreferCompatibleVideo { get; set; } = true;
    public bool OpenFolderWhenDone { get; set; }
    public DateTime LastEngineUpdateCheck { get; set; }
    public List<HistoryEntry> History { get; set; } = [];

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath)) ?? new AppSettings();
        }
        catch { }

        // Migração das preferências da versão anterior (arquivos .txt separados).
        var settings = new AppSettings();
        try
        {
            var oldCookies = Path.Combine(ToolManager.AppDataDirectory, "cookies-path.txt");
            if (File.Exists(oldCookies)) settings.CookiesFile = File.ReadAllText(oldCookies).Trim() is { Length: > 0 } c ? c : null;
            var oldBrowser = Path.Combine(ToolManager.AppDataDirectory, "youtube-browser.txt");
            if (File.Exists(oldBrowser)) settings.PreferredCookieBrowser = File.ReadAllText(oldBrowser).Trim() is { Length: > 0 } b ? b : null;
        }
        catch { }
        return settings;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(ToolManager.AppDataDirectory);
            var temp = SettingsPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(temp, SettingsPath, true);
        }
        catch { }
    }

    public void AddHistory(HistoryEntry entry)
    {
        History.RemoveAll(h => string.Equals(h.FilePath, entry.FilePath, StringComparison.OrdinalIgnoreCase));
        History.Insert(0, entry);
        if (History.Count > 30) History.RemoveRange(30, History.Count - 30);
        Save();
    }
}

using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace SwapLR;

public sealed class Settings
{
    public string? SpeakerId { get; set; }
    public string? RelayId { get; set; }
    public string Language { get; set; } = "en";
    public bool Swap { get; set; } = true;
    public bool Exclusive { get; set; } = true;
    public bool Active { get; set; }
    public bool HintShown { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool Advanced { get; set; }

    static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SwapLR");
    static readonly string FilePath = Path.Combine(Folder, "settings.json");
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); }
        catch (Exception) { return new Settings(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception) { }
    }

    public static bool Autostart
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("SwapLR") != null;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("SwapLR", $"\"{Environment.ProcessPath}\" --tray");
            else key.DeleteValue("SwapLR", false);
        }
    }

    /// <summary>Si l'exécutable a été déplacé, le lancement automatique doit pointer vers le nouvel endroit.</summary>
    public static void RefreshAutostartPath()
    {
        try { if (Autostart) Autostart = true; } catch (Exception) { }
    }
}

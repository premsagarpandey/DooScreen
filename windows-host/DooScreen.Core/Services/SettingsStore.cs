using System.Text.Json;
using DooScreen.Core.Models;
using DooScreen.Core.Protocol;

namespace DooScreen.Core.Services;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string SettingsPath { get; }

    public SettingsStore(string? settingsPath = null)
    {
        SettingsPath = settingsPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DooScreen", "settings.json");
    }

    public HostSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
                return Normalize(new HostSettings());

            string json = File.ReadAllText(SettingsPath);
            var settings = JsonSerializer.Deserialize<HostSettings>(json, JsonOptions);
            return Normalize(settings ?? new HostSettings());
        }
        catch
        {
            return Normalize(new HostSettings());
        }
    }

    public void Save(HostSettings settings)
    {
        var normalized = Normalize(settings.Clone());
        string? dir = Path.GetDirectoryName(SettingsPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(normalized, JsonOptions));
        File.Move(temp, SettingsPath, overwrite: true);
    }

    public static HostSettings Normalize(HostSettings s)
    {
        s.CustomWidth = Math.Clamp(s.CustomWidth, 640, 3840);
        s.CustomHeight = Math.Clamp(s.CustomHeight, 360, 2160);
        s.CustomWidth -= s.CustomWidth % 2;
        s.CustomHeight -= s.CustomHeight % 2;
        s.CustomFps = Math.Clamp(s.CustomFps, 15, 60);
        if (s.LoopbackPort < 1024 || s.LoopbackPort > 65535)
            s.LoopbackPort = ProtocolConstants.DefaultLoopbackPort;
        return s;
    }
}

using System.IO;
using System.Text.Json;

namespace ScreenPano;

public sealed record AppSettings(HotkeyBinding Hotkey, StaticRegionMode StaticMode)
{
    public static AppSettings Default { get; } = new(HotkeyBinding.Default, StaticRegionMode.KeepStaticFrame);
}

internal static class SettingsStore
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenPano",
        "settings.json");

    public static AppSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return AppSettings.Default;
            }

            var json = File.ReadAllText(SettingsPath);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Hotkey", out _))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(json);
                return settings is null
                    ? AppSettings.Default
                    : settings with { Hotkey = settings.Hotkey ?? HotkeyBinding.Default };
            }

            var legacyHotkey = JsonSerializer.Deserialize<HotkeyBinding>(json);
            return new AppSettings(legacyHotkey ?? HotkeyBinding.Default, StaticRegionMode.KeepStaticFrame);
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("ScreenPano settings could not be read.", exception);
        }
    }

    public static void SaveSettings(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("ScreenPano settings could not be saved.", exception);
        }
    }

    public static HotkeyBinding LoadHotkey() => LoadSettings().Hotkey;

    public static void SaveHotkey(HotkeyBinding binding)
    {
        var current = LoadSettings();
        SaveSettings(current with { Hotkey = binding });
    }
}

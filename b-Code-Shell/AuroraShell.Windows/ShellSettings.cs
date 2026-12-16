using System.Text.Json;
using Microsoft.Win32;

namespace AuroraShell;

internal sealed class ShellSettings
{
    internal const string DefaultAddress = "http://127.0.0.1:5280/";
    private const int MinWidth = 480;
    private const int MinHeight = 320;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string Address { get; set; } = DefaultAddress;
    public int? X { get; set; }
    public int? Y { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }

    private static string SettingsFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AuroraShell",
        "shell-settings.json");

    internal static ShellSettings Load()
    {
        try
        {
            var path = SettingsFilePath;
            if (!File.Exists(path))
                return new ShellSettings();
            var loaded = JsonSerializer.Deserialize<ShellSettings>(File.ReadAllText(path));
            if (loaded == null)
                return new ShellSettings();
            loaded.Address = Normalize(loaded.Address) ?? DefaultAddress;
            return loaded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new ShellSettings();
        }
    }

    internal void Save()
    {
        try
        {
            var path = SettingsFilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static string? Normalize(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0)
            return null;
        if (!value.Contains("://", StringComparison.Ordinal))
            value = "http://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return null;
        return uri.AbsoluteUri.EndsWith('/') ? uri.AbsoluteUri : uri.AbsoluteUri + "/";
    }

    internal static bool IsDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch
        {
            return false;
        }
    }

    internal Rectangle? TryReadBounds()
    {
        if (X is not { } x || Y is not { } y || Width is not { } width || Height is not { } height)
            return null;
        if (width < MinWidth || height < MinHeight)
            return null;
        var candidate = new Rectangle(x, y, width, height);
        return Screen.AllScreens.Any(screen => screen.WorkingArea.IntersectsWith(candidate))
            ? candidate
            : null;
    }

    internal void RecordBounds(Rectangle bounds)
    {
        if (bounds.Width < MinWidth || bounds.Height < MinHeight)
            return;
        X = bounds.X;
        Y = bounds.Y;
        Width = bounds.Width;
        Height = bounds.Height;
    }
}

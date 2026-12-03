using System.Globalization;
using System.Resources;
using System.Text.Json;

namespace TrafficLight;

internal enum ButtonOrder { Windows, Mac, CloseZoomMinimize }

internal sealed record CaptionDesign(int Diameter = 14, int Gap = 13, int Horizontal = 0, int Vertical = 0,
    ButtonOrder Order = ButtonOrder.Windows)
{
    public static CaptionDesign Default { get; } = new();
    public static CaptionDesign Wide { get; } = new(Gap: 20);
    public static CaptionDesign Original { get; } = new(Gap: 8, Order: ButtonOrder.Mac);

    public CaptionDesign Normalize() => new(Math.Clamp(Diameter, 8, 24), Math.Clamp(Gap, 2, 32),
        Math.Clamp(Horizontal, -28, 28), Math.Clamp(Vertical, -16, 16),
        Enum.IsDefined(Order) ? Order : ButtonOrder.Windows);
}

internal sealed record Preferences
{
    public CaptionDesign Design { get; init; } = CaptionDesign.Default;
    public string Language { get; init; } = "auto";
    public string Allow { get; init; } = "";
    public string Exclude { get; init; } = "";
    public bool AllowOnly { get; init; }
    public bool Enabled { get; init; } = true;

    private static string SettingsFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WindowsTrafficLight.Preview", "settings.json");

    private Preferences Normalize() => this with
    {
        Design = (Design ?? CaptionDesign.Default).Normalize(),
        Language = Language is "ko" or "en" ? Language : "auto",
        Allow = CanonicalNames(Allow),
        Exclude = CanonicalNames(Exclude),
    };

    public static bool TryLoad(out Preferences settings) => TryLoad(SettingsFile, out settings);

    internal static bool TryLoad(string file, out Preferences settings)
    {
        try
        {
            settings = (JsonSerializer.Deserialize<Preferences>(File.ReadAllText(file))
                ?? throw new JsonException()).Normalize();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            settings = new();
            return error is FileNotFoundException or DirectoryNotFoundException;
        }
    }

    public void Save() => Save(SettingsFile);

    internal void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string pending = file + ".tmp";
        File.WriteAllText(pending, JsonSerializer.Serialize(Normalize(), new JsonSerializerOptions { WriteIndented = true }));
        File.Move(pending, file, overwrite: true);
    }

    public static HashSet<string> ProcessNames(string? input) => new(
        (input ?? "").Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(name => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name)
            .Where(name => name.Length > 0),
        StringComparer.OrdinalIgnoreCase);

    private static string CanonicalNames(string? input) => string.Join(", ", ProcessNames(input));
}

internal static class Texts
{
    public const string Product = "Windows TrafficLight";
    public static string Version => typeof(Texts).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    private static readonly ResourceManager Strings = new("TrafficLight.Strings", typeof(Texts).Assembly);
    public static CultureInfo CultureFor(string language) => language == "auto"
        ? CultureInfo.InstalledUICulture
        : CultureInfo.GetCultureInfo(language);

    public static string Get(string key, CultureInfo? culture = null) =>
        Strings.GetString(key, culture ?? CultureInfo.CurrentUICulture) ?? key;
}

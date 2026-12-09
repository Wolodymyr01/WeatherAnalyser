using System.Text.Json;

namespace WeatherAnalyser.Core;

public sealed record UserPreferences(bool Dark, City[] RecentCities, string[]? CollapsedCountries = null, string? Language = null,
    string? Provider = null);

public sealed class PreferencesStore(string root)
{
    private readonly string path = Path.Combine(root, "preferences.json");

    public UserPreferences Read()
    {
        try { return JsonSerializer.Deserialize<UserPreferences>(File.ReadAllText(path)) is { RecentCities: not null } saved
            ? saved : new(false, []); }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return new(false, []);
        }
    }

    public void Save(UserPreferences preferences)
    {
        Directory.CreateDirectory(root);
        WeatherCache.WriteAtomically(path, stream => JsonSerializer.Serialize(stream, preferences));
    }
}

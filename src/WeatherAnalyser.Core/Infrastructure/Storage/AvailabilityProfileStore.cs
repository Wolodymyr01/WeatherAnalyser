using System.Text.Json;
using System.Text.Json.Serialization;
using WeatherAnalyser.Core.ClothingAdvisor.Availability;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

namespace WeatherAnalyser.Core;

/// <summary>Offline storage for named clothing availability profiles.</summary>
public static class AvailabilityProfileStore
{
    public const int CurrentSchemaVersion = 1;
    private const long MaxFileBytes = 2L * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        MaxDepth = 32,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private sealed record FileContents(int SchemaVersion, IReadOnlyList<ClothingAvailabilityProfile> Profiles);

    public static void Save(string path, IReadOnlyList<ClothingAvailabilityProfile> profiles, ModularGarmentCatalog catalog)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var validated = ValidateAndMigrate(profiles, catalog);
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        WeatherCache.WriteAtomically(fullPath, stream =>
        {
            JsonSerializer.Serialize(stream, new FileContents(CurrentSchemaVersion, validated), Options);
            if (stream.Length > MaxFileBytes)
                throw new InvalidDataException("The availability profile file exceeds the supported size.");
        });
    }

    public static IReadOnlyList<ClothingAvailabilityProfile> Read(string path, ModularGarmentCatalog catalog)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(catalog);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var bounded = new BoundedReadStream(file, MaxFileBytes);
        try
        {
            var contents = JsonSerializer.Deserialize<FileContents>(bounded, Options);
            if (contents?.SchemaVersion != CurrentSchemaVersion)
                throw new InvalidDataException($"Unsupported availability profile schema '{contents?.SchemaVersion}'.");
            return ValidateAndMigrate(contents.Profiles, catalog);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            throw new InvalidDataException("Invalid availability profile file.", exception);
        }
    }

    private static IReadOnlyList<ClothingAvailabilityProfile> ValidateAndMigrate(
        IReadOnlyList<ClothingAvailabilityProfile>? profiles, ModularGarmentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (profiles is null || profiles.Any(profile => profile is null) ||
            profiles.Select(profile => profile.Rules.Id).Distinct(StringComparer.Ordinal).Count() != profiles.Count)
            throw new InvalidDataException("Availability profile IDs must be unique.");
        return Array.AsReadOnly(profiles.OrderBy(profile => profile.Rules.Id, StringComparer.Ordinal)
            .Select(profile => profile.MigrateTo(catalog)).ToArray());
    }
}

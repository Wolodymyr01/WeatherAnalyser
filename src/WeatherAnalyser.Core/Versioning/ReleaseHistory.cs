using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WeatherAnalyser.Core;

public enum ChangelogCategory
{
    Added,
    Changed,
    Fixed,
    Technical
}

public sealed record ChangelogCategories(
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Changed,
    IReadOnlyList<string> Fixed,
    IReadOnlyList<string> Technical)
{
    public static ChangelogCategories Empty { get; } = new([], [], [], []);

    public bool IsEmpty => Added.Count == 0 && Changed.Count == 0 && Fixed.Count == 0 && Technical.Count == 0;

    public IReadOnlyList<string> ForCategory(ChangelogCategory category) => category switch
    {
        ChangelogCategory.Added => Added,
        ChangelogCategory.Changed => Changed,
        ChangelogCategory.Fixed => Fixed,
        ChangelogCategory.Technical => Technical,
        _ => []
    };
}

public sealed record ReleaseHistoryEntry(
    string Version,
    string TagName,
    string? CommitSha,
    DateTimeOffset? ReleasedUtc,
    ChangelogCategories Categories);

public sealed record ReleaseHistoryDocument(
    int SchemaVersion,
    string GeneratedForVersion,
    string? CommitSha,
    IReadOnlyList<ReleaseHistoryEntry> Releases)
{
    public const int CurrentSchemaVersion = 1;
}

/// <summary>
/// Strict parser, validator, aggregator, and offline store for changelog fragments and release history (Issues #214, #215).
/// </summary>
public static class ReleaseHistoryStore
{
    public const string DefaultFileName = "release-history.json";

    public static readonly ChangelogCategory[] OrderedCategories =
    [
        ChangelogCategory.Added,
        ChangelogCategory.Changed,
        ChangelogCategory.Fixed,
        ChangelogCategory.Technical
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static ChangelogCategories ParseFragment(string markdown, string sourceName = "fragment")
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var buckets = new Dictionary<ChangelogCategory, List<string>>
        {
            [ChangelogCategory.Added] = [],
            [ChangelogCategory.Changed] = [],
            [ChangelogCategory.Fixed] = [],
            [ChangelogCategory.Technical] = []
        };
        var seenPerCategory = new Dictionary<ChangelogCategory, HashSet<string>>
        {
            [ChangelogCategory.Added] = new(StringComparer.OrdinalIgnoreCase),
            [ChangelogCategory.Changed] = new(StringComparer.OrdinalIgnoreCase),
            [ChangelogCategory.Fixed] = new(StringComparer.OrdinalIgnoreCase),
            [ChangelogCategory.Technical] = new(StringComparer.OrdinalIgnoreCase)
        };

        ChangelogCategory? current = null;
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var raw = lines[i];
            var trimmed = raw.Trim();
            if (trimmed.Length == 0) continue;

            if (trimmed.StartsWith("## ", StringComparison.Ordinal))
            {
                var heading = trimmed[3..].Trim();
                current = heading switch
                {
                    "Added" => ChangelogCategory.Added,
                    "Changed" => ChangelogCategory.Changed,
                    "Fixed" => ChangelogCategory.Fixed,
                    "Technical" => ChangelogCategory.Technical,
                    _ => throw new FormatException(
                        $"{sourceName}:{i + 1}: Unsupported changelog category '## {heading}'. Allowed: Added, Changed, Fixed, Technical.")
                };
                continue;
            }

            if (trimmed.StartsWith("#", StringComparison.Ordinal))
            {
                throw new FormatException(
                    $"{sourceName}:{i + 1}: Only level-2 category headings ('## Added', '## Changed', '## Fixed', '## Technical') are allowed.");
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                if (current is null)
                {
                    throw new FormatException(
                        $"{sourceName}:{i + 1}: Bullet item appears before any category heading.");
                }
                var text = trimmed[2..].Trim();
                if (text.Length == 0)
                {
                    throw new FormatException($"{sourceName}:{i + 1}: Empty bullet item.");
                }
                if (!seenPerCategory[current.Value].Add(text))
                {
                    throw new FormatException(
                        $"{sourceName}:{i + 1}: Duplicate changelog entry under '{current.Value}': '{text}'.");
                }
                buckets[current.Value].Add(text);
                continue;
            }

            throw new FormatException(
                $"{sourceName}:{i + 1}: Unexpected line '{trimmed}'. Expected a category heading ('## ...') or bullet item ('- ...').");
        }

        var result = new ChangelogCategories(
            buckets[ChangelogCategory.Added],
            buckets[ChangelogCategory.Changed],
            buckets[ChangelogCategory.Fixed],
            buckets[ChangelogCategory.Technical]);

        if (result.IsEmpty)
            throw new FormatException($"{sourceName}: Changelog fragment must contain at least one bullet entry.");

        return result;
    }

    public static ChangelogCategories MergeFragments(IEnumerable<(string SourceName, string Markdown)> fragments)
    {
        var buckets = new Dictionary<ChangelogCategory, List<string>>
        {
            [ChangelogCategory.Added] = [],
            [ChangelogCategory.Changed] = [],
            [ChangelogCategory.Fixed] = [],
            [ChangelogCategory.Technical] = []
        };
        var seen = new Dictionary<ChangelogCategory, HashSet<string>>
        {
            [ChangelogCategory.Added] = new(StringComparer.OrdinalIgnoreCase),
            [ChangelogCategory.Changed] = new(StringComparer.OrdinalIgnoreCase),
            [ChangelogCategory.Fixed] = new(StringComparer.OrdinalIgnoreCase),
            [ChangelogCategory.Technical] = new(StringComparer.OrdinalIgnoreCase)
        };

        foreach (var (sourceName, markdown) in (fragments ?? []).OrderBy(f => f.SourceName, StringComparer.OrdinalIgnoreCase))
        {
            var parsed = ParseFragment(markdown, sourceName);
            foreach (var category in OrderedCategories)
            {
                foreach (var entry in parsed.ForCategory(category))
                {
                    if (seen[category].Add(entry))
                        buckets[category].Add(entry);
                }
            }
        }

        return new ChangelogCategories(
            buckets[ChangelogCategory.Added],
            buckets[ChangelogCategory.Changed],
            buckets[ChangelogCategory.Fixed],
            buckets[ChangelogCategory.Technical]);
    }

    public static string RenderReleaseNotesMarkdown(ReleaseHistoryEntry release)
    {
        ArgumentNullException.ThrowIfNull(release);
        var sb = new StringBuilder();
        var dateSuffix = release.ReleasedUtc is { } dt
            ? $" ({dt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})"
            : "";
        sb.Append("## ").Append(release.TagName).AppendLine(dateSuffix);
        if (!string.IsNullOrWhiteSpace(release.CommitSha))
        {
            var shortSha = release.CommitSha.Length > 7 ? release.CommitSha[..7] : release.CommitSha;
            sb.AppendLine();
            sb.Append("Commit: `").Append(shortSha).AppendLine("`");
        }

        if (release.Categories.IsEmpty)
        {
            sb.AppendLine();
            sb.AppendLine("_No user-facing changelog entries recorded for this release._");
            return sb.ToString();
        }

        foreach (var category in OrderedCategories)
        {
            var items = release.Categories.ForCategory(category);
            if (items.Count == 0) continue;
            sb.AppendLine();
            sb.Append("### ").AppendLine(category.ToString());
            foreach (var item in items)
                sb.Append("- ").AppendLine(item);
        }

        return sb.ToString();
    }

    public static string SerializeJson(ReleaseHistoryDocument document) =>
        JsonSerializer.Serialize(document, JsonOptions);

    public static ReleaseHistoryDocument? TryDeserializeJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var doc = JsonSerializer.Deserialize<ReleaseHistoryDocument>(json, JsonOptions);
            if (doc is null || doc.SchemaVersion <= 0 || doc.Releases is null) return null;
            return doc;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static ReleaseHistoryDocument? TryLoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            return TryDeserializeJson(File.ReadAllText(path, Encoding.UTF8));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static ReleaseHistoryDocument? TryLoadFromApplicationDirectory()
    {
        var baseDir = AppContext.BaseDirectory;
        var direct = Path.Combine(baseDir, DefaultFileName);
        if (File.Exists(direct)) return TryLoadFromFile(direct);
        var assets = Path.Combine(baseDir, "Assets", DefaultFileName);
        return TryLoadFromFile(assets);
    }
}

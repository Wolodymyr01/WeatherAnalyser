using System.Globalization;
using System.Text.RegularExpressions;

namespace WeatherAnalyser.Core;

public enum VersionResolutionKind
{
    InitialRelease,
    MinorIncrement,
    MajorReset,
    ExistingTag
}

public sealed record PublishedReleaseTag(
    string TagName,
    int Major,
    int Minor,
    int Patch,
    string CommitSha);

public sealed record ResolvedReleaseVersion(
    string PublicVersion,
    string TagName,
    int Major,
    int Minor,
    int Patch,
    string MsiProductVersion,
    string AssemblyVersion,
    string CommitSha,
    string ShortSha,
    string? PreviousTag,
    string? PreviousCommitSha,
    VersionResolutionKind Kind);

/// <summary>
/// Deterministic release version resolver for automated master releases (Issue #212).
/// Combines owner-controlled ProductMajorVersion with published SemVer tags (vMAJOR.MINOR.PATCH)
/// while enforcing Windows Installer ProductVersion bounds and idempotent reruns.
/// </summary>
public static partial class ReleaseVersionResolver
{
    public const int MinMajorVersion = 1;
    public const int MaxMajorVersion = 254; // MSI major = Major + 1 <= 255
    public const int MaxMinorVersion = 255; // Windows Installer minor field upper bound
    public const int MaxPatchVersion = 65535; // Windows Installer build/patch field upper bound

    [GeneratedRegex(@"^v(?<major>0|[1-9][0-9]*)\.(?<minor>0|[1-9][0-9]*)\.(?<patch>0|[1-9][0-9]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseTagRegex();

    [GeneratedRegex(@"^[0-9a-fA-F]{7,40}$", RegexOptions.CultureInvariant)]
    private static partial Regex CommitShaRegex();

    public static bool TryParseReleaseTag(string? tagName, out int major, out int minor, out int patch)
    {
        major = minor = patch = 0;
        if (string.IsNullOrWhiteSpace(tagName)) return false;
        var match = ReleaseTagRegex().Match(tagName.Trim());
        if (!match.Success) return false;
        if (!int.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out major) ||
            !int.TryParse(match.Groups["minor"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out minor) ||
            !int.TryParse(match.Groups["patch"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out patch))
        {
            return false;
        }
        return major >= MinMajorVersion;
    }

    public static void ValidateBounds(int major, int minor, int patch)
    {
        if (major < MinMajorVersion || major > MaxMajorVersion)
            throw new ArgumentOutOfRangeException(nameof(major), major,
                $"Major version must be between {MinMajorVersion} and {MaxMajorVersion} so MSI ProductVersion stays within 2..255.");
        if (minor < 0 || minor > MaxMinorVersion)
            throw new ArgumentOutOfRangeException(nameof(minor), minor,
                $"Minor version {minor} exceeds the Windows Installer upper bound of {MaxMinorVersion}. Bump ProductMajorVersion to reset minor to 0.");
        if (patch < 0 || patch > MaxPatchVersion)
            throw new ArgumentOutOfRangeException(nameof(patch), patch,
                $"Patch version must be between 0 and {MaxPatchVersion}.");
    }

    public static ResolvedReleaseVersion Resolve(
        int configuredMajor,
        string targetCommitSha,
        IEnumerable<PublishedReleaseTag> publishedTags)
    {
        ValidateBounds(configuredMajor, 0, 0);
        if (string.IsNullOrWhiteSpace(targetCommitSha) || !CommitShaRegex().IsMatch(targetCommitSha.Trim()))
            throw new ArgumentException($"Invalid target commit SHA '{targetCommitSha}'.", nameof(targetCommitSha));

        var normalizedSha = targetCommitSha.Trim().ToLowerInvariant();
        var shortSha = normalizedSha[..Math.Min(7, normalizedSha.Length)];

        var validTags = (publishedTags ?? [])
            .Where(t => t is not null && TryParseReleaseTag(t.TagName, out var maj, out var min, out var pat)
                        && maj == t.Major && min == t.Minor && pat == t.Patch
                        && !string.IsNullOrWhiteSpace(t.CommitSha))
            .Select(t => t with { CommitSha = t.CommitSha.Trim().ToLowerInvariant() })
            .OrderByDescending(t => t.Major)
            .ThenByDescending(t => t.Minor)
            .ThenByDescending(t => t.Patch)
            .ThenBy(t => t.TagName, StringComparer.Ordinal)
            .ToArray();

        // 1. Idempotent rerun: if a valid release tag already points to targetCommitSha, reuse it.
        var matchingTarget = validTags
            .Where(t => string.Equals(t.CommitSha, normalizedSha, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matchingTarget.Length > 1)
        {
            var names = string.Join(", ", matchingTarget.Select(t => t.TagName));
            throw new InvalidOperationException(
                $"Ambiguous release state: multiple release tags ({names}) point to commit '{normalizedSha}'.");
        }
        if (matchingTarget.Length == 1)
        {
            var existing = matchingTarget[0];
            ValidateBounds(existing.Major, existing.Minor, existing.Patch);
            var prior = validTags.FirstOrDefault(t =>
                t.Major < existing.Major ||
                (t.Major == existing.Major && t.Minor < existing.Minor) ||
                (t.Major == existing.Major && t.Minor == existing.Minor && t.Patch < existing.Patch));
            return BuildResult(existing.Major, existing.Minor, existing.Patch, normalizedSha, shortSha,
                prior?.TagName, prior?.CommitSha, VersionResolutionKind.ExistingTag);
        }

        // 2. Initial release: no prior valid release tags.
        if (validTags.Length == 0)
        {
            return BuildResult(configuredMajor, 0, 0, normalizedSha, shortSha,
                previousTag: null, previousCommitSha: null, VersionResolutionKind.InitialRelease);
        }

        // 3. Compare configuredMajor against latest published release tag.
        var latest = validTags[0];
        if (configuredMajor < latest.Major)
        {
            throw new InvalidOperationException(
                $"Configured ProductMajorVersion ({configuredMajor}) cannot be lower than latest published release {latest.TagName} (major {latest.Major}).");
        }

        if (configuredMajor > latest.Major)
        {
            ValidateBounds(configuredMajor, 0, 0);
            return BuildResult(configuredMajor, 0, 0, normalizedSha, shortSha,
                latest.TagName, latest.CommitSha, VersionResolutionKind.MajorReset);
        }

        var nextMinor = latest.Minor + 1;
        ValidateBounds(configuredMajor, nextMinor, 0);
        return BuildResult(configuredMajor, nextMinor, 0, normalizedSha, shortSha,
            latest.TagName, latest.CommitSha, VersionResolutionKind.MinorIncrement);
    }

    private static ResolvedReleaseVersion BuildResult(
        int major,
        int minor,
        int patch,
        string commitSha,
        string shortSha,
        string? previousTag,
        string? previousCommitSha,
        VersionResolutionKind kind)
    {
        var publicVersion = string.Create(CultureInfo.InvariantCulture, $"{major}.{minor}.{patch}");
        var msiVersion = ProductVersion.ComputeMsiVersion(publicVersion);
        if (Version.Parse(msiVersion) <= ProductVersion.LegacyDevMsiVersion)
        {
            throw new InvalidOperationException(
                $"Computed MSI version '{msiVersion}' must be strictly greater than legacy development MSI '{ProductVersion.LegacyDevMsiVersion}'.");
        }
        var assemblyVersion = string.Create(CultureInfo.InvariantCulture, $"{major}.0.0.0");
        return new ResolvedReleaseVersion(
            PublicVersion: publicVersion,
            TagName: $"v{publicVersion}",
            Major: major,
            Minor: minor,
            Patch: patch,
            MsiProductVersion: msiVersion,
            AssemblyVersion: assemblyVersion,
            CommitSha: commitSha,
            ShortSha: shortSha,
            PreviousTag: previousTag,
            PreviousCommitSha: previousCommitSha,
            Kind: kind);
    }
}

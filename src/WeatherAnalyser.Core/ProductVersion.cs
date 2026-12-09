using System.Globalization;
using System.Reflection;

namespace WeatherAnalyser.Core;

/// <summary>
/// Centralized runtime version contract derived from Directory.Build.props (Issue #44).
/// Public SemVer, AssemblyVersion, MSI ProductVersion, persisted schemas, cache formats, and algorithm versions
/// are intentionally decoupled so migrations never depend on application version strings.
/// </summary>
public static class ProductVersion
{
    public static readonly Version LegacyDevMsiVersion = new(1, 5, 0);

    public static string InformationalVersion { get; } = ReadInformationalVersion(typeof(ProductVersion).Assembly);

    public static string PublicVersion { get; } = StripBuildMetadata(InformationalVersion);

    public static string? CommitSha { get; } = ExtractBuildMetadata(InformationalVersion);

    public static string AssemblyVersion { get; } =
        typeof(ProductVersion).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";

    public static string MsiProductVersion { get; } = ComputeMsiVersion(PublicVersion);

    public static string ReadInformationalVersion(Assembly assembly) =>
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? assembly.GetName().Version?.ToString(3)
        ?? "1.0.0";

    public static string ReadPublicVersion(Assembly assembly) =>
        StripBuildMetadata(ReadInformationalVersion(assembly));

    public static string StripBuildMetadata(string informationalVersion)
    {
        var plus = informationalVersion.IndexOf('+');
        return plus >= 0 ? informationalVersion[..plus] : informationalVersion;
    }

    public static string? ExtractBuildMetadata(string informationalVersion)
    {
        var plus = informationalVersion.IndexOf('+');
        if (plus < 0 || plus + 1 >= informationalVersion.Length) return null;
        return informationalVersion[(plus + 1)..];
    }

    /// <summary>
    /// Maps public SemVer MAJOR.MINOR.PATCH (with optional prerelease/build metadata) to a strictly monotonic
    /// Windows Installer ProductVersion: (MAJOR + 1).MINOR.PATCH (e.g. 1.0.0 -> 2.0.0), guaranteeing clean
    /// in-place MajorUpgrade over pre-release development MSI 1.5.0 without downgrade protection errors.
    /// </summary>
    public static string ComputeMsiVersion(string semVer)
    {
        var core = StripBuildMetadata(semVer);
        var dash = core.IndexOf('-');
        if (dash >= 0) core = core[..dash];
        var parts = core.Split('.');
        if (parts.Length < 3 ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var patch) ||
            major < 1 || major >= 255 || minor > 255 || patch > 65535)
        {
            throw new FormatException($"Invalid public SemVer '{semVer}' for MSI version mapping.");
        }
        return string.Create(CultureInfo.InvariantCulture, $"{major + 1}.{minor}.{patch}");
    }
}

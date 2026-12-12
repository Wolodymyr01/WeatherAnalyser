using System.Diagnostics;
using System.IO;
using System.Text.Json;
using WeatherAnalyser.Core;

internal static partial class Program
{
    private static void ReleaseAutomationChecks(string root)
    {
        Directory.CreateDirectory(root);
        VersionResolverUnitChecks();
        ReleaseHistoryUnitChecks();
        AboutDiagnosticsChecks();
        var gitDir = Path.Combine(root, "git-e2e");
        try
        {
            EndToEndGitAutomationChecks(gitDir);
        }
        finally
        {
            ClearReadOnlyAttributes(gitDir);
        }
    }

    private static void ClearReadOnlyAttributes(string directory)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var attrs = File.GetAttributes(file);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
        }
    }

    private static void VersionResolverUnitChecks()
    {
        const string sha1 = "1111111111111111111111111111111111111111";
        const string sha2 = "2222222222222222222222222222222222222222";
        const string sha3 = "3333333333333333333333333333333333333333";

        // 1. Initial release with no prior tags
        var initial = ReleaseVersionResolver.Resolve(1, sha1, []);
        Equal("1.0.0", initial.PublicVersion, "Initial release resolves to <major>.0.0");
        Equal("v1.0.0", initial.TagName, "Initial tag is v1.0.0");
        Equal("2.0.0", initial.MsiProductVersion, "Initial MSI version is 2.0.0");
        Equal("1.0.0.0", initial.AssemblyVersion, "Initial assembly version is 1.0.0.0");
        Equal(VersionResolutionKind.InitialRelease, initial.Kind, "Initial resolution kind");

        // 2. Idempotent rerun on already-tagged SHA
        var tags = new[] { new PublishedReleaseTag("v1.0.0", 1, 0, 0, sha1) };
        var rerun = ReleaseVersionResolver.Resolve(1, sha1, tags);
        Equal("1.0.0", rerun.PublicVersion, "Rerun on tagged SHA reuses 1.0.0");
        Equal(VersionResolutionKind.ExistingTag, rerun.Kind, "Rerun reports ExistingTag");

        // 3. Minor increment on new commit
        var minor1 = ReleaseVersionResolver.Resolve(1, sha2, tags);
        Equal("1.1.0", minor1.PublicVersion, "Next merge increments minor to 1.1.0");
        Equal("2.1.0", minor1.MsiProductVersion, "MSI maps 1.1.0 to 2.1.0");
        Equal("v1.0.0", minor1.PreviousTag, "PreviousTag points to v1.0.0");
        Equal(VersionResolutionKind.MinorIncrement, minor1.Kind, "Minor increment kind");

        // 4. Major bump resets minor to 0 and increments AssemblyVersion
        var tags2 = new[]
        {
            new PublishedReleaseTag("v1.0.0", 1, 0, 0, sha1),
            new PublishedReleaseTag("v1.1.0", 1, 1, 0, sha2)
        };
        var majorBump = ReleaseVersionResolver.Resolve(2, sha3, tags2);
        Equal("2.0.0", majorBump.PublicVersion, "Major bump resets minor to 2.0.0");
        Equal("3.0.0", majorBump.MsiProductVersion, "MSI maps 2.0.0 to 3.0.0");
        Equal("2.0.0.0", majorBump.AssemblyVersion, "AssemblyVersion bumps to 2.0.0.0 on major bump");
        Equal(VersionResolutionKind.MajorReset, majorBump.Kind, "Major reset kind");

        // 5. Reject major decrease
        var tagsMajor2 = new[] { new PublishedReleaseTag("v2.0.0", 2, 0, 0, sha3) };
        Throws<InvalidOperationException>(() => ReleaseVersionResolver.Resolve(1, sha1, tagsMajor2),
            "Major decrease below latest published tag is rejected");

        // 6. Reject ambiguous duplicate release tags on same SHA
        var ambiguous = new[]
        {
            new PublishedReleaseTag("v1.0.0", 1, 0, 0, sha1),
            new PublishedReleaseTag("v1.1.0", 1, 1, 0, sha1)
        };
        Throws<InvalidOperationException>(() => ReleaseVersionResolver.Resolve(1, sha1, ambiguous),
            "Multiple release tags on same SHA are rejected");

        // 7. Bounds validation (Windows Installer limits: major <= 254, minor <= 255)
        var maxMinor = ReleaseVersionResolver.Resolve(1, sha2, [new PublishedReleaseTag("v1.254.0", 1, 254, 0, sha1)]);
        Equal("1.255.0", maxMinor.PublicVersion, "Minor 255 is within Windows Installer bounds");
        Throws<ArgumentOutOfRangeException>(
            () => ReleaseVersionResolver.Resolve(1, sha2, [new PublishedReleaseTag("v1.255.0", 1, 255, 0, sha1)]),
            "Minor 256 exceeds Windows Installer upper bound");
        Throws<ArgumentOutOfRangeException>(() => ReleaseVersionResolver.Resolve(0, sha1, []), "Major 0 rejected");
        Throws<ArgumentOutOfRangeException>(() => ReleaseVersionResolver.Resolve(255, sha1, []), "Major 255 rejected");
    }

    private static void ReleaseHistoryUnitChecks()
    {
        var fragA = """
            ## Added
            - Add climate export wizard (#101)
            ## Technical
            - Refactor cache index (#101)
            """;
        var fragB = """
            ## Fixed
            - Fix DST midnight split (#102)
            ## Added
            - Add climate export wizard (#101)
            - Add keyboard shortcut for rankings (#103)
            """;

        var merged = ReleaseHistoryStore.MergeFragments([("b.md", fragB), ("a.md", fragA)]);
        Equal(2, merged.Added.Count, "Duplicate entries across fragments are deduplicated");
        Equal("Add climate export wizard (#101)", merged.Added[0], "Deterministic filename ordering places a.md first");
        Equal("Add keyboard shortcut for rankings (#103)", merged.Added[1], "Second unique entry retained");
        Equal(1, merged.Fixed.Count, "Fixed category preserved");
        Equal(1, merged.Technical.Count, "Technical category preserved");

        Throws<FormatException>(() => ReleaseHistoryStore.ParseFragment("## Unknown\n- Bad category"),
            "Unsupported changelog category rejected");
        Throws<FormatException>(() => ReleaseHistoryStore.ParseFragment("- Bullet before heading"),
            "Bullet before heading rejected");
        Throws<FormatException>(() => ReleaseHistoryStore.ParseFragment("## Added\n"),
            "Empty fragment rejected");
        Throws<FormatException>(() => ReleaseHistoryStore.ParseFragment("## Added\n- Dup\n- Dup"),
            "Duplicate entry within same fragment rejected");

        var entry = new ReleaseHistoryEntry("1.1.0", "v1.1.0", "abcdef1234567890",
            new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero), merged);
        var doc = new ReleaseHistoryDocument(ReleaseHistoryDocument.CurrentSchemaVersion, "1.1.0", entry.CommitSha, [entry]);
        var json = ReleaseHistoryStore.SerializeJson(doc);
        var roundTrip = ReleaseHistoryStore.TryDeserializeJson(json);
        True(roundTrip is not null && roundTrip.Releases.Count == 1 && roundTrip.Releases[0].TagName == "v1.1.0",
            "ReleaseHistoryDocument JSON round-trips cleanly");

        var md = ReleaseHistoryStore.RenderReleaseNotesMarkdown(entry);
        True(md.IndexOf("### Added", StringComparison.Ordinal) < md.IndexOf("### Fixed", StringComparison.Ordinal) &&
             md.IndexOf("### Fixed", StringComparison.Ordinal) < md.IndexOf("### Technical", StringComparison.Ordinal),
            "Rendered release notes preserve canonical category ordering");
    }

    private static void AboutDiagnosticsChecks()
    {
        var diagnostics = WeatherAnalyser.MainWindow.FormatAboutDiagnosticsText();
        True(diagnostics.Contains(ProductVersion.InformationalVersion, StringComparison.Ordinal),
            "About diagnostics include InformationalVersion");
        True(diagnostics.Contains(ProductVersion.MsiProductVersion, StringComparison.Ordinal),
            "About diagnostics include MSI ProductVersion");
        True(diagnostics.Contains($"v{AnalysisStore.CurrentVersion}", StringComparison.Ordinal),
            "About diagnostics include Saved analysis schema version");
        True(diagnostics.Contains($"v{AnalysisManifest.CurrentSchemaVersion}", StringComparison.Ordinal),
            "About diagnostics include Manifest schema version");

        var appHistory = ReleaseHistoryStore.TryLoadFromApplicationDirectory();
        True(appHistory is not null && appHistory.Releases.Count >= 1,
            "Bundled offline release-history.json loads from application output directory");
    }

    private static void EndToEndGitAutomationChecks(string repoDir)
    {
        Directory.CreateDirectory(repoDir);
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var resolveScript = Path.Combine(repoRoot, "tools", "release", "Resolve-ReleaseVersion.ps1");
        var queueScript = Path.Combine(repoRoot, "tools", "release", "Get-PendingReleaseQueue.ps1");
        var fragmentScript = Path.Combine(repoRoot, "tools", "release", "Test-ChangelogFragment.ps1");
        var changelogScript = Path.Combine(repoRoot, "tools", "release", "Build-Changelog.ps1");

        RunGit(repoDir, "init -b master");
        RunGit(repoDir, "config user.name TestBot");
        RunGit(repoDir, "config user.email test@example.com");

        // Commit 0 (pre-automation history) and Commit 1 (initial bootstrap)
        File.WriteAllText(Path.Combine(repoDir, "Directory.Build.props"),
            "<Project><PropertyGroup><ProductMajorVersion>1</ProductMajorVersion></PropertyGroup></Project>");
        Directory.CreateDirectory(Path.Combine(repoDir, "changelog", "releases"));
        File.WriteAllText(Path.Combine(repoDir, "changelog", "releases", "1.0.0.md"),
            "## Added\n- Initial 1.0 baseline.\n");
        RunGit(repoDir, "add -A");
        RunGit(repoDir, "commit -m \"pre-automation\"");

        File.WriteAllText(Path.Combine(repoDir, "README.md"), "# Test");
        RunGit(repoDir, "add -A");
        RunGit(repoDir, "commit -m \"initial release\"");
        var sha1 = RunGit(repoDir, "rev-parse HEAD").Trim();

        // Bootstrap queue should only include HEAD (not older commits)
        using (var qDoc = JsonDocument.Parse(RunPowerShell(queueScript, $"-RepoRoot \"{repoDir}\" -BranchRef master")))
        {
            True(qDoc.RootElement.GetProperty("bootstrap").GetBoolean(), "Bootstrap flag set when no tags exist");
            var q = qDoc.RootElement.GetProperty("queue");
            Equal(1, q.GetArrayLength(), "Bootstrap queue contains only HEAD");
            Equal(sha1, q[0].GetProperty("sha").GetString(), "Bootstrap queue targets HEAD");
        }

        // Resolve initial version -> 1.0.0 and tag it
        using (var vDoc = JsonDocument.Parse(RunPowerShell(resolveScript, $"-RepoRoot \"{repoDir}\" -TargetSha {sha1}")))
        {
            Equal("1.0.0", vDoc.RootElement.GetProperty("publicVersion").GetString(), "Script resolves initial 1.0.0");
            Equal("2.0.0", vDoc.RootElement.GetProperty("msiProductVersion").GetString(), "Script resolves MSI 2.0.0");
        }
        RunGit(repoDir, $"tag -a v1.0.0 -m \"Release v1.0.0\" {sha1}");

        // Simulate 3 rapid burst merges on master before release worker runs
        Directory.CreateDirectory(Path.Combine(repoDir, "changelog", "fragments"));
        Directory.CreateDirectory(Path.Combine(repoDir, "src"));

        File.WriteAllText(Path.Combine(repoDir, "src", "a.txt"), "1");
        File.WriteAllText(Path.Combine(repoDir, "changelog", "fragments", "2026-12-12-feat-a.md"),
            "## Added\n- Feature A (#1)\n");
        RunGit(repoDir, "add -A");
        RunGit(repoDir, "commit -m \"merge A\"");
        var shaA = RunGit(repoDir, "rev-parse HEAD").Trim();

        File.WriteAllText(Path.Combine(repoDir, "src", "b.txt"), "2");
        File.WriteAllText(Path.Combine(repoDir, "changelog", "fragments", "2026-12-12-fix-b.md"),
            "## Fixed\n- Fix B (#2)\n");
        RunGit(repoDir, "add -A");
        RunGit(repoDir, "commit -m \"merge B\"");
        var shaB = RunGit(repoDir, "rev-parse HEAD").Trim();

        // Commit C bumps ProductMajorVersion to 2
        File.WriteAllText(Path.Combine(repoDir, "Directory.Build.props"),
            "<Project><PropertyGroup><ProductMajorVersion>2</ProductMajorVersion></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(repoDir, "changelog", "fragments", "2026-12-12-major-2.md"),
            "## Changed\n- Breaking major update (#3)\n");
        RunGit(repoDir, "add -A");
        RunGit(repoDir, "commit -m \"merge C (major 2)\"");
        var shaC = RunGit(repoDir, "rev-parse HEAD").Trim();

        // Durable queue must discover all 3 burst commits in strict oldest-to-newest order
        using (var qDoc = JsonDocument.Parse(RunPowerShell(queueScript, $"-RepoRoot \"{repoDir}\" -BranchRef master")))
        {
            var q = qDoc.RootElement.GetProperty("queue");
            Equal(3, q.GetArrayLength(), "Durable queue captures all 3 rapid burst merges");
            Equal(shaA, q[0].GetProperty("sha").GetString(), "Burst commit 1 is oldest");
            Equal(shaB, q[1].GetProperty("sha").GetString(), "Burst commit 2 is middle");
            Equal(shaC, q[2].GetProperty("sha").GetString(), "Burst commit 3 is newest");
        }

        // Test operator recovery (-SkipShas) and partial-release reconciliation (-IncompleteTags)
        using (var qDoc = JsonDocument.Parse(RunPowerShell(queueScript,
            $"-RepoRoot \"{repoDir}\" -BranchRef master -SkipShas \"{shaB}\" -IncompleteTags \"v1.0.0\"")))
        {
            var q = qDoc.RootElement.GetProperty("queue");
            Equal(3, q.GetArrayLength(), "Reconcile prepends incomplete anchor and skips explicitly skipped SHA");
            Equal("reconcile", q[0].GetProperty("reason").GetString(), "Incomplete tag queued first for reconciliation");
            Equal(sha1, q[0].GetProperty("sha").GetString(), "Reconcile targets incomplete anchor SHA");
            Equal(shaA, q[1].GetProperty("sha").GetString(), "Commit A follows reconciliation");
            Equal(shaC, q[2].GetProperty("sha").GetString(), "Commit B skipped via operator recovery");
        }

        // Release A (1.1.0), B (1.2.0), C (2.0.0) sequentially and verify changelog aggregation
        RunGit(repoDir, $"checkout --detach {shaA}");
        using (var vA = JsonDocument.Parse(RunPowerShell(resolveScript, $"-RepoRoot \"{repoDir}\" -TargetSha {shaA}")))
            Equal("1.1.0", vA.RootElement.GetProperty("publicVersion").GetString(), "Commit A resolves 1.1.0");
        RunGit(repoDir, $"tag -a v1.1.0 -m \"v1.1.0\" {shaA}");

        RunGit(repoDir, $"checkout --detach {shaB}");
        using (var vB = JsonDocument.Parse(RunPowerShell(resolveScript, $"-RepoRoot \"{repoDir}\" -TargetSha {shaB}")))
            Equal("1.2.0", vB.RootElement.GetProperty("publicVersion").GetString(), "Commit B resolves 1.2.0");
        RunGit(repoDir, $"tag -a v1.2.0 -m \"v1.2.0\" {shaB}");

        RunGit(repoDir, $"checkout --detach {shaC}");
        using (var vC = JsonDocument.Parse(RunPowerShell(resolveScript, $"-RepoRoot \"{repoDir}\" -TargetSha {shaC}")))
        {
            Equal("2.0.0", vC.RootElement.GetProperty("publicVersion").GetString(), "Major bump at C resets to 2.0.0");
            Equal("3.0.0", vC.RootElement.GetProperty("msiProductVersion").GetString(), "MSI maps 2.0.0 to 3.0.0");
        }

        // Build changelog for 2.0.0 and verify ordering + no duplicates + offline JSON parsing
        var outDir = Path.Combine(repoDir, "changelog-out");
        RunPowerShell(changelogScript, $"-RepoRoot \"{repoDir}\" -PublicVersion 2.0.0 -TargetSha {shaC} -OutputDirectory \"{outDir}\"");
        var history = ReleaseHistoryStore.TryLoadFromFile(Path.Combine(outDir, "release-history.json"));
        True(history is not null, "Generated release-history.json parses cleanly");
        Equal(4, history!.Releases.Count, "History includes 2.0.0, 1.2.0, 1.1.0, and 1.0.0");
        Equal("v2.0.0", history.Releases[0].TagName, "Newest release v2.0.0 appears first");
        Equal("v1.2.0", history.Releases[1].TagName, "v1.2.0 appears second");
        Equal("v1.1.0", history.Releases[2].TagName, "v1.1.0 appears third");
        Equal("v1.0.0", history.Releases[3].TagName, "v1.0.0 appears last");
        Equal(1, history.Releases[0].Categories.Changed.Count, "v2.0.0 contains only its commit-range fragment");
        Equal(1, history.Releases[1].Categories.Fixed.Count, "v1.2.0 contains only Fix B");
        Equal(1, history.Releases[2].Categories.Added.Count, "v1.1.0 contains only Feature A");

        // PR fragment gate checks: shipping change without fragment fails; metadata-only passes; changelog:skip passes
        RunGit(repoDir, "checkout master");
        File.WriteAllText(Path.Combine(repoDir, "src", "c.txt"), "3");
        RunGit(repoDir, "add -A");
        RunGit(repoDir, "commit -m \"shipping without fragment\"");
        var shaNoFrag = RunGit(repoDir, "rev-parse HEAD").Trim();

        Throws<InvalidOperationException>(
            () => RunPowerShell(fragmentScript, $"-RepoRoot \"{repoDir}\" -BaseRef {shaC} -HeadRef {shaNoFrag} -RequireFragment"),
            "PR gate rejects shipping change without changelog fragment");

        // Owner changelog:skip label waives requirement
        RunPowerShell(fragmentScript, $"-RepoRoot \"{repoDir}\" -BaseRef {shaC} -HeadRef {shaNoFrag} -PrLabels \"changelog:skip\" -RequireFragment");

        // Metadata-only doc change passes without fragment
        Directory.CreateDirectory(Path.Combine(repoDir, "docs"));
        File.WriteAllText(Path.Combine(repoDir, "docs", "note.md"), "doc update");
        RunGit(repoDir, "add -A");
        RunGit(repoDir, "commit -m \"docs only\"");
        var shaDocs = RunGit(repoDir, "rev-parse HEAD").Trim();
        RunPowerShell(fragmentScript, $"-RepoRoot \"{repoDir}\" -BaseRef {shaNoFrag} -HeadRef {shaDocs} -RequireFragment");
    }

    private static string RunGit(string workingDir, string arguments)
    {
        var psi = new ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        if (!proc.WaitForExit(15000) || proc.ExitCode != 0)
            throw new InvalidOperationException($"git {arguments} failed ({proc.ExitCode}): {stderr}");
        return stdout;
    }

    private static string RunPowerShell(string scriptPath, string arguments)
    {
        var psi = new ProcessStartInfo("powershell", $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" {arguments}")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        if (!proc.WaitForExit(30000) || proc.ExitCode != 0)
            throw new InvalidOperationException($"PowerShell {Path.GetFileName(scriptPath)} failed ({proc.ExitCode}): {stderr}");
        return stdout;
    }

    private static void Throws<TException>(Action action, string message) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}: {message}");
    }
}

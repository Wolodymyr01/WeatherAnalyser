using System.Collections.ObjectModel;
using System.Text.Json;

namespace WeatherAnalyser.Core.ClothingAdvisor.Catalog;

public enum CatalogAuditSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2
}

public sealed record CatalogAuditFinding(
    string Code,
    CatalogAuditSeverity Severity,
    string SubjectId,
    string Message);

public sealed record CatalogAuditReport(
    string CatalogVersion,
    string AnatomyVersion,
    string MaterialsVersion,
    string SourceRegistryVersion,
    int TotalArchetypes,
    int ApprovedArchetypes,
    int UnapprovedArchetypes,
    IReadOnlyDictionary<GarmentFamily, int> ArchetypeCountByFamily,
    int CoveredSubzoneCount,
    int TotalSubzoneCount,
    IReadOnlyList<string> UncoveredSubzoneIds,
    IReadOnlyDictionary<ProvenanceTier, int> QuantityCountByProvenanceTier,
    int MissingQuantityCount,
    IReadOnlyDictionary<string, int> MissingQuantitiesByParameter,
    IReadOnlyList<CatalogAuditFinding> Findings)
{
    public IReadOnlyList<CatalogAuditFinding> Errors =>
        Findings.Where(f => f.Severity == CatalogAuditSeverity.Error).ToList();

    public IReadOnlyList<CatalogAuditFinding> Warnings =>
        Findings.Where(f => f.Severity == CatalogAuditSeverity.Warning).ToList();

    public bool IsPassing => Errors.Count == 0;

    public string ToDeterministicJson()
    {
        var payload = new
        {
            catalogVersion = CatalogVersion,
            anatomyVersion = AnatomyVersion,
            materialsVersion = MaterialsVersion,
            sourceRegistryVersion = SourceRegistryVersion,
            isPassing = IsPassing,
            totalArchetypes = TotalArchetypes,
            approvedArchetypes = ApprovedArchetypes,
            unapprovedArchetypes = UnapprovedArchetypes,
            archetypeCountByFamily = ArchetypeCountByFamily
                .OrderBy(kv => kv.Key)
                .ToDictionary(kv => kv.Key.ToString(), kv => kv.Value),
            coveredSubzoneCount = CoveredSubzoneCount,
            totalSubzoneCount = TotalSubzoneCount,
            uncoveredSubzoneIds = UncoveredSubzoneIds,
            quantityCountByProvenanceTier = QuantityCountByProvenanceTier
                .OrderBy(kv => kv.Key)
                .ToDictionary(kv => kv.Key.ToString(), kv => kv.Value),
            missingQuantityCount = MissingQuantityCount,
            missingQuantitiesByParameter = MissingQuantitiesByParameter
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .ToDictionary(kv => kv.Key, kv => kv.Value),
            errorCount = Errors.Count,
            warningCount = Warnings.Count,
            findings = Findings
                .OrderByDescending(f => f.Severity)
                .ThenBy(f => f.Code, StringComparer.Ordinal)
                .ThenBy(f => f.SubjectId, StringComparer.Ordinal)
                .Select(f => new
                {
                    code = f.Code,
                    severity = f.Severity.ToString(),
                    subjectId = f.SubjectId,
                    message = f.Message
                })
        };

        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }
}

/// <summary>
/// CA-03.09 (#104): Audits approved archetypes, anatomy subzone coverage, provenance/source-registry
/// compliance, missing parameters, variant resolution, and schema migration integrity.
/// </summary>
public static class CatalogCoverageAuditor
{
    public static CatalogAuditReport Audit(
        ModularGarmentCatalog catalog,
        int minimumApprovedArchetypes = 120)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        var findings = new List<CatalogAuditFinding>();
        var familyCounts = Enum.GetValues<GarmentFamily>().ToDictionary(f => f, _ => 0);
        var tierCounts = Enum.GetValues<ProvenanceTier>().ToDictionary(t => t, _ => 0);
        var missingByParam = new Dictionary<string, int>(StringComparer.Ordinal);
        int missingCount = 0;

        // 1. Audit material fabric provenance & units
        foreach (var fabric in catalog.Materials.Fabrics)
        {
            foreach (var qty in fabric.Properties.AllQuantities())
            {
                AuditTrackedQuantity(
                    qty,
                    fabric.Id,
                    isCoreRequiredOnApproved: false,
                    tierCounts,
                    missingByParam,
                    ref missingCount,
                    findings);
            }
        }

        // 2. Audit archetypes, visual keys, coverage, provenance, and default variant resolution
        var seenVisualKeys = new HashSet<string>(StringComparer.Ordinal);
        var coveredSubzones = new HashSet<string>(StringComparer.Ordinal);
        int approvedCount = 0;
        int unapprovedCount = 0;

        foreach (var entry in catalog.Entries)
        {
            var archetype = entry.Archetype;
            if (entry.IsApprovedForCatalog)
            {
                approvedCount++;
                familyCounts[archetype.Family]++;
            }
            else
            {
                unapprovedCount++;
                findings.Add(new(
                    "audit.unapproved_archetype",
                    CatalogAuditSeverity.Warning,
                    entry.Id,
                    $"Archetype '{entry.Id}' is present in catalog but not marked IsApprovedForCatalog."));
            }

            if (string.IsNullOrWhiteSpace(entry.ShortDescription))
            {
                findings.Add(new(
                    "audit.missing_short_description",
                    CatalogAuditSeverity.Error,
                    entry.Id,
                    $"Archetype '{entry.Id}' must provide a non-empty ShortDescription for UI presentation."));
            }

            if (string.IsNullOrWhiteSpace(archetype.VisualAssetKey))
            {
                findings.Add(new(
                    "audit.missing_visual_asset_key",
                    CatalogAuditSeverity.Error,
                    entry.Id,
                    $"Archetype '{entry.Id}' must define a stable VisualAssetKey for 3D pipeline linkage."));
            }
            else if (!seenVisualKeys.Add(archetype.VisualAssetKey))
            {
                findings.Add(new(
                    "audit.duplicate_visual_asset_key",
                    CatalogAuditSeverity.Error,
                    entry.Id,
                    $"Duplicate VisualAssetKey '{archetype.VisualAssetKey}' on archetype '{entry.Id}'."));
            }

            foreach (var (subzoneId, frac) in archetype.BaseCoverage.CoverageBySubzone)
            {
                if (entry.IsApprovedForCatalog && frac > CoverageMask.ZeroTolerance)
                    coveredSubzones.Add(subzoneId);

                // Symmetric default check: bilateral subzones on base coverage should include mirror with equal fraction
                var subzone = catalog.Anatomy.GetSubzone(subzoneId);
                if (subzone.BilateralPairId is not null)
                {
                    var mirrorFrac = archetype.BaseCoverage.GetSubzoneCoverage(subzone.BilateralPairId);
                    if (Math.Abs(mirrorFrac - frac) > 1e-9)
                    {
                        findings.Add(new(
                            "audit.asymmetric_base_default",
                            CatalogAuditSeverity.Error,
                            entry.Id,
                            $"Base coverage on '{entry.Id}' is asymmetric between '{subzoneId}' ({frac}) and '{subzone.BilateralPairId}' ({mirrorFrac}). Use VariantGeometryResolver for asymmetric single-side overrides."));
                    }
                }
            }

            // Provenance audit for garment quantities
            foreach (var qty in entry.AllGarmentQuantities())
            {
                var paramSuffix = ExtractParameterSuffix(qty.QuantityId);
                var isCoreRequired = entry.IsApprovedForCatalog && paramSuffix is "i_cl" or "f_cl" or "mass";
                AuditTrackedQuantity(
                    qty,
                    entry.Id,
                    isCoreRequired,
                    tierCounts,
                    missingByParam,
                    ref missingCount,
                    findings);
            }

            // Default variant resolution check
            var defaultRes = VariantGeometryResolver.TryResolve(catalog, entry.Id);
            if (!defaultRes.IsValid || defaultRes.Variant is null)
            {
                findings.Add(new(
                    "audit.default_variant_failed",
                    CatalogAuditSeverity.Error,
                    entry.Id,
                    $"Default variant resolution failed for '{entry.Id}': {string.Join("; ", defaultRes.Failures.Select(f => f.Reason))}."));
            }

            foreach (var (kind, options) in archetype.AllowedModifiers)
            {
                foreach (var option in options)
                {
                    var result = VariantGeometryResolver.TryResolve(catalog, entry.Id,
                        new Dictionary<GarmentModifierKind, string> { [kind] = option });
                    if (!result.IsValid)
                        findings.Add(new("audit.unresolved_modifier_option", CatalogAuditSeverity.Warning, entry.Id,
                            $"{kind}={option}: {string.Join("; ", result.Failures.Select(failure => failure.Reason))}"));
                }
            }
        }

        // 3. Taxonomy & minimum archetype count checks
        if (approvedCount < minimumApprovedArchetypes)
        {
            findings.Add(new(
                "audit.insufficient_approved_archetypes",
                CatalogAuditSeverity.Error,
                catalog.Version,
                $"Catalog has {approvedCount} approved archetypes; expected at least {minimumApprovedArchetypes}."));
        }

        foreach (var (family, count) in familyCounts)
        {
            if (count == 0)
            {
                findings.Add(new(
                    "audit.empty_garment_family",
                    CatalogAuditSeverity.Error,
                    family.ToString(),
                    $"GarmentFamily '{family}' has zero approved archetypes."));
            }
        }

        // 4. Anatomy subzone coverage reachability
        var uncovered = catalog.Anatomy.Subzones
            .Select(s => s.Id)
            .Where(id => !coveredSubzones.Contains(id))
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

        foreach (var subzoneId in uncovered)
        {
            findings.Add(new(
                "audit.uncovered_anatomy_subzone",
                CatalogAuditSeverity.Error,
                subzoneId,
                $"Anatomy subzone '{subzoneId}' is not covered by any approved archetype in '{catalog.Version}'."));
        }

        // 5. Migration map integrity
        foreach (var migration in catalog.Migrations)
        {
            foreach (var (legacyId, targetId) in migration.ArchetypeIdRedirects)
            {
                if (!catalog.TryGetEntry(targetId, out _))
                {
                    findings.Add(new(
                        "audit.dangling_migration_target",
                        CatalogAuditSeverity.Error,
                        legacyId,
                        $"Migration '{migration.FromVersion}->{migration.ToVersion}' maps '{legacyId}' to missing target '{targetId}'."));
                }
            }
        }

        return new CatalogAuditReport(
            catalog.Version,
            catalog.Anatomy.Version,
            catalog.Materials.Version,
            CatalogSourceRegistry.RegistryVersion,
            catalog.Entries.Count,
            approvedCount,
            unapprovedCount,
            new ReadOnlyDictionary<GarmentFamily, int>(familyCounts),
            coveredSubzones.Count,
            catalog.Anatomy.Subzones.Count,
            new ReadOnlyCollection<string>(uncovered),
            new ReadOnlyDictionary<ProvenanceTier, int>(tierCounts),
            missingCount,
            new ReadOnlyDictionary<string, int>(missingByParam),
            new ReadOnlyCollection<CatalogAuditFinding>(findings));
    }

    private static void AuditTrackedQuantity(
        TrackedQuantity qty,
        string subjectId,
        bool isCoreRequiredOnApproved,
        Dictionary<ProvenanceTier, int> tierCounts,
        Dictionary<string, int> missingByParam,
        ref int missingCount,
        List<CatalogAuditFinding> findings)
    {
        var paramName = ExtractParameterSuffix(qty.QuantityId);
        if (qty.Quantity is null)
        {
            missingCount++;
            missingByParam[paramName] = missingByParam.GetValueOrDefault(paramName) + 1;
            if (isCoreRequiredOnApproved)
            {
                findings.Add(new(
                    "audit.missing_required_parameter",
                    CatalogAuditSeverity.Error,
                    qty.QuantityId,
                    $"Approved archetype '{subjectId}' is missing required parameter '{qty.QuantityId}'."));
            }
            return;
        }

        var prov = qty.Provenance;
        if (prov is null)
        {
            findings.Add(new(
                "audit.missing_provenance",
                CatalogAuditSeverity.Error,
                qty.QuantityId,
                $"Numeric quantity '{qty.QuantityId}' on '{subjectId}' has no ParameterProvenance."));
            return;
        }

        tierCounts[prov.Tier]++;

        if (!CatalogSourceRegistry.TryGet(prov.SourceId, out var sourceRecord))
        {
            findings.Add(new(
                "audit.unregistered_source_id",
                CatalogAuditSeverity.Error,
                qty.QuantityId,
                $"Provenance SourceId '{prov.SourceId}' on '{qty.QuantityId}' is not registered in '{CatalogSourceRegistry.RegistryVersion}'."));
            return;
        }

        if (!sourceRecord.AllowedTiers.Contains(prov.Tier))
        {
            findings.Add(new(
                "audit.invalid_tier_for_source",
                CatalogAuditSeverity.Error,
                qty.QuantityId,
                $"Provenance tier '{prov.Tier}' on '{qty.QuantityId}' is not permitted for source '{prov.SourceId}'."));
        }

        if (prov.Tier == ProvenanceTier.D && prov.UncertaintyKind != UncertaintyKind.EngineeringSensitivityRange)
        {
            findings.Add(new(
                "audit.invalid_engineering_uncertainty",
                CatalogAuditSeverity.Error,
                qty.QuantityId,
                $"Tier D engineering estimate '{qty.QuantityId}' must report UncertaintyKind.EngineeringSensitivityRange (got '{prov.UncertaintyKind}')."));
        }
    }

    private static string ExtractParameterSuffix(string quantityId)
    {
        var idx = quantityId.LastIndexOf('.');
        return idx >= 0 && idx < quantityId.Length - 1 ? quantityId[(idx + 1)..] : quantityId;
    }
}

# CA-09 — Outfit Optimization (`opt-engine-v1` / `opt-ranking-v1`, Epic #76)

- **Epic**: [#76](https://github.com/Wolodymyr01/WeatherAnalyser/issues/76) (`[Epic][CA-09][1.2] Outfit optimization`) · **Program**: [#67](https://github.com/Wolodymyr01/WeatherAnalyser/issues/67)
- **Child Tasks**: `#145`, `#146`, `#147`, `#148`, `#149`, `#150`, `#151`, `#152`, `#153`
- **Namespace**: `WeatherAnalyser.Core.ClothingAdvisor.Optimization` (`src/WeatherAnalyser.Core/ClothingAdvisor/Optimization/`)
- **Versions**: `opt-engine-v1`, `opt-constraints-v1`, `opt-context-v1`, `opt-ranking-v1`, `opt-transitions-v1`, `opt-near-neighbor-v1`, `opt-pareto-v1`
- **Verification**: [ClothingAdvisorOptimizationChecks.cs](../../tests/WeatherAnalyser.Checks/ClothingAdvisorOptimizationChecks.cs) & [optimization-spec-v1.json](../../tests/fixtures/clothing-advisor/optimization-v1/optimization-spec-v1.json)

---

## 1. Module Overview

| Issue | File | Responsibility | Key Invariants |
| :--- | :--- | :--- | :--- |
| `#145` | `OptimizationContracts.cs`, `OutfitConstraintEngine.cs` | Constraint engine and infeasibility reporting | Checks each phase against availability, physical and contextual constraints. Production eligibility stays disabled for every risk classification pending #197. Explicit research mode accepts only eligible checkpoints or fixture classifications. |
| `#146` | `LocalCombinationGenerator.cs` | Symmetric-default regional combination generator | Partitions available variants into upper, lower, full-body, footwear/socks, head/neck, and hands; filters single-side asymmetric variants by default; prunes physical stack collisions early via `RegionalStackBuilder` and `CatalogCompatibilityRules`; produces canonical `OutfitCompositionKey` independent of instance IDs. |
| `#147` | `ContextualAppropriatenessRules.cs` | Dress-code and activity appropriateness rules | Applies hard or soft `[Flags] DressCode` checks (single or bitwise unions like `Business \| BusinessCasual`, excluding skin-contact/underwear), precipitation waterproof outerwear constraints, high-wind soft preferences, and activity-specific footwear/mobility/breathability rules. |
| `#148` | `CandidateSearchEngine.cs`, `OptimizationBenchmarkRunner.cs` | Bounded search and pruning benchmark | Preserves explicit requirements through local generation and checks assembled kits before their search budget is applied. The benchmark independently enumerates fixture kits and reports where reference-feasible candidates are lost. |
| `#149` | `ObjectiveVector.cs`, `MultiObjectiveRanker.cs` | Versioned fixed-scale 7-axis multiobjective ranking | Normalizes `GlobalDiscomfort`, `LocalDiscomfort`, `DurationDiscomfort`, `Bulk`, `Mass`, `TransitionComplexity`, and `Uncertainty` using fixed versioned reference scales (`RankingScaleSpec.DefaultV1`) so adding/removing candidates never shifts existing scores. Deterministic tie-breaking by `OutfitCompositionKey`. |
| `#150` | `DynamicTransitionPlanner.cs` | Multi-phase state transition planning and validation | Plans `Worn`/`Carried` and bounded `Closure`/`Hood`/`Sleeves`/`Collar`/`Vents` transitions across phases, respecting `StateTransitionValidator` (`#92`), carried-item/mass caps, `IsRemovableInTransit`, hood/headwear compatibility, and `TransientSimulationRunner` (`#119`) handoff. |
| `#151` | `AlternativeSelector.cs` | Near-neighbor alternative selection | Selects up to 3–5 near-optimal alternatives within versioned weighted objective distance and scalar quality tolerances (`NearNeighborPolicy.DefaultV1`), deduplicated strictly by garment composition and minimum Jaccard composition distance. |
| `#152` | `ParetoFrontierAnalyzer.cs`, `RecommendationExplainer.cs` | Non-dominated Pareto trade-offs and structured explanations | Extracts the exact non-dominated frontier over the 7 normalized axes, selects 2–3 maximally diverse trade-offs distinct by composition from primary and near-neighbors, and emits `AlternativeExplanation` payloads with objective deltas, garment diffs, dominant trade-off axis, and caveats. |
| `#153` | `OutfitOptimizationPipeline.cs` | Progressive optimization pipeline | Fast screening and full verification use the same phase states. Full verification checks all phases again, applies physiological eligibility, and reports candidate-specific solver failures. Results carry the effective availability, ranking and alternative policies. |

---

## 2. Documented Assumptions & Limitations

1. Production mode suppresses provisional recommendations and rejects caller-supplied `Safe` or `Warning` classifications. Research benchmarks opt in to fixture eligibility and return `IsProductionEligible = false`.
2. **Non-probabilistic garment uncertainty (`#133`)**: The `Uncertainty` objective axis summarizes deterministic provenance tier penalties and engineering sensitivity half-widths; it is never treated as a statistical confidence interval.
3. **Research physiology & comfort models**: Full verification relies on synthetic JOS-3 physiology (`#120`) and Tier D comfort approximations (`#121`–`#127`) without independent human calibration (`#196`). Recommendations provide no guarantee of safety or comfort.
4. The exhaustive benchmark uses four fixed spaces with 192 kits each, including an asymmetric two-phase commute. Its timing is diagnostic. The full catalog is searched within configured budgets, and the transition planner selects a deterministic schedule per kit. Full-scale recall and latency require broader workloads.
5. Phases that cross a temporary availability boundary must be split. Context rules apply to worn garments in the selected phase. Temporary exclusions also apply to carried kit. A supplied conditioning boundary without its own clothing state inherits the candidate's initial state for transition validation.

# Clothing Advisor domain contracts kickoff

[#69](https://github.com/Wolodymyr01/WeatherAnalyser/issues/69) starts with [#88 asymmetric anatomy](https://github.com/Wolodymyr01/WeatherAnalyser/issues/88) after [#87](https://github.com/Wolodymyr01/WeatherAnalyser/issues/87) accepts the [scientific handoff](ca-01-06-scientific-specification.md). The release owner confirmed stable 1.0 acceptance. The [canonical dependency matrix](../clothing-advisor-backlog.md) governs integration.

## First implementation slice

Place the immutable anatomy contract in `WeatherAnalyser.Core`. Load a versioned set of subzone IDs, physiological parent IDs, optional mirror IDs and fractions of parent area. Keep IDs independent of list order, display text and rendering. Use the 17 parent IDs and the `ref-adult-v1` reference areas from [spec metadata](../../tests/fixtures/clothing-advisor/sci-spec-v1/spec-metadata.json). A parent area fraction is dimensionless. Derive a subzone's absolute area by multiplying its fraction by the parent area in square metres.

Validate one partition per parent, unique ordinal IDs, finite positive fractions and a sum of 1 within 0.000001 per parent. Mirrored IDs must resolve in both directions. Mirrored limb subzones belong to mirrored parents and may carry independent coverage. Midline parents can contain a left/right pair, such as ears within `Head`. Symmetric generation explicitly applies the mirrored coverage to the other side. The stored domain contract preserves asymmetry.

Use the [one-glove fixture](../../tests/fixtures/clothing-advisor/domain-prep-v1/one-glove.json) for the initial acceptance test. Its geometry is synthetic and covers just the two hand parents. It gives #88 a small partition and gives #89 a partial-coverage example. The full implementation requires the design's complete partition and independently sourced or explicitly estimated subzone area splits.

- Validate the anatomy fixture, then reject duplicate IDs, an unknown parent, unilateral mirror references, nonfinite fractions and both gaps and over-allocation.
- Under #89, verify that the right glove leaves the left side untouched, contributes 0.8 of the right-hand area in the partial example using the implemented anatomy, and mirrors only when a caller requests it. Separate fractional coverage from overlap geometry. Equal coverage fractions do not determine their intersection.
- Under #90 and #94, keep stable, versioned IDs for the archetype and modifiers. Record source and units per value, together with the original measurement scope, uncertainty kind and schema versions. Preserve unavailable values through a round-trip.
- Under #91–#93, verify multi-zone layer ordering, garment state and closure transitions, and explicit outcomes for hard constraints, soft preferences and physical compatibility. Under #95, carry independent day/scenario identities and the versions needed to reproduce each scenario.

Use deterministic offline checks for the Core contracts. Thermal scoring, production garment parameters, rendering and luggage optimization are outside this first slice.

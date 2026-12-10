"""Verify the independently rerun research oracle against committed evidence."""

import argparse
import json
import math
from pathlib import Path


def compare(expected, actual, label: str, absolute_tolerance: float) -> None:
    if isinstance(expected, dict) and isinstance(actual, dict):
        if expected.keys() != actual.keys():
            raise ValueError(f"{label}: fields differ")
        for key, value in expected.items():
            compare(value, actual[key], f"{label}.{key}", absolute_tolerance)
    elif isinstance(expected, list) and isinstance(actual, list):
        if len(expected) != len(actual):
            raise ValueError(f"{label}: expected {len(expected)} items, got {len(actual)}")
        for index, (left, right) in enumerate(zip(expected, actual, strict=True)):
            compare(left, right, f"{label}[{index}]", absolute_tolerance)
    elif type(expected) in (int, float) and type(actual) in (int, float):
        if not math.isfinite(actual) or abs(expected - actual) > absolute_tolerance:
            raise ValueError(f"{label}: expected {expected} ± {absolute_tolerance}, got {actual}")
    elif expected != actual:
        raise ValueError(f"{label}: expected {expected!r}, got {actual!r}")


def verify_heat_balance(result: dict) -> None:
    balance = (
        result["qThermogenesisTotalW"]
        - result["qRespirationW"]
        - result["qSkinSensibleW"]
        - result["qSkinLatentW"]
    )
    # Each reported flux is rounded to 0.001 W.
    compare(balance, result["netHeatStorageW"], "net heat storage", 0.0021)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--report", type=Path, required=True)
    parser.add_argument("--fixtures", type=Path, required=True)
    args = parser.parse_args()

    report = json.loads(args.report.read_text(encoding="utf-8"))
    fixture = json.loads((args.fixtures / "reference-benchmarks.json").read_text(encoding="utf-8"))
    metadata = json.loads((args.fixtures / "spec-metadata.json").read_text(encoding="utf-8"))
    compare(fixture["oracle"]["reportSchema"], report["schemaVersion"], "report schema", 0)
    compare(fixture["oracle"]["packages"], report["environment"]["packages"], "packages", 0)
    compare(fixture["oracle"]["python"].split(".")[:2],
            report["environment"]["python"].split(".")[:2], "Python major/minor", 0)
    compare(fixture["inputsSha256"], report["inputsSha256"], "case inputs SHA-256", 0)

    # These are repeatability tolerances for the same pinned runtime. The spec
    # defines separate criteria for port parity and time-step convergence.
    compare(fixture["cases"], report["cases"], "case endpoints", 0.021)
    compare(fixture["convergenceReference"], report["convergence"], "convergence", 0.021)
    compare(fixture["chamberComparison"], report["chamberComparison"], "chamber comparison", 0.021)
    minutes = report["transientMinuteSamples"]
    compare(list(range(1, 91)), [sample["elapsedMin"] for sample in minutes], "time grid", 0)
    samples = [minutes[point["elapsedMin"] - 1] for point in fixture["transientCheckpoints"]]
    compare(fixture["transientCheckpoints"], samples, "transient checkpoints", 0.021)
    for result in report["cases"] + minutes:
        verify_heat_balance(result)
    if report["cases"][0]["qWorkW"] <= 0:
        raise ValueError("Neutral heat-balance regression requires nonzero activity heat")

    segments = metadata["segments"]
    bsa = {
        "totalBsaM2": metadata["referenceAdult"]["totalBsaM2"],
        "segmentBsaM2": {segment["id"]: segment["bsaM2"] for segment in segments},
        "segmentAreaFractions": {segment["id"]: segment["areaFraction"] for segment in segments},
    }
    compare(bsa, report["referenceBsa"], "reference adult anatomy", 0.000002)
    print("Thermal oracle verification passed.")


if __name__ == "__main__":
    main()

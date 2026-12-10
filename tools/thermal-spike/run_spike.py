"""
CA-01.02 (#83) Reference Runtime Spike — JOS-3 validation, convergence, and batch latency benchmark.
Isolated research/verification script; not part of WeatherAnalyser 1.0 production binaries.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import platform
import sys
import time
from importlib.metadata import version
from pathlib import Path

import numpy as np
from pythermalcomfort.models import JOS3

SEGMENT_KEY_MAP = {
    "Head": "head",
    "Neck": "neck",
    "Chest": "chest",
    "Back": "back",
    "Pelvis": "pelvis",
    "LShoulder": "left_shoulder",
    "LArm": "left_arm",
    "LHand": "left_hand",
    "RShoulder": "right_shoulder",
    "RArm": "right_arm",
    "RHand": "right_hand",
    "LThigh": "left_thigh",
    "LLeg": "left_leg",
    "LFoot": "left_foot",
    "RThigh": "right_thigh",
    "RLeg": "right_leg",
    "RFoot": "right_foot",
}


def build_clo_array(phase: dict) -> float | np.ndarray:
    if "cloUniform" in phase:
        return float(phase["cloUniform"])
    by_seg = phase["cloBySegment"]
    return np.array([float(by_seg[k]) for k in SEGMENT_KEY_MAP.keys()], dtype=float)


def sum_body_parts(body_parts, index: int) -> float:
    return sum(float(getattr(body_parts, name)[index]) for name in SEGMENT_KEY_MAP.values())


def run_case(
    case: dict, anthro: dict, dtime_sec: float = 60.0, sample_minutes: bool = False
) -> dict:
    model = JOS3(
        height=anthro["heightM"],
        weight=anthro["weightKg"],
        fat=anthro["fatPct"],
        age=anthro["ageYears"],
        sex=anthro["sex"],
        ci=anthro["ci"],
    )
    elapsed_seconds = 0
    result_index = 0  # JOS-3 includes its initialized state at index zero.
    minute_indexes = {}
    for phase in case["phases"]:
        model.tdb = float(phase["taC"])
        model.tr = float(phase["trC"])
        model.rh = float(phase["rhPct"])
        model.v = float(phase["vaMs"])
        model.par = float(phase["par"])
        model.posture = phase["posture"]
        model.clo = build_clo_array(case | phase)
        step_seconds = phase.get("stepSeconds", dtime_sec)
        steps = phase["durationMin"] * 60.0 / step_seconds
        if not steps.is_integer() or steps <= 0:
            raise ValueError(f"{case['id']}: phase duration must contain whole positive steps")
        model.simulate(times=int(steps), dtime=step_seconds)
        if sample_minutes:
            for step in range(1, int(steps) + 1):
                seconds = elapsed_seconds + step * step_seconds
                if seconds % 60 == 0:
                    minute_indexes[int(seconds / 60)] = result_index + step
        elapsed_seconds += int(steps) * step_seconds
        result_index += int(steps)

    r = model.results()
    result = summarize(r, -1)
    if sample_minutes:
        result["minuteSamples"] = [
            {"elapsedMin": minute, **summarize(r, index)}
            for minute, index in minute_indexes.items()
        ]
    return {"id": case["id"], "dtimeSec": dtime_sec, **result}


def summarize(r, index: int) -> dict:
    t_skin_by_seg = {
        canonical: round(float(getattr(r.t_skin, py_name)[index]), 4)
        for canonical, py_name in SEGMENT_KEY_MAP.items()
    }
    t_core_by_seg = {
        canonical: round(float(getattr(r.t_core, py_name)[index]), 4)
        for canonical, py_name in SEGMENT_KEY_MAP.items()
    }

    q_therm = float(r.q_thermogenesis_total[index])
    q_work = sum_body_parts(r.q_work, index)
    q_res = float(r.q_res[index])
    q_sens = sum_body_parts(r.q_skin2env_sensible, index)
    q_lat = sum_body_parts(r.q_skin2env_latent, index)
    # JOS-3 includes metabolic activity heat in total thermogenesis.
    q_storage = q_therm - q_res - q_sens - q_lat

    return {
        "tCoreHeadC": t_core_by_seg["Head"],
        "tCoreChestC": t_core_by_seg["Chest"],
        "tCorePelvisC": t_core_by_seg["Pelvis"],
        "tCentralBloodC": round(float(r.t_cb[index]), 4),
        "tSkinMeanC": round(float(r.t_skin_mean[index]), 4),
        "wetMean": round(float(r.w_mean[index]), 4),
        "qThermogenesisTotalW": round(q_therm, 3),
        "qWorkW": round(q_work, 3),
        "qRespirationW": round(q_res, 3),
        "qSkinSensibleW": round(q_sens, 3),
        "qSkinLatentW": round(q_lat, 3),
        "netHeatStorageW": round(q_storage, 3),
        "tSkinBySegmentC": t_skin_by_seg,
    }


def extract_reference_bsa(anthro: dict) -> dict:
    model = JOS3(
        height=anthro["heightM"],
        weight=anthro["weightKg"],
        fat=anthro["fatPct"],
        age=anthro["ageYears"],
        sex=anthro["sex"],
        ci=anthro["ci"],
    )
    bsa_m2 = {
        canonical: round(float(model.bsa[i]), 6)
        for i, canonical in enumerate(SEGMENT_KEY_MAP.keys())
    }
    total_bsa = float(np.sum(model.bsa))
    bsa_fractions = {
        canonical: round(float(model.bsa[i]) / total_bsa, 6)
        for i, canonical in enumerate(SEGMENT_KEY_MAP.keys())
    }
    return {
        "totalBsaM2": round(total_bsa, 6),
        "segmentBsaM2": bsa_m2,
        "segmentAreaFractions": bsa_fractions,
    }


def compare_chamber_observations(case: dict) -> dict:
    runs = [
        {sample["elapsedMin"]: sample for sample in
         run_case(case, subject, sample_minutes=True)["minuteSamples"]}
        for subject in case["subjects"]
    ]
    points = []
    for observation in case["observations"]:
        minute = observation["measurementMin"] + case["conditioningMin"]
        skin = float(np.mean([run[minute]["tSkinMeanC"] for run in runs]))
        pelvis = float(np.mean([run[minute]["tCorePelvisC"] for run in runs]))
        points.append({
            **observation,
            "simulatedMeanSkinC": round(skin, 4),
            "simulatedPelvisCoreC": round(pelvis, 4),
        })
    return {
        "id": case["id"],
        "points": points,
        "meanSkinRmseC": round(float(np.sqrt(np.mean([
            (p["simulatedMeanSkinC"] - p["observedMeanSkinC"]) ** 2 for p in points
        ]))), 4),
        "pelvisCoreVsRectalRmseC": round(float(np.sqrt(np.mean([
            (p["simulatedPelvisCoreC"] - p["observedRectalC"]) ** 2 for p in points
        ]))), 4),
    }


def benchmark_batch(case: dict, anthro: dict, counts: list[int], dtime_sec: float = 60.0) -> dict:
    # Warm-up (amortizes numba/numpy overhead)
    t_warm0 = time.perf_counter()
    run_case(case, anthro, dtime_sec=dtime_sec)
    warmup_ms = (time.perf_counter() - t_warm0) * 1000.0

    results = {"warmupSingleEvalMs": round(warmup_ms, 2), "batches": {}}
    for n in counts:
        per_eval_ms = []
        t0_all = time.perf_counter()
        for _ in range(n):
            t0 = time.perf_counter()
            run_case(case, anthro, dtime_sec=dtime_sec)
            per_eval_ms.append((time.perf_counter() - t0) * 1000.0)
        total_ms = (time.perf_counter() - t0_all) * 1000.0
        arr = np.array(per_eval_ms, dtype=float)
        results["batches"][str(n)] = {
            "count": n,
            "totalMs": round(total_ms, 2),
            "meanMs": round(float(np.mean(arr)), 3),
            "p50Ms": round(float(np.percentile(arr, 50)), 3),
            "p95Ms": round(float(np.percentile(arr, 95)), 3),
            "maxMs": round(float(np.max(arr)), 3),
        }
    return results


def main() -> int:
    parser = argparse.ArgumentParser(description="Run CA-01.02 JOS-3 reference runtime spike.")
    parser.add_argument("--cases", type=Path, required=True, help="Path to cases.json")
    parser.add_argument("--out", type=Path, required=True, help="Output JSON report path")
    parser.add_argument("--skip-latency", action="store_true", help="Skip wall-clock benchmarking")
    args = parser.parse_args()

    payload = json.loads(args.cases.read_text(encoding="utf-8"))
    anthro = payload["defaultAnthropometry"]
    cases = payload["cases"]

    bsa_info = extract_reference_bsa(anthro)

    case_outputs = []
    for c in cases:
        case_outputs.append(run_case(c, anthro, dtime_sec=60.0))

    # Time-step convergence on transient case
    transient_case = next(c for c in cases if c["id"] == "transient_indoor_outdoor_90m")
    conv_60 = run_case(transient_case, anthro, dtime_sec=60.0, sample_minutes=True)
    conv_30 = run_case(transient_case, anthro, dtime_sec=30.0, sample_minutes=True)
    conv_10 = run_case(transient_case, anthro, dtime_sec=10.0, sample_minutes=True)
    conv_5 = run_case(transient_case, anthro, dtime_sec=5.0, sample_minutes=True)

    def max_skin_diff(a: dict, b: dict) -> float:
        diffs = [abs(a["tSkinBySegmentC"][k] - b["tSkinBySegmentC"][k]) for k in a["tSkinBySegmentC"]]
        return round(max(diffs) if diffs else 0.0, 5)

    core_keys = ("tCoreHeadC", "tCoreChestC", "tCorePelvisC", "tCentralBloodC")

    def trajectory_differences(a: dict, b: dict) -> dict:
        pairs = list(zip(a["minuteSamples"], b["minuteSamples"], strict=True))
        if any(left["elapsedMin"] != right["elapsedMin"] for left, right in pairs):
            raise ValueError("Convergence samples must use the same time grid")
        return {
            "meanSkinC": round(max(abs(a["tSkinMeanC"] - b["tSkinMeanC"]) for a, b in pairs), 5),
            "segmentSkinC": max(max_skin_diff(a, b) for a, b in pairs),
            "coreC": round(max(abs(a[key] - b[key]) for a, b in pairs for key in core_keys), 5),
        }

    convergence = {
        "caseId": transient_case["id"],
        "dt60_vs_dt10_tSkinMeanDiffC": round(abs(conv_60["tSkinMeanC"] - conv_10["tSkinMeanC"]), 5),
        "dt30_vs_dt10_tSkinMeanDiffC": round(abs(conv_30["tSkinMeanC"] - conv_10["tSkinMeanC"]), 5),
        "dt60_vs_dt10_maxSegmentSkinDiffC": max_skin_diff(conv_60, conv_10),
        "dt30_vs_dt10_maxSegmentSkinDiffC": max_skin_diff(conv_30, conv_10),
        "dt60_tSkinMeanC": conv_60["tSkinMeanC"],
        "dt30_tSkinMeanC": conv_30["tSkinMeanC"],
        "dt10_tSkinMeanC": conv_10["tSkinMeanC"],
        "dt60VsDt10MaxOverMinutes": trajectory_differences(conv_60, conv_10),
        "dt30VsDt10MaxOverMinutes": trajectory_differences(conv_30, conv_10),
        "dt10VsDt5MaxOverMinutes": trajectory_differences(conv_10, conv_5),
    }

    report = {
        "schemaVersion": "thermal-spike-report-v2",
        "inputsSha256": hashlib.sha256(
            json.dumps(payload, sort_keys=True, separators=(",", ":")).encode("utf-8")
        ).hexdigest(),
        "issue": "#83",
        "environment": {
            "python": sys.version.split()[0],
            "platform": platform.platform(),
            "processor": platform.processor(),
            "packages": {name: version(name) for name in (
                "pythermalcomfort", "numpy", "scipy", "numba", "llvmlite", "setuptools"
            )},
        },
        "referenceBsa": bsa_info,
        "cases": case_outputs,
        "convergence": convergence,
        "transientMinuteSamples": conv_60["minuteSamples"],
        "chamberComparison": compare_chamber_observations(payload["chamberComparison"]),
    }
    if not args.skip_latency:
        bench_case = next(c for c in cases if c["id"] == "cold_outdoor_walk_60m")
        report["latencyBenchmark"] = {
            "caseId": bench_case["id"],
            "dtimeSec": 60.0,
            **benchmark_batch(bench_case, anthro, counts=[1, 10, 50, 200]),
        }

    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(f"Wrote thermal spike report to {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

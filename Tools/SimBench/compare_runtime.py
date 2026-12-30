# SPDX-License-Identifier: GPL-3.0-only
"""Compare stock SimBench against the configProperties of an exported client."""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import re
import shutil
import statistics
import subprocess
import sys
import tempfile


ROOT = Path(__file__).resolve().parents[2]
BENCH = ROOT / "Tools/SimBench/bin/Release/net10.0/SimBench.dll"
SYSTEM_KEYS = {"PATH", "PATHEXT", "SYSTEMROOT", "WINDIR", "SYSTEMDRIVE", "COMSPEC",
               "PROGRAMFILES", "PROGRAMFILES(X86)", "PROGRAMW6432", "LANG", "LC_ALL", "TZ"}
MODEL = ("countries", "nations", "wars_open", "divisions", "relations")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def arguments():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--client", type=Path, required=True, help="DealOrForce.runtimeconfig.json")
    parser.add_argument("--bench", type=Path, default=BENCH, help="prebuilt SimBench.dll")
    parser.add_argument("--kernels", type=Path, help="require this native library in both runs")
    parser.add_argument("--scenario", default="2024")
    parser.add_argument("--map-pack", default="world_standard")
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--days", type=int, default=42)
    parser.add_argument("--warmup", type=int, default=7)
    parser.add_argument("--pairs", type=int, default=2, help="alternate run order, AB then BA")
    parser.add_argument("--workers", type=int, help="cap logical CPUs and simulation workers (1..32)")
    parser.add_argument("--json", action="store_true", help="print a machine-readable report")
    args = parser.parse_args()
    require(0 < args.days and 0 <= args.warmup and args.days + args.warmup < 2**31, "Invalid day range")
    require(-(2**31) <= args.seed < 2**31 and args.pairs >= 1, "Invalid seed or pair count")
    require(args.workers is None or 1 <= args.workers <= 32, "Invalid worker count")
    for item in (args.scenario, args.map_pack):
        require(re.fullmatch(r"[a-zA-Z0-9_][a-zA-Z0-9._-]*", item), "Invalid scenario or map id")
    return args


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def supported(key, value):
    if key == "System.GC.HeapHardLimit" and isinstance(value, str):
        return bool(re.fullmatch(r"0x[0-9a-fA-F]{1,16}", value))
    return key.startswith("System.") and type(value) in (bool, int)


def options(path):
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    require(isinstance(data, dict) and isinstance(data.get("runtimeOptions"), dict), "Invalid runtimeOptions")
    return data["runtimeOptions"]


def client_config(bench, client, target):
    base, source = options(bench), options(client)
    require(source.get("tfm") == base["tfm"], "Client and benchmark target different frameworks")
    props = source.get("configProperties")
    require(isinstance(props, dict) and props, "Missing client configProperties")
    require(all(supported(k, v) for k, v in props.items()), "Unsupported client property name or type")
    # Keep the host, framework and roll-forward policy of this SimBench in both runs.
    base["configProperties"] = props
    target.write_text(json.dumps({"runtimeOptions": base}), encoding="utf-8")


def environment(work, workers):
    # No inherited COMPlus, profiler, startup hooks, kernel switches or user documents.
    env = {k: v for k, v in os.environ.items() if k.upper() in SYSTEM_KEYS}
    for key in ("HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TMP", "TEMP", "TMPDIR",
                "DOTNET_CLI_HOME", "XDG_CACHE_HOME", "DOF_CACHE_DIR", "DOF_VERIFICATION_DOCUMENTS"):
        directory = work / key
        directory.mkdir(parents=True)
        env[key] = str(directory)
    env.update(DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1", DOF_CORE_DIR=str(ROOT))
    if workers is not None:
        env.update(DOTNET_PROCESSOR_COUNT=str(workers), DOF_SIM_WORKERS=str(workers))
    return env


def line(lines, prefix):
    found = [s for s in lines if s.startswith(prefix + " ")]
    require(len(found) == 1, f"Missing or ambiguous {prefix.strip()}")
    return found[0][len(prefix) + 1:]


def fields(text):
    return dict(re.findall(r"(\w+)=([^\s]+)", text))


def number(token):
    result = float(token.replace(",", "."))
    require(math.isfinite(result) and result >= 0, "Invalid measurement")
    return result


def native_identity(lines):
    description, _, label = line(lines, "STRESSNATIVE").partition(" path=")
    require(fields(description).get("loaded") in ("True", "False"), "Invalid native status")
    path = Path(label)
    digest = sha(path) if path.is_absolute() and path.is_file() else None
    return {"status": description, "sha256": digest}


def parse(lines, args):
    require(line(lines, "  map_pack:") == args.map_pack, "Unexpected map")
    require(line(lines, "  scenario:").split()[0] == args.scenario, "Unexpected scenario")
    row = fields(line(lines, "STRESSROW"))
    end = fields(line(lines, "STRESSPRINT"))
    require(row["fault"] == "no" and int(row["days"]) == args.days, "Invalid stress interval")
    require(int(end["day"]) == args.days + args.warmup, "Unexpected final day")
    require(len(line(lines, "STRESSDAYS").split()) == args.days, "Incomplete day sample")
    require(re.fullmatch(r"[A-Fa-f0-9]{16}", end["fingerprint"]), "Invalid world fingerprint")
    native = native_identity(lines)
    model = {k: int(row[k]) for k in MODEL}
    model.update(day=int(end["day"]), fingerprint=end["fingerprint"], rng=int(end["rng"]), native=native)
    values = {k: number(row[k]) for k in ("wall_ms_day", "process_cpu_ms_day", "day_p95", "alloc_mb_day")}
    require(values["wall_ms_day"] > 0, "No measurable elapsed time")
    return model, values


def run(args, command, work):
    flags = [str(args.days), str(args.seed), "--scenario", args.scenario, "--map-pack", args.map_pack,
             "--stress", str(args.days), str(args.warmup), "--stress-no-save", "--stress-require-map",
             "--stress-no-profiler", "--stress-detail"]
    env = environment(work, args.workers)
    if args.kernels:
        env["DOF_KERNELS_PATH"] = str(args.kernels.resolve())
    result = subprocess.run([*command, args.bench.resolve(), *flags], cwd=ROOT, env=env,
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, encoding="utf-8", errors="replace")
    require(result.returncode == 0, f"SimBench exited with code {result.returncode}")
    model, timing = parse(result.stdout.splitlines(), args)
    if args.kernels:
        require(model["native"]["sha256"] == sha(args.kernels), "Requested native library not loaded")
    return model, timing


def compare(args, directory):
    host = shutil.which("dotnet")
    require(host, "dotnet not found")
    default = args.bench.with_suffix(".runtimeconfig.json")
    inputs = (args.bench, default, args.client)
    if args.kernels:
        inputs += (args.kernels,)
    original = tuple(map(sha, inputs))
    candidate = directory / "client.runtimeconfig.json"
    client_config(default, args.client, candidate)
    commands = {"default": [host], "client": [host, "exec", "--runtimeconfig", candidate]}
    results = []
    reference = None
    for index in range(args.pairs):
        order = ["default", "client"] if index % 2 == 0 else ["client", "default"]
        pair = {"order": order}
        for label in order:
            model, pair[label] = run(args, commands[label], directory / f"{index}-{label}")
            require(reference is None or model == reference, f"Model or native backend differs in pair {index + 1}")
            reference = model
            require(tuple(map(sha, inputs)) == original, "Benchmark or runtime configuration changed")
        pair["delta_pct"] = 100 * (pair["client"]["wall_ms_day"] / pair["default"]["wall_ms_day"] - 1)
        results.append(pair)
    return dict(scenario=args.scenario, map=args.map_pack, seed=args.seed, days=args.days, warmup=args.warmup,
                workers=args.workers, bench_sha256=original[0], original_sha256=original[1],
                client_sha256=original[2], model=reference, pairs=results,
                median_delta_pct=statistics.median(p["delta_pct"] for p in results))


def main():
    args = arguments()
    with tempfile.TemporaryDirectory(prefix="dof-bench-") as directory:
        report = compare(args, Path(directory))
    if args.json:
        print(json.dumps(report, indent=2))
        return
    print(f"Matched {args.scenario} {args.map_pack} seed={args.seed} {report['model']}")
    for p in report["pairs"]:
        print(f"{' then '.join(p['order'])}: default={p['default']['wall_ms_day']:.2f} "
              f"client={p['client']['wall_ms_day']:.2f} ms/day, change={p['delta_pct']:+.2f}%")
    print(f"Median paired change in ms/day: {report['median_delta_pct']:+.2f}% (negative is faster)")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, KeyError, OSError, IndexError) as error:
        reason = "Check file paths and read access" if isinstance(error, OSError) else str(error)
        print(f"Comparison failed: {reason}", file=sys.stderr)
        sys.exit(1)

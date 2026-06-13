"""Persistent (warm) Blender worker.

A single long-lived Blender process that pays the expensive costs ONCE -- starting
Blender, importing the standalone .mu reader, and parsing catalog.json -- then
renders an unbounded stream of jobs, eliminating the per-request cold start.

Launch (the C# BlenderWorkerPool owns one process per pool slot):

    blender --background --python worker_server.py -- \
        --catalog catalog.json --mu-lib <io_object_mu dir>

Protocol (line-oriented over stdin/stdout, so the C# wrapper can drive it):

  * On successful init the worker prints, then waits for jobs:
        KSPSV::READY <catalogVersion>
  * The driver sends ONE job per line on stdin -- a compact JSON envelope:
        {"jobId":"abc","request":"<req.json>","result":"<res.json>","out":"<dir>"}
    "request" / "result" are file paths (same request.json / result.json schema the
    one-shot render_vessel.py uses) so the C# DTOs are reused verbatim.
  * After each job the worker writes result.json and prints exactly one sentinel:
        KSPSV::DONE  <jobId>     (result.json written; check its "error" field)
        KSPSV::ERROR <jobId>     (the worker itself failed before/while writing)
  * A blank line is ignored (heartbeat); "EXIT" / EOF shuts the worker down.

Blender prints freely to stdout, so the driver must match on the "KSPSV::" prefix
rather than assuming sentinels are the only output. Each job resets the scene to
factory-empty first, giving every render the same clean state a cold worker had
while keeping the process, reader module and catalog resident.
"""

import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.append(HERE)

import bpy  # noqa: E402
import mu_build  # noqa: E402
import mu_cache  # noqa: E402
import build_catalog  # noqa: E402

READY = "KSPSV::READY"
DONE = "KSPSV::DONE"
ERROR = "KSPSV::ERROR"


def parse_args(argv):
    argv = argv[argv.index("--") + 1:] if "--" in argv else []
    args = {}
    i = 0
    while i < len(argv) - 1:
        if argv[i].startswith("--"):
            args[argv[i][2:]] = argv[i + 1]
            i += 2
        else:
            i += 1
    return args


def emit(*parts):
    """Write a single sentinel line and flush so the driver sees it immediately."""
    print(" ".join(str(p) for p in parts), flush=True)


def run_job(job, catalog, mu_reader, cache):
    """Render one job into its result file. Returns the (already written) error, if any.

    cache (MuCache) persists across jobs: read_factory_settings clears Blender state
    each job, but parsed .mu models live in this Python cache and are reused.
    """
    result = {"views": [], "missingParts": [], "skippedParts": [], "error": None}
    try:
        with open(job["request"], "r", encoding="utf-8") as handle:
            request = json.load(handle)

        # Reset to a clean, empty scene per job so prior parts/lights/cameras never
        # leak into this render -- identical starting state to a fresh cold worker.
        bpy.ops.wm.read_factory_settings(use_empty=True)
        material = mu_build.make_material()

        result = mu_build.render_request(
            request["parts"], request.get("render", {}),
            catalog, mu_reader, material, job["out"], cache,
        )
    except Exception as exc:  # noqa: BLE001 - surface any failure in result.json
        result["error"] = str(exc)

    # Non-breaking diagnostics: the C# WorkerResult ignores unknown fields, but the
    # model-cache hit rate is invaluable for tuning --mesh-cache-size under load.
    result["diagnostics"] = {"muCache": cache.stats()}

    with open(job["result"], "w", encoding="utf-8") as handle:
        json.dump(result, handle)
    return result["error"]


def _cache_size(args):
    """Cache capacity from --mesh-cache-size (CLI) or KSPSV_MESH_CACHE_SIZE (env)."""
    raw = args.get("mesh-cache-size") or os.environ.get("KSPSV_MESH_CACHE_SIZE") or "128"
    try:
        return max(1, int(raw))
    except (TypeError, ValueError):
        return 128


def main():
    args = parse_args(sys.argv)
    try:
        mu_reader = mu_build.import_reader(args.get("mu-lib", ""))
        catalog, version = build_catalog.load_catalog(args["catalog"])
    except Exception as exc:  # noqa: BLE001 - init failure is fatal; report and exit
        emit(ERROR, "init", str(exc))
        sys.exit(1)

    cache = mu_cache.MuCache(_cache_size(args))
    emit(READY, version or "unknown")

    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        if line in ("EXIT", "SHUTDOWN"):
            break

        try:
            job = json.loads(line)
        except json.JSONDecodeError as exc:
            emit(ERROR, "?", f"bad job envelope: {exc}")
            continue

        job_id = job.get("jobId", "?")
        try:
            run_job(job, catalog, mu_reader, cache)
            # result.json is the source of truth (incl. per-job render errors); DONE
            # only means the worker stayed healthy and produced the file.
            emit(DONE, job_id)
        except Exception as exc:  # noqa: BLE001 - keep the worker alive for the next job
            emit(ERROR, job_id, str(exc))


if __name__ == "__main__":
    main()

"""Blender background worker: assemble a vessel from .mu models and render views.

Invoked by the API as:

    blender --background --python render_vessel.py -- \
        --request request.json --result result.json --out <dir> \
        --catalog catalog.json --mu-lib <io_object_mu dir>

Parts are resolved by name against catalog.json (produced by build_catalog.py),
their .mu models are read with io_object_mu's standalone mu.py, placed with the
validated Unity->Blender transform, and rendered. Results (per-view PNGs +
missing parts) are written to result.json for the C# BlenderVesselRenderer.

This is the one-shot (cold) entry point; the actual assembly/render logic lives
in mu_build so the persistent warm worker renders through the exact same code.
"""

import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.append(HERE)

import bpy  # noqa: E402
import mu_build  # noqa: E402
import build_catalog  # noqa: E402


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


def main():
    args = parse_args(sys.argv)
    result_path = args["result"]
    out_dir = args["out"]
    result = {"views": [], "missingParts": [], "skippedParts": [], "error": None}

    try:
        with open(args["request"], "r", encoding="utf-8") as handle:
            request = json.load(handle)
        catalog, _version = build_catalog.load_catalog(args["catalog"])

        mu_reader = mu_build.import_reader(args.get("mu-lib", ""))
        bpy.ops.wm.read_factory_settings(use_empty=True)
        material = mu_build.make_material()

        result = mu_build.render_request(
            request["parts"], request.get("render", {}),
            catalog, mu_reader, material, out_dir,
        )
    except Exception as exc:  # noqa: BLE001 - surface any failure to the API
        result["error"] = str(exc)

    _write(result_path, result)


def _write(result_path, result):
    with open(result_path, "w", encoding="utf-8") as handle:
        json.dump(result, handle)


if __name__ == "__main__":
    main()

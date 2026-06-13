"""Validation/dev harness: render a single .mu or a full vessel from GameData.

Thin wrapper over the production helpers (mu_build + build_catalog + ksp_transform)
so it stays in lock-step with the real worker. Renders directly from GameData
without needing a pre-built catalog file.

Single part:
    blender -b -P validate_render.py -- --mu <model.mu> --out <dir> --mu-lib <io_object_mu>

Full vessel:
    blender -b -P validate_render.py -- --request <request.json> \
        --gamedata <GameData> --out <dir> --mu-lib <io_object_mu>
"""

import json
import os
import sys

from mathutils import Matrix

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.append(HERE)

import bpy  # noqa: E402
import mu_build  # noqa: E402
import build_catalog  # noqa: E402
import ksp_transform  # noqa: E402

DEFAULT_VIEWS = [
    {"name": "front", "azimuth": 0, "elevation": 0},
    {"name": "side", "azimuth": 90, "elevation": 0},
    {"name": "top", "azimuth": 0, "elevation": 89},
    {"name": "iso", "azimuth": 35, "elevation": 25},
]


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
    out_dir = args["out"]
    os.makedirs(out_dir, exist_ok=True)

    bpy.ops.wm.read_factory_settings(use_empty=True)
    mu_reader = mu_build.import_reader(args.get("mu-lib", os.path.join(HERE, "..", "external", "io_object_mu")))
    material = mu_build.make_material()
    width, height = int(args.get("width", "512")), int(args.get("height", "512"))
    mu_build.configure_engine(width, height)

    if "mu" in args:
        _root, created = mu_build.load_mu(mu_reader, args["mu"], "part", material, deployed=True)
        print(f"[validate] built {len(created)} mesh object(s)")
        mu_build.render_views(DEFAULT_VIEWS, out_dir, created)
        return

    with open(args["request"], "r", encoding="utf-8") as handle:
        request = json.load(handle)
    parts = request["parts"]
    needed = {p["name"] for p in parts}

    print(f"[validate] resolving {len(needed)} unique part names from GameData...")
    full = build_catalog.build(args["gamedata"])
    catalog = {name: full[name] for name in needed if name in full}
    print(f"[validate] catalog resolved {len(catalog)}/{len(needed)} names")

    mesh_objects = []
    missing = []
    for part in parts:
        entry = catalog.get(part["name"])
        if entry is None:
            missing.append(part["name"])
            continue
        part_root = bpy.data.objects.new(f"{part['name']}_{part['index']}", None)
        bpy.context.collection.objects.link(part_root)
        part_root.matrix_world = ksp_transform.part_world_matrix(
            part["position"], part["rotation"], part["mirror"]
        )
        for model in entry["models"]:
            if not os.path.isfile(model["path"]):
                continue
            child_root, created = mu_build.load_mu(
                mu_reader, model["path"], part["name"], material, part.get("deployed", False)
            )
            child_root.parent = part_root
            child_root.matrix_local = (
                ksp_transform.part_world_matrix(model["position"], [0, 0, 0, 1], [1, 1, 1])
                @ Matrix.Scale(entry.get("rescale", 1.0), 4)
            )
            mesh_objects.extend(created)

    views = request.get("render", {}).get("views") or DEFAULT_VIEWS
    mu_build.render_views(views, out_dir, mesh_objects)
    print(f"[validate] missing parts: {missing}")


if __name__ == "__main__":
    main()

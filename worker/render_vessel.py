"""Blender background worker: assemble a vessel from .mu models and render views.

Invoked by the API as:

    blender --background --python render_vessel.py -- \
        --request request.json --result result.json --out <dir> \
        --catalog catalog.json --mu-lib <io_object_mu dir>

Parts are resolved by name against catalog.json (produced by build_catalog.py),
their .mu models are read with io_object_mu's standalone mu.py, placed with the
validated Unity->Blender transform, and rendered. Results (per-view PNGs +
missing parts) are written to result.json for the C# BlenderVesselRenderer.
"""

import json
import os
import sys

from mathutils import Matrix

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.append(HERE)

import bpy  # noqa: E402
import mu_build  # noqa: E402
import ksp_transform  # noqa: E402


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


def assemble(parts, catalog, mu_reader, material):
    """Place every resolvable part.

    Returns (mesh_objects, missing, skipped):
      missing - name absent from the catalog entirely.
      skipped - in the catalog but no loadable .mu model (e.g. legacy .DAE/.mbm).
    """
    mesh_objects = []
    missing = []
    skipped = []
    # Parts that are a parent of another part have something attached below them,
    # so their engine/decoupler shroud should stay visible (KSP shows it then).
    has_children = {p["parent"] for p in parts if p["parent"] != p["index"]}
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

        # Hide geometry the active part variant disables (e.g. the Orange tank
        # body on a BlackAndWhite tank) plus the shroud on a terminal part, and
        # swap in the variant's diffuse texture when it overrides one.
        #
        # Mesh hiding falls back to the base variant so overlapping variant bodies
        # never render together. The texture override is applied ONLY for an
        # explicitly selected variant: when a save omits the variant (some parts
        # store an empty moduleVariantName), the .mu's baked texture is the right
        # default and forcing the base variant's swap would mis-skin the part.
        hide = set()
        texture_override = None
        explicit_variant = part.get("variant")
        active_variant = explicit_variant or entry.get("baseVariant")
        if active_variant:
            hide.update((entry.get("variantHidden") or {}).get(active_variant, []))
        if explicit_variant:
            texture_override = (entry.get("variantTextures") or {}).get(explicit_variant)
        if part["index"] not in has_children:
            hide.update(entry.get("jettison") or [])
        hide_names = hide or None

        placed_any = False
        for model in entry["models"]:
            # The .mu reader only handles .mu; legacy formats are skipped, not fatal.
            if os.path.splitext(model["path"])[1].lower() != ".mu" or not os.path.isfile(model["path"]):
                continue
            child_root, created = mu_build.load_mu(
                mu_reader, model["path"], part["name"], material,
                part.get("deployed", False), hide_names, texture_override,
            )
            child_root.parent = part_root
            # cfg MODEL offset is Unity-space; convert and apply rescale.
            child_root.matrix_local = (
                ksp_transform.part_world_matrix(model["position"], [0, 0, 0, 1], [1, 1, 1])
                @ Matrix.Scale(entry.get("rescale", 1.0), 4)
            )
            mesh_objects.extend(created)
            placed_any = True

        if not placed_any:
            skipped.append(part["name"])

    return mesh_objects, missing, skipped


def main():
    args = parse_args(sys.argv)
    result_path = args["result"]
    out_dir = args["out"]
    result = {"views": [], "missingParts": [], "skippedParts": [], "error": None}

    try:
        with open(args["request"], "r", encoding="utf-8") as handle:
            request = json.load(handle)
        with open(args["catalog"], "r", encoding="utf-8") as handle:
            catalog = json.load(handle)

        mu_reader = mu_build.import_reader(args.get("mu-lib", ""))
        bpy.ops.wm.read_factory_settings(use_empty=True)
        material = mu_build.make_material()

        settings = request.get("render", {})
        mu_build.configure_engine(
            settings.get("width", 512), settings.get("height", 512), settings.get("format", "png")
        )

        mesh_objects, missing, skipped = assemble(request["parts"], catalog, mu_reader, material)
        result["missingParts"] = missing
        result["skippedParts"] = skipped

        if not mesh_objects:
            # Nothing renderable; let the API decide how to report it.
            _write(result_path, result)
            return

        views = settings.get("views") or [
            {"name": "front", "azimuth": 0, "elevation": 0},
            {"name": "side", "azimuth": 90, "elevation": 0},
            {"name": "top", "azimuth": 0, "elevation": 89},
            {"name": "iso", "azimuth": 35, "elevation": 25},
        ]
        result["views"] = mu_build.render_views(
            views, out_dir, mesh_objects,
            settings.get("format", "png"), settings.get("background", "transparent"),
        )

    except Exception as exc:  # noqa: BLE001 - surface any failure to the API
        result["error"] = str(exc)

    _write(result_path, result)


def _write(result_path, result):
    with open(result_path, "w", encoding="utf-8") as handle:
        json.dump(result, handle)


if __name__ == "__main__":
    main()

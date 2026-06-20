"""Build a part catalog (catalog.json) from a KSP GameData tree.

Pure CPython, no Blender required. Scans every PART config and records the
.mu model path(s) + cfg MODEL offsets + rescaleFactor + variant names, keyed by
the dotted part id that vessel/save files use (cfg "Decoupler_0" -> "Decoupler.0").

Usage:
    python build_catalog.py --gamedata "<GameData>" --out "<catalog.json>"

LICENSING: reads a user's own licensed KSP install and emits only local file
paths + metadata. It must never copy or redistribute game assets.
"""

import argparse
import hashlib
import json
import os
import sys
from datetime import datetime, timezone

import ksp_cfg

# Bump whenever the per-part entry shape changes (new fields, semantics) so a catalog
# built by older code is detected as stale and rebuilt. v2 added Breaking Ground servo
# metadata; v3 reduced it to just the moving transform name (the pose now comes from the
# save's servoTransformPosition/Rotation); v4 added the optional "lod" pointer that
# bake_lod.py writes (a per-part low-res GLB for the fast render route), absent until baked.
SCHEMA_VERSION = 4

# KSP ships .dds replacements for legacy textures; prefer it, then common formats.
_TEXTURE_EXTS = (".dds", ".png", ".tga", ".jpg", ".jpeg", ".tif", ".tiff")


def parse_variants(part_node):
    """Return (base_variant, {variant: [hidden objects]}, {variant: mainTextureURL}).

    ModulePartVariants toggles named GAMEOBJECTS per variant. A single .mu often
    bundles the geometry for every variant (e.g. a tank's White and Orange bodies)
    and KSP shows only the active one, so objects flagged "false" must be hidden.
    A variant may also carry a TEXTURE override that swaps the main (diffuse)
    texture; we capture mainTextureURL so the worker can apply it.
    """
    base = None
    hidden = {}
    textures = {}
    for module in ksp_cfg.child_nodes(part_node, "MODULE"):
        if ksp_cfg.node_value(module, "name") != "ModulePartVariants":
            continue
        if base is None:
            base = ksp_cfg.node_value(module, "baseVariant")
        for variant in ksp_cfg.child_nodes(module, "VARIANT"):
            vname = ksp_cfg.node_value(variant, "name")
            if not vname:
                continue
            off = []
            for gameobjects in ksp_cfg.child_nodes(variant, "GAMEOBJECTS"):
                for key, value in gameobjects["values"]:
                    if value.strip().lower() == "false":
                        off.append(key.strip())
            hidden[vname] = off
            for tex in ksp_cfg.child_nodes(variant, "TEXTURE"):
                url = ksp_cfg.node_value(tex, "mainTextureURL")
                if url:
                    textures[vname] = url
    return base, hidden, textures


def resolve_texture_url(gamedata, url):
    """Resolve a GameData-relative texture URL (no extension) to a file path."""
    rel = url.replace("\\", "/").strip().split("/")
    base = os.path.join(gamedata, *rel)
    for ext in _TEXTURE_EXTS:
        if os.path.isfile(base + ext):
            return base + ext
    return None


_SERVO_MODULES = (
    "ModuleRoboticServoPiston",
    "ModuleRoboticServoHinge",
    "ModuleRoboticRotationServo",
    "ModuleRoboticServoRotor",
)


def parse_servo(part_node):
    """Breaking Ground robotic servo metadata, or None.

    Returns {transform}: the name of the moving joint (servoTransformName). The joint's
    actual pose comes per-vessel from the save (servoTransformPosition/Rotation) and is
    applied by the worker, so only the transform name is needed here to locate it.
    """
    for module in ksp_cfg.child_nodes(part_node, "MODULE"):
        if ksp_cfg.node_value(module, "name") not in _SERVO_MODULES:
            continue
        transform = ksp_cfg.node_value(module, "servoTransformName")
        if transform:
            return {"transform": transform}
    return None


def jettison_names(part_node):
    """Mesh names of engine/decoupler shrouds (ModuleJettison.jettisonName).

    KSP only shows these interstage fairings when a part is attached to the
    module's bottom node; otherwise the shroud is hidden and the engine bell is
    exposed. The worker uses this list to suppress the shroud on terminal parts.
    """
    names = []
    for module in ksp_cfg.child_nodes(part_node, "MODULE"):
        if ksp_cfg.node_value(module, "name") == "ModuleJettison":
            raw = ksp_cfg.node_value(module, "jettisonName")
            if raw:
                names.extend(n.strip() for n in raw.split(",") if n.strip())
    return names


def build(gamedata):
    catalog = {}
    for name, part_node, cfg_dir, _cfg_path in ksp_cfg.find_part_nodes(gamedata):
        if name in catalog:
            continue
        rescale = float(ksp_cfg.node_value(part_node, "rescaleFactor", "1") or "1")
        models = ksp_cfg.resolve_models(part_node, cfg_dir, gamedata)
        base_variant, variant_hidden, variant_texture_urls = parse_variants(part_node)
        variant_textures = {}
        for vname, url in variant_texture_urls.items():
            path = resolve_texture_url(gamedata, url)
            if path is not None:
                variant_textures[vname] = path
        catalog[name] = {
            "models": [
                {
                    "path": m["path"],
                    "position": list(m["position"]),
                    "rotation": list(m["rotation"]),
                    "scale": list(m["scale"]),
                }
                for m in models
            ],
            "rescale": rescale,
            "variants": list(variant_hidden.keys()),
            "baseVariant": base_variant,
            "variantHidden": variant_hidden,
            "variantTextures": variant_textures,
            "jettison": jettison_names(part_node),
            "servo": parse_servo(part_node),
        }
    return catalog


def compute_version(catalog):
    """Content hash of the catalog, stable across rebuilds with identical parts.

    Used to detect catalog changes so cached render results can self-heal when the
    underlying part data shifts. Independent of build time or file ordering.
    """
    blob = json.dumps(catalog, sort_keys=True, separators=(",", ":")).encode("utf-8")
    return hashlib.sha256(blob).hexdigest()


def write_catalog(path, catalog):
    """Write the wrapped catalog document ({version, parts, ...}). Returns version."""
    document = {
        "version": compute_version(catalog),
        "schemaVersion": SCHEMA_VERSION,
        "generator": "build_catalog",
        "builtAt": datetime.now(timezone.utc).isoformat(),
        "partCount": len(catalog),
        "parts": catalog,
    }
    with open(path, "w", encoding="utf-8") as handle:
        json.dump(document, handle, indent=1)
    return document["version"]


def load_catalog(path):
    """Load a catalog file as (parts_dict, version_or_None).

    Tolerates both the wrapped shape ({"version", "parts": {...}}) and the legacy
    flat shape ({name: entry}) so older catalog.json files still load.
    """
    with open(path, "r", encoding="utf-8") as handle:
        data = json.load(handle)
    if isinstance(data, dict) and isinstance(data.get("parts"), dict):
        return data["parts"], data.get("version")
    return data, None


def is_schema_current(path):
    """True if the catalog at path was built with the current SCHEMA_VERSION."""
    try:
        # utf-8-sig tolerates a BOM so a hand-edited catalog never forces a false rebuild.
        with open(path, "r", encoding="utf-8-sig") as handle:
            data = json.load(handle)
    except (OSError, ValueError):
        return False
    return isinstance(data, dict) and data.get("schemaVersion") == SCHEMA_VERSION


def main():
    parser = argparse.ArgumentParser(description="Build a KSP part catalog.json")
    parser.add_argument("--gamedata")
    parser.add_argument("--out")
    parser.add_argument(
        "--check",
        metavar="CATALOG",
        help="Exit 0 if the catalog's schemaVersion matches this code, else 1 (no build).",
    )
    args = parser.parse_args()

    if args.check:
        sys.exit(0 if is_schema_current(args.check) else 1)

    if not args.gamedata or not args.out:
        parser.error("--gamedata and --out are required when not using --check")

    catalog = build(args.gamedata)
    version = write_catalog(args.out, catalog)
    print(f"wrote {args.out} with {len(catalog)} parts (version {version[:12]})")


if __name__ == "__main__":
    main()

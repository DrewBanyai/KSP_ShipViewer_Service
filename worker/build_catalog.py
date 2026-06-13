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
import json
import os

import ksp_cfg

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
        }
    return catalog


def main():
    parser = argparse.ArgumentParser(description="Build a KSP part catalog.json")
    parser.add_argument("--gamedata", required=True)
    parser.add_argument("--out", required=True)
    args = parser.parse_args()

    catalog = build(args.gamedata)
    with open(args.out, "w", encoding="utf-8") as handle:
        json.dump(catalog, handle, indent=1)
    print(f"wrote {args.out} with {len(catalog)} parts")


if __name__ == "__main__":
    main()

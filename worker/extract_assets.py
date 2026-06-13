"""Extract the assets a vessel renderer needs out of a KSP install into a single,
self-contained folder inside the project.

It copies, for every part in the catalog, the .mu model(s), every texture those
models reference, any ModulePartVariants texture overrides, and the defining
.cfg file(s) into a minimal "GameData" mirror under the output folder. Relative
paths under GameData are preserved, so the renderer's texture resolution keeps
working unchanged and the mirror is a drop-in (trimmed) GameData. Finally it runs
build_catalog against the mirror to emit catalog.local.json.

Re-running is incremental and additive: a file is copied only when it is missing
or the source is newer/different size, so installing more mods and re-running
just adds the new parts, models and textures.

Usage:
    python extract_assets.py --gamedata "<install GameData>" \
        [--out "<asset-library>"] [--catalog "<catalog.json>"] \
        [--out-catalog "<catalog.local.json>"] [--mu-lib "<io_object_mu>"]

LICENSING: the copied files are copyrighted KSP/mod assets. Keep the output
folder out of source control (the project's .gitignore already ignores
asset-library/). Never commit or redistribute game assets.
"""

import argparse
import json
import os
import shutil
import sys

import build_catalog
import ksp_assets
import ksp_cfg

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT_ROOT = os.path.dirname(HERE)


def _under_root(path, root):
    """True if path is inside root (case-insensitive, normalized)."""
    path = os.path.normcase(os.path.normpath(path))
    root = os.path.normcase(os.path.normpath(root))
    return path == root or path.startswith(root + os.sep)


def _needs_copy(src, dst):
    if not os.path.exists(dst):
        return True
    try:
        s, d = os.stat(src), os.stat(dst)
    except OSError:
        return True
    # 2s slack avoids churn from FAT/NTFS timestamp granularity differences.
    return s.st_size != d.st_size or s.st_mtime > d.st_mtime + 2


def _mu_texture_files(mu_reader, mu_path):
    """Resolve every texture a .mu references to actual files on disk."""
    files = []
    try:
        mu = mu_reader.Mu()
        if mu.read(mu_path) is None:
            return files
    except Exception as exc:  # noqa: BLE001 - a bad model shouldn't abort extraction
        print(f"  ! could not read {mu_path}: {exc}")
        return files
    mu_dir = os.path.dirname(mu_path)
    root = ksp_assets.gamedata_root(mu_path)
    for tex in getattr(mu, "textures", None) or []:
        resolved = ksp_assets.resolve_texture(mu_dir, root, tex.name)
        if resolved:
            files.append(resolved)
    return files


def collect_sources(catalog, gamedata, mu_reader):
    """Return the set of absolute source files to mirror for the whole catalog."""
    sources = set()

    # The defining .cfg for every cataloged part (one cfg may define several).
    catalog_names = set(catalog.keys())
    for name, _node, _dir, cfg_path in ksp_cfg.find_part_nodes(gamedata):
        if name in catalog_names:
            sources.add(cfg_path)

    for entry in catalog.values():
        for model in entry.get("models", []):
            mu_path = model["path"]
            if os.path.splitext(mu_path)[1].lower() == ".mu" and os.path.isfile(mu_path):
                sources.add(mu_path)
                sources.update(_mu_texture_files(mu_reader, mu_path))
        for tex_path in (entry.get("variantTextures") or {}).values():
            if os.path.isfile(tex_path):
                sources.add(tex_path)
    return sources


def mirror(sources, gamedata, mirror_gamedata):
    copied = skipped = outside = 0
    for src in sorted(sources):
        if not _under_root(src, gamedata):
            print(f"  ! outside GameData, not mirrored: {src}")
            outside += 1
            continue
        rel = os.path.relpath(src, gamedata)
        dst = os.path.join(mirror_gamedata, rel)
        if _needs_copy(src, dst):
            os.makedirs(os.path.dirname(dst), exist_ok=True)
            shutil.copy2(src, dst)
            copied += 1
        else:
            skipped += 1
    return copied, skipped, outside


def main():
    parser = argparse.ArgumentParser(description="Extract KSP render assets into the project.")
    parser.add_argument("--gamedata", required=True, help="Source KSP GameData directory")
    parser.add_argument("--out", default=os.path.join(PROJECT_ROOT, "asset-library"),
                        help="Asset library root (a GameData/ mirror is created inside it)")
    parser.add_argument("--catalog", default=None,
                        help="Existing catalog.json to drive extraction (built from --gamedata if omitted)")
    parser.add_argument("--out-catalog", default=None,
                        help="Where to write the local catalog (default <out>/catalog.local.json)")
    parser.add_argument("--mu-lib", default=os.path.join(PROJECT_ROOT, "external", "io_object_mu"),
                        help="io_object_mu directory containing the standalone mu.py")
    args = parser.parse_args()

    gamedata = os.path.normpath(args.gamedata)
    mirror_gamedata = os.path.join(args.out, "GameData")
    out_catalog = args.out_catalog or os.path.join(args.out, "catalog.local.json")

    if args.catalog and os.path.isfile(args.catalog):
        print(f"loading catalog {args.catalog}")
        with open(args.catalog, "r", encoding="utf-8") as handle:
            catalog = json.load(handle)
    else:
        print(f"building catalog from {gamedata}")
        catalog = build_catalog.build(gamedata)
    print(f"catalog has {len(catalog)} parts")

    if args.mu_lib and args.mu_lib not in sys.path:
        sys.path.append(args.mu_lib)
    import mu as mu_reader

    print("resolving source files (.cfg, .mu, textures)...")
    sources = collect_sources(catalog, gamedata, mu_reader)
    print(f"{len(sources)} unique source files")

    os.makedirs(mirror_gamedata, exist_ok=True)
    copied, skipped, outside = mirror(sources, gamedata, mirror_gamedata)
    print(f"mirrored to {mirror_gamedata}: {copied} copied, {skipped} up-to-date"
          + (f", {outside} skipped (outside GameData)" if outside else ""))

    print("rebuilding local catalog from the mirror...")
    local = build_catalog.build(mirror_gamedata)
    with open(out_catalog, "w", encoding="utf-8") as handle:
        json.dump(local, handle, indent=1)
    print(f"wrote {out_catalog} with {len(local)} parts")


if __name__ == "__main__":
    main()

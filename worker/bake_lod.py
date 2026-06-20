"""Bake a low-resolution (LOD) GLB for every catalog part, run inside Blender.

For each part in catalog.json this builds the part's default appearance from its .mu
model(s), decimates the meshes, downscales the textures, and exports a single self-
contained .glb (mesh + embedded textures) to the LOD directory. The GLB path is then
written back into the catalog under each part's "lod" key so the renderer's fast route
(and, later, a browser model-export route) can load the cheap copy instead of the full
.mu + full-size textures.

Invoked from docker/entrypoint.sh after the catalog is built:

    blender --background --python bake_lod.py -- \
        --catalog catalog.json --lod-dir <dir> --mu-lib <io_object_mu dir> \
        [--ratio 0.5] [--texture-max 256] [--force]

Re-running is incremental: a part is rebaked only when its GLB is missing/older than the
source .mu or --force is given, so restarts stay fast. The catalog is rewritten once at
the end so the "lod" pointers are persisted alongside the part data.

LICENSING: like build_catalog/extract_assets, this reads a user's own licensed assets and
writes derived low-res models into their own LOD directory. It must never redistribute
game assets; the LOD directory (like asset-library/) stays out of source control.
"""

import argparse
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.append(HERE)

import bpy  # noqa: E402

import build_catalog  # noqa: E402
import mu_build  # noqa: E402


def parse_args(argv):
    argv = argv[argv.index("--") + 1:] if "--" in argv else []
    parser = argparse.ArgumentParser(description="Bake per-part low-res GLBs for the catalog.")
    parser.add_argument("--catalog", required=True, help="catalog.json to read and annotate")
    parser.add_argument("--lod-dir", required=True, help="output directory for per-part .glb files")
    parser.add_argument("--mu-lib", default="", help="io_object_mu directory containing mu.py")
    parser.add_argument("--ratio", type=float, default=0.5,
                        help="decimate collapse ratio (0-1); 0.5 keeps ~half the polygons")
    parser.add_argument("--texture-max", type=int, default=256,
                        help="longest texture edge in pixels; larger textures are downscaled")
    parser.add_argument("--force", action="store_true", help="rebake even when the GLB is up to date")
    parser.add_argument("--limit", type=int, default=0,
                        help="bake at most N parts (0 = all); handy for a quick smoke test")
    return parser.parse_args(argv)


def safe_filename(name):
    """A filesystem-safe stem for a dotted part name (e.g. 'fuelTank.long' -> 'fuelTank.long')."""
    keep = "-_.()"
    return "".join(c if (c.isalnum() or c in keep) else "_" for c in name) or "part"


def source_mtime(entry):
    """Newest mtime among a part's loadable .mu models, or None when it has none."""
    newest = None
    for model in entry.get("models", []):
        path = model.get("path", "")
        if os.path.splitext(path)[1].lower() == ".mu" and os.path.isfile(path):
            mtime = os.path.getmtime(path)
            newest = mtime if newest is None else max(newest, mtime)
    return newest


def is_up_to_date(glb_path, src_mtime):
    """True when an existing GLB is newer than its newest source model (skip the rebake)."""
    if not os.path.isfile(glb_path):
        return False
    if src_mtime is None:
        return True
    return os.path.getmtime(glb_path) >= src_mtime


def face_count(objects):
    return sum(len(o.data.polygons) for o in objects if o.type == "MESH" and o.data)


def decimate_objects(objects, ratio):
    """Apply a COLLAPSE decimate modifier to every mesh, in place."""
    if ratio >= 1.0:
        return
    for obj in objects:
        if obj.type != "MESH" or not obj.data or not obj.data.polygons:
            continue
        modifier = obj.modifiers.new("lod_decimate", type="DECIMATE")
        modifier.decimate_type = "COLLAPSE"
        modifier.ratio = max(0.0, min(1.0, ratio))
        bpy.context.view_layer.objects.active = obj
        bpy.ops.object.modifier_apply(modifier=modifier.name)


def downscale_images(max_dim):
    """Downscale every loaded image so its longest edge is at most max_dim pixels.

    Operates on bpy.data.images: the scene was reset to empty before this part was built, so the
    only images present belong to the part currently being baked.
    """
    for image in list(bpy.data.images):
        try:
            width, height = image.size
        except (AttributeError, ValueError):
            continue
        longest = max(width, height)
        if longest <= max_dim or longest == 0:
            continue
        scale = max_dim / float(longest)
        image.scale(max(1, int(width * scale)), max(1, int(height * scale)))


def export_glb(filepath):
    """Export the whole (single-part) scene to a binary GLB with embedded textures."""
    mu_build._ensure_gltf_addon()
    os.makedirs(os.path.dirname(filepath), exist_ok=True)
    bpy.ops.export_scene.gltf(
        filepath=filepath,
        export_format="GLB",
        export_apply=False,      # modifiers were already applied by decimate_objects
        export_yup=True,         # match the importer so the render round-trip is identity
    )


def bake_part(name, entry, mu_reader, lod_dir, ratio, texture_max, force):
    """Bake one part to a GLB and return its lod metadata dict, or None when it has no model."""
    glb_path = os.path.join(lod_dir, safe_filename(name) + ".glb")
    src_mtime = source_mtime(entry)

    if not force and is_up_to_date(glb_path, src_mtime):
        return {"glb": glb_path, "rebaked": False}

    # Clean, empty scene so this part's meshes/images are the only ones present. This wipes ALL
    # Blender data, so the fallback material must be (re)created AFTER the reset, per part.
    bpy.ops.wm.read_factory_settings(use_empty=True)
    material = mu_build.make_material()
    part_root, mesh_objects = mu_build.build_part_isolated(entry, mu_reader, material)
    if not mesh_objects:
        return None

    before = face_count(mesh_objects)
    decimate_objects(mesh_objects, ratio)
    after = face_count(mesh_objects)
    downscale_images(texture_max)
    export_glb(glb_path)

    return {
        "glb": glb_path,
        "faces": after,
        "sourceFaces": before,
        "textureMax": texture_max,
        "ratio": ratio,
        "rebaked": True,
    }


def main():
    args = parse_args(sys.argv)
    catalog, _version = build_catalog.load_catalog(args.catalog)
    mu_reader = mu_build.import_reader(args.mu_lib)
    os.makedirs(args.lod_dir, exist_ok=True)

    items = sorted(catalog.items())
    if args.limit and args.limit > 0:
        items = items[:args.limit]
    total = len(items)
    baked = skipped = no_model = failed = 0
    # Only rewrite the catalog when an "lod" pointer actually changes. A no-op restart must
    # leave the file byte-identical so the C# render cache (keyed on per-part signatures) is
    # not needlessly invalidated.
    changed = False
    for index, (name, entry) in enumerate(items, start=1):
        existing = entry.get("lod") if isinstance(entry.get("lod"), dict) else None
        try:
            lod = bake_part(name, entry, mu_reader,
                            args.lod_dir, args.ratio, args.texture_max, args.force)
        except Exception as exc:  # noqa: BLE001 - one bad part must not abort the whole bake
            print(f"  ! [{index}/{total}] {name}: bake failed: {exc}", flush=True)
            if entry.get("lod") is not None:
                entry["lod"] = None
                changed = True
            failed += 1
            continue

        if lod is None:
            if entry.get("lod") is not None:
                entry["lod"] = None
                changed = True
            no_model += 1
            continue

        if lod.pop("rebaked", False):
            entry["lod"] = lod
            changed = True
            baked += 1
            print(f"  [{index}/{total}] {name}: {lod.get('sourceFaces', '?')} -> "
                  f"{lod.get('faces', '?')} faces", flush=True)
        elif existing and existing.get("glb") == lod["glb"]:
            # Already baked and up to date: keep the richer existing metadata untouched.
            skipped += 1
        else:
            # GLB exists (e.g. from a persisted volume) but the freshly built catalog lost its
            # pointer; restore a minimal one without an expensive rebake.
            entry["lod"] = {"glb": lod["glb"]}
            changed = True
            skipped += 1

    if changed:
        build_catalog.write_catalog(args.catalog, catalog)
        print("Catalog updated with LOD pointers.", flush=True)
    else:
        print("Catalog LOD pointers already current; left unchanged.", flush=True)
    print(f"LOD bake complete: {baked} baked, {skipped} up-to-date, "
          f"{no_model} without a model, {failed} failed (of {total} parts).", flush=True)


if __name__ == "__main__":
    main()

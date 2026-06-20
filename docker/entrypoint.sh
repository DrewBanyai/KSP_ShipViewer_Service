#!/usr/bin/env bash
# Container entrypoint: ensure a catalog with container-local model paths exists, then
# start the API. The committed catalog.local.json holds Windows host paths, so it cannot
# be reused inside the container -- we rebuild against the mounted GameData instead.
set -euo pipefail

CATALOG_PATH="${Blender__CatalogPath:-/data/catalog.json}"
GAMEDATA_PATH="${GAMEDATA_PATH:-/assets/GameData}"
LOD_DIR="${KSPSV_LOD_DIR:-/data/lod}"
MU_LIB="${Blender__MuReaderPath:-/mu}"
BLENDER_BIN="${Blender__ExecutablePath:-blender}"
LOD_RATIO="${KSPSV_LOD_RATIO:-0.5}"
LOD_TEXTURE_MAX="${KSPSV_LOD_TEXTURE_MAX:-256}"
LOD_LIMIT="${KSPSV_LOD_LIMIT:-0}"   # >0 bakes only the first N parts (quick smoke test)

mkdir -p "$(dirname "$CATALOG_PATH")"

if [[ ! -d "$GAMEDATA_PATH" ]]; then
    echo "FATAL: GameData not found at '$GAMEDATA_PATH'. Mount your asset-library/GameData there." >&2
    exit 1
fi

# Rebuild when the catalog is missing or was produced by an older catalog schema
# (e.g. before a new per-part field was added); otherwise reuse it so restarts are
# fast. Delete the file (or the data volume) to force a refresh after asset changes.
if [[ ! -f "$CATALOG_PATH" ]]; then
    echo "Building part catalog from $GAMEDATA_PATH ..."
    python3 /app/worker/build_catalog.py --gamedata "$GAMEDATA_PATH" --out "$CATALOG_PATH"
elif ! python3 /app/worker/build_catalog.py --check "$CATALOG_PATH"; then
    echo "Catalog schema is out of date; rebuilding from $GAMEDATA_PATH ..."
    python3 /app/worker/build_catalog.py --gamedata "$GAMEDATA_PATH" --out "$CATALOG_PATH"
else
    echo "Reusing existing catalog at $CATALOG_PATH"
fi

# Bake a low-res GLB per part for the fast render route (/v1/vessels/render/fast). This runs
# Blender once over the whole catalog; it is incremental, so a part is only rebaked when its
# model changed (or KSPSV_LOD_SKIP_BAKE forces it off). The GLBs persist in $LOD_DIR (the /data
# volume), and the catalog's per-part "lod" pointers are written in place.
if [[ "${KSPSV_LOD_SKIP_BAKE:-0}" == "1" ]]; then
    echo "Skipping LOD bake (KSPSV_LOD_SKIP_BAKE=1)."
else
    echo "Baking low-res LOD models into $LOD_DIR ..."
    "$BLENDER_BIN" --background --python /app/worker/bake_lod.py -- \
        --catalog "$CATALOG_PATH" --lod-dir "$LOD_DIR" --mu-lib "$MU_LIB" \
        --ratio "$LOD_RATIO" --texture-max "$LOD_TEXTURE_MAX" --limit "$LOD_LIMIT" \
        || echo "WARNING: LOD bake failed; the fast route will fall back to full-res models." >&2
fi

exec dotnet /app/KspShipViewer.Api.dll

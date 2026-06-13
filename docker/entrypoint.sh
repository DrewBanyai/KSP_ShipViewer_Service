#!/usr/bin/env bash
# Container entrypoint: ensure a catalog with container-local model paths exists, then
# start the API. The committed catalog.local.json holds Windows host paths, so it cannot
# be reused inside the container -- we rebuild against the mounted GameData instead.
set -euo pipefail

CATALOG_PATH="${Blender__CatalogPath:-/data/catalog.json}"
GAMEDATA_PATH="${GAMEDATA_PATH:-/assets/GameData}"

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

exec dotnet /app/KspShipViewer.Api.dll

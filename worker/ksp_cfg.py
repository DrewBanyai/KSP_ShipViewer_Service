"""Pure-Python KSP ConfigNode parsing and part/model resolution.

No Blender (bpy) dependency, so it can be used both inside Blender and by plain
CPython tooling. Mirrors the C# ConfigNodeParser / RenderJobBuilder shape.
"""

import os


def parse_config_nodes(text):
    """Parse KSP ConfigNode text into a tree of {name, values, nodes}."""
    # Many KSP cfgs are saved UTF-8 with a BOM; strip it so the first token
    # (often "PART") is not read as "\ufeffPART".
    if text and text[0] == "\ufeff":
        text = text[1:]

    root = {"name": "root", "values": [], "nodes": []}
    stack = [root]
    pending = None

    for raw in text.splitlines():
        line = raw.split("//", 1)[0].strip()
        if not line:
            continue
        if len(line) > 1 and line.endswith("{"):
            pending = line[:-1].strip()
            line = "{"
        if line == "{":
            node = {"name": pending or "", "values": [], "nodes": []}
            pending = None
            stack[-1]["nodes"].append(node)
            stack.append(node)
            continue
        if line == "}":
            if len(stack) > 1:
                stack.pop()
            continue
        if "=" in line:
            key, value = line.split("=", 1)
            stack[-1]["values"].append((key.strip(), value.strip()))
            continue
        pending = line

    return root


def node_value(node, key, default=None):
    for k, v in node["values"]:
        if k == key:
            return v
    return default


def child_nodes(node, name):
    return [n for n in node["nodes"] if n["name"] == name]


def _vec(text, fallback):
    if not text:
        return fallback
    try:
        parts = [float(x) for x in text.split(",")]
        return tuple(parts) if len(parts) == 3 else fallback
    except ValueError:
        return fallback


def resolve_models(part_node, cfg_dir, gamedata):
    """Return [{path, position, rotation, scale}] for a part's MODEL/mesh nodes."""
    models = []
    for model in child_nodes(part_node, "MODEL"):
        rel = node_value(model, "model")
        if not rel:
            continue
        models.append({
            "path": os.path.join(gamedata, rel + ".mu"),
            "position": _vec(node_value(model, "position"), (0, 0, 0)),
            "rotation": _vec(node_value(model, "rotation"), (0, 0, 0)),
            "scale": _vec(node_value(model, "scale"), (1, 1, 1)),
        })

    if not models:
        models.append({
            "path": _resolve_legacy_mesh(part_node, cfg_dir),
            "position": (0, 0, 0),
            "rotation": (0, 0, 0),
            "scale": (1, 1, 1),
        })
    return models


def _resolve_legacy_mesh(part_node, cfg_dir):
    """Resolve the .mu for a legacy "mesh = <file>" part.

    KSP's "mesh" field is unreliable: it omits the ".mu" extension
    (e.g. "mesh = liquidEngineMainsail_v2") and stock parts frequently leave
    the default "model.mu" even though the real model has a different name
    (e.g. commsAntennaDTS-M1 ships "mediumDishAntenna.mu"). KSP effectively
    loads the .mu present in the part's directory, so mirror that for .mu/
    extensionless references: prefer the requested name, then fall back to the
    lone .mu on disk.

    An explicit non-.mu reference (e.g. "strutConnector.DAE") is left
    unresolved on purpose. Those are legacy Collada models on procedural
    compound parts (struts, fuel lines) that can't be rendered from a static
    prefab, so they should be reported as skipped rather than substituted.
    """
    mesh = node_value(part_node, "mesh", "model.mu")
    ext = os.path.splitext(mesh)[1].lower()
    if ext == "":
        mesh += ".mu"
    candidate = os.path.join(cfg_dir, mesh)
    if os.path.isfile(candidate):
        return candidate
    if ext not in ("", ".mu"):
        return candidate

    try:
        mu_files = [f for f in os.listdir(cfg_dir) if f.lower().endswith(".mu")]
    except OSError:
        mu_files = []
    if len(mu_files) == 1:
        return os.path.join(cfg_dir, mu_files[0])

    # Ambiguous or absent: keep the cfg-derived path so it is reported as a
    # missing/skipped part rather than silently grabbing the wrong model.
    return candidate


def find_part_nodes(gamedata):
    """Yield (catalog_name, part_node, cfg_dir, cfg_path) for every PART under gamedata."""
    parts = []
    for dirpath, _dirnames, filenames in os.walk(gamedata):
        for filename in filenames:
            if not filename.lower().endswith(".cfg"):
                continue
            cfg_path = os.path.join(dirpath, filename)
            try:
                with open(cfg_path, "r", encoding="utf-8", errors="ignore") as handle:
                    tree = parse_config_nodes(handle.read())
            except OSError:
                continue
            for part in child_nodes(tree, "PART"):
                name = node_value(part, "name")
                if name:
                    parts.append((name.replace("_", "."), part, dirpath, cfg_path))
    return parts

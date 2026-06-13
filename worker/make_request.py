"""Generate a worker request.json from a vessel file (mirrors C# RenderJobBuilder).

Used only for validation so the Blender side can be exercised without the API.
"""

import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.append(HERE)
import ksp_cfg  # noqa: E402


def normalize_name(raw):
    # The vessel file already stores the canonical (dotted) part id; use it as-is.
    return (raw or "").strip()


def is_deployed(part):
    # Deploy state lives in different module types / fields (mirrors C# RenderJobBuilder):
    #   ModuleDeployable* (solar/antenna): deployState = EXTENDED
    #   ModuleWheelDeployment (legs/gear):  stateString = Deployed
    #   ModuleAnimateGeneric (Klaw, etc.):  animTime near 1
    for module in ksp_cfg.child_nodes(part, "MODULE"):
        if ksp_cfg.node_value(module, "deployState") == "EXTENDED":
            return True
        if ksp_cfg.node_value(module, "stateString") == "Deployed":
            return True
        if ksp_cfg.node_value(module, "name") == "ModuleAnimateGeneric":
            try:
                if float(ksp_cfg.node_value(module, "animTime", "0") or "0") >= 0.5:
                    return True
            except ValueError:
                pass
    return False


_SERVO_MODULES = ("ModuleRoboticServoPiston", "ModuleRoboticServoHinge",
                  "ModuleRoboticRotationServo", "ModuleRoboticServoRotor")


def servo_transform(part):
    # Breaking Ground servo joint pose, as (position[3], rotation[4]) in KSP/Unity space,
    # or (None, None). Mirrors C# RenderJobBuilder.ResolveServoTransform.
    for module in ksp_cfg.child_nodes(part, "MODULE"):
        if ksp_cfg.node_value(module, "name") not in _SERVO_MODULES:
            continue
        pos = _floats(ksp_cfg.node_value(module, "servoTransformPosition"), 3)
        rot = _floats(ksp_cfg.node_value(module, "servoTransformRotation"), 4)
        return (pos, rot) if pos and rot else (None, None)
    return (None, None)


def _floats(text, count):
    if not text:
        return None
    try:
        values = [float(p.strip()) for p in text.split(",")]
    except ValueError:
        return None
    return values if len(values) == count else None


def vec(text, fallback, count):
    if not text:
        return list(fallback)
    parts = [p.strip() for p in text.split(",")]
    if len(parts) != count:
        return list(fallback)
    try:
        return [float(p) for p in parts]
    except ValueError:
        return list(fallback)


def main():
    vessel_path = sys.argv[1]
    out_path = sys.argv[2]
    with open(vessel_path, "r", encoding="utf-8") as handle:
        root = ksp_cfg.parse_config_nodes(handle.read())

    parts = []
    for index, part in enumerate(ksp_cfg.child_nodes(root, "PART")):
        servo_pos, servo_rot = servo_transform(part)
        parts.append({
            "index": index,
            "parent": int(ksp_cfg.node_value(part, "parent", "-1") or "-1"),
            "name": normalize_name(ksp_cfg.node_value(part, "name")),
            "position": vec(ksp_cfg.node_value(part, "position"), (0, 0, 0), 3),
            "rotation": vec(ksp_cfg.node_value(part, "rotation"), (0, 0, 0, 1), 4),
            "mirror": vec(ksp_cfg.node_value(part, "mirror"), (1, 1, 1), 3),
            "variant": ksp_cfg.node_value(part, "moduleVariantName"),
            "deployed": is_deployed(part),
            "servoPosition": servo_pos,
            "servoRotation": servo_rot,
        })

    request = {
        "vessel": {
            "id": ksp_cfg.node_value(root, "pid", ""),
            "name": ksp_cfg.node_value(root, "name", ""),
            "type": ksp_cfg.node_value(root, "type", ""),
        },
        "parts": parts,
        "render": {"views": [
            {"name": "front", "azimuth": 0, "elevation": 0},
            {"name": "side", "azimuth": 90, "elevation": 0},
            {"name": "top", "azimuth": 0, "elevation": 89},
            {"name": "iso", "azimuth": 35, "elevation": 25},
        ]},
    }

    with open(out_path, "w", encoding="utf-8") as handle:
        json.dump(request, handle, indent=2)
    print(f"wrote {out_path} with {len(parts)} parts")


if __name__ == "__main__":
    main()

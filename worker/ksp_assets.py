"""KSP texture path resolution, shared by the renderer and the asset extractor.

Pure CPython (no bpy), so it can run inside Blender and in plain tooling. KSP
ships .dds replacements for the legacy .mbm files its .mu models still reference,
so .dds is tried first when matching a texture by name.
"""

import os

IMAGE_EXTS = (".dds", ".png", ".tga", ".tif", ".tiff", ".jpg", ".jpeg")


def gamedata_root(path):
    """Return the path up to and including the 'GameData' segment, or None."""
    parts = os.path.normpath(path).split(os.sep)
    for i, part in enumerate(parts):
        if part.lower() == "gamedata":
            return os.sep.join(parts[: i + 1])
    return None


def resolve_texture(mu_dir, gamedata_root_path, tex_name):
    """Resolve a .mu texture reference to a loadable image file path.

    Names are usually bare files beside the .mu (e.g. 'model000.mbm'); KSP ships
    .dds replacements so we match by base name + a known extension. Names with a
    subpath are also tried relative to the GameData root.
    """
    if not tex_name:
        return None
    rel = tex_name.replace("\\", "/")
    base, _ = os.path.splitext(rel)
    candidates = [os.path.join(mu_dir, os.path.basename(base))]
    if "/" in base:
        candidates.append(os.path.join(mu_dir, *base.split("/")))
        if gamedata_root_path:
            candidates.append(os.path.join(gamedata_root_path, *base.split("/")))
    for stem in candidates:
        for ext in IMAGE_EXTS:
            path = stem + ext
            if os.path.isfile(path):
                return path
    return None

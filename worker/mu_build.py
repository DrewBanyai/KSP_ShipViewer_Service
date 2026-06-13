"""Shared Blender helpers: build meshes from .mu (via mu.py) and render views.

Depends on bpy (only importable inside Blender). The Unity->Blender conversion is
already applied by mu.py on read, so mesh data and transforms here are Blender-space.
"""

import math
import os
import sys

import bpy
from mathutils import Matrix, Quaternion, Vector

import ksp_assets
import ksp_transform


# Default camera set used when a request does not specify its own views.
DEFAULT_VIEWS = [
    {"name": "front", "azimuth": 0, "elevation": 0},
    {"name": "side", "azimuth": 90, "elevation": 0},
    {"name": "top", "azimuth": 0, "elevation": 89},
    {"name": "iso", "azimuth": 35, "elevation": 25},
]


def import_reader(mu_lib_path):
    """Add the io_object_mu directory to sys.path and import its standalone mu.py."""
    if mu_lib_path and mu_lib_path not in sys.path:
        sys.path.append(mu_lib_path)
    import mu as mu_reader
    return mu_reader


def make_material(name="ksp", color=(0.6, 0.62, 0.65, 1.0)):
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes.get("Principled BSDF")
    if bsdf is not None:
        bsdf.inputs["Base Color"].default_value = color
        if "Roughness" in bsdf.inputs:
            bsdf.inputs["Roughness"].default_value = 0.5
    return mat


def _load_image(path):
    try:
        return bpy.data.images.load(path, check_existing=True)
    except Exception:  # noqa: BLE001 - unreadable texture is non-fatal
        return None


def build_materials(mu, mu_dir, fallback, texture_override=None):
    """Build a Blender material per mu.materials entry (parallel list).

    Wires the _MainTex diffuse texture into Base Color when it can be resolved;
    otherwise reuses the neutral fallback material. When texture_override is set
    (a ModulePartVariants TEXTURE swap), it replaces every material's main texture
    so the active variant's skin is used instead of the .mu's baked diffuse.
    """
    gamedata = ksp_assets.gamedata_root(mu_dir)
    override_image = _load_image(texture_override) if texture_override else None
    materials = []
    for mat in getattr(mu, "materials", None) or []:
        image = override_image
        if image is None:
            main = getattr(mat, "textureProperties", {}).get("_MainTex")
            if main is not None and 0 <= main.index < len(mu.textures):
                path = ksp_assets.resolve_texture(mu_dir, gamedata, mu.textures[main.index].name)
                if path is not None:
                    image = _load_image(path)

        if image is None:
            materials.append(fallback)
            continue

        image.colorspace_settings.name = "sRGB"
        bmat = bpy.data.materials.new(getattr(mat, "name", "ksp_mat"))
        bmat.use_nodes = True
        tree = bmat.node_tree
        bsdf = tree.nodes.get("Principled BSDF")
        tex_node = tree.nodes.new("ShaderNodeTexImage")
        tex_node.image = image
        if bsdf is not None:
            tree.links.new(bsdf.inputs["Base Color"], tex_node.outputs["Color"])
            if "Roughness" in bsdf.inputs:
                bsdf.inputs["Roughness"].default_value = 0.6
        materials.append(bmat)
    return materials


def _local_matrix(transform):
    pos = Vector(transform.localPosition)
    rot = Quaternion(transform.localRotation)
    scl = Vector(transform.localScale)
    return Matrix.Translation(pos) @ rot.to_matrix().to_4x4() @ Matrix.Diagonal((scl.x, scl.y, scl.z, 1.0))


def _servo_local(servo, transform):
    """Local matrix for a Breaking Ground servo joint posed to its saved KSP state.

    KSP persists the moving joint's exact local position+rotation (servoTransformPosition/
    servoTransformRotation, Unity space), which already bakes in launch offset, inversion
    and presets -- so we replace the prefab joint pose with it rather than reconstructing
    the motion from a target angle/extension. Unity->Blender conversion matches mu.py
    (position (x,z,y); quaternion xyzw -> wxyz with the LH->RH sign flip). The prefab local
    scale is preserved.
    """
    px, py, pz = servo["pos"]
    rx, ry, rz, rw = servo["rot"]
    pos = Vector((px, pz, py))
    rot = Quaternion((rw, -rx, -rz, -ry))
    scl = Vector(transform.localScale)
    return Matrix.Translation(pos) @ rot.to_matrix().to_4x4() @ Matrix.Diagonal((scl.x, scl.y, scl.z, 1.0))


def _resolve_path(host, path):
    """Resolve an animation curve path (relative to the host object) to a MuObject."""
    if not path:
        return host
    current = host
    for name in path.split("/"):
        nxt = next((c for c in current.children if c.transform.name == name), None)
        if nxt is None:
            return None
        current = nxt
    return current


def _pick_clip(anim):
    if not anim.clips:
        return None
    default = getattr(anim, "clip", None)
    return next((c for c in anim.clips if c.name == default), anim.clips[0])


def _compose_override(target, props):
    """Build a Blender local matrix from animation end-values, falling back to the
    model bind pose for components the clip does not drive. Unity->Blender conversion
    mirrors mu.py exactly (pos (x,z,y); quat (w,-x,-z,-y))."""
    pos = Vector(target.transform.localPosition)
    rot = Quaternion(target.transform.localRotation)
    scl = Vector(target.transform.localScale)

    r = [props.get("m_LocalRotation." + a) for a in "xyzw"]
    if all(v is not None for v in r):
        x, y, z, w = r
        rot = Quaternion((w, -x, -z, -y))

    p = [props.get("m_LocalPosition." + a) for a in "xyz"]
    if all(v is not None for v in p):
        rot_unaffected = (p[0], p[2], p[1])
        pos = Vector(rot_unaffected)

    s = [props.get("m_LocalScale." + a) for a in "xyz"]
    if all(v is not None for v in s):
        scl = Vector((s[0], s[2], s[1]))

    return Matrix.Translation(pos) @ rot.to_matrix().to_4x4() @ Matrix.Diagonal((scl.x, scl.y, scl.z, 1.0))


def _deployed_overrides(mu):
    """Map id(MuObject) -> override local matrix for the fully-deployed pose.

    Evaluates each animation's deploy clip at its final keyframe; KSP plays deploy
    animations forward to extend, so the last key is the EXTENDED state.
    """
    hosts = []

    def collect(o):
        if getattr(o, "animation", None) is not None:
            hosts.append(o)
        for c in o.children:
            collect(c)

    collect(mu.obj)

    overrides = {}
    for host in hosts:
        clip = _pick_clip(host.animation)
        if clip is None:
            continue
        grouped = {}
        for curve in clip.curves:
            if curve.type != 0 or not curve.keys:  # type 0 == transform curve
                continue
            target = _resolve_path(host, curve.path)
            if target is None:
                continue
            grouped.setdefault(id(target), (target, {}))[1][curve.property] = curve.keys[-1].value
        for target, props in grouped.values():
            overrides[id(target)] = _compose_override(target, props)
    return overrides


def _build_recursive(muobj, parent_obj, materials, fallback, created, overrides=None, hide_names=None,
                     servo=None, force_identity=False):
    # Suppress shroud/fairing meshes (e.g. engine interstage fairings) and their
    # subtrees when the part has nothing attached below it (KSP hides them too).
    if hide_names and not force_identity and muobj.transform.name in hide_names:
        return
    # KSP zeroes the model root transform when attaching a model to a part, so the
    # prefab's authoring-scene root offset must be ignored (it can be tens of metres).
    if force_identity:
        local = Matrix.Identity(4)
    elif overrides and id(muobj) in overrides:
        local = overrides[id(muobj)]
    else:
        local = _local_matrix(muobj.transform)
    # Breaking Ground robotics: replace the moving joint's prefab pose with its saved KSP
    # state so the piston/hinge/rotor (and its subtree) renders where it sits in-game.
    if servo and not force_identity and muobj.transform.name == servo.get("transform"):
        local = _servo_local(servo, muobj.transform)
    mesh_data = getattr(muobj, "shared_mesh", None)
    # Only objects with a MeshRenderer are drawn; this skips collision-only meshes
    # (e.g. 'node_collider') that carry a mesh but no renderer.
    renderer = getattr(muobj, "renderer", None)

    if mesh_data is not None and mesh_data.verts and renderer is not None:
        submeshes = mesh_data.submeshes
        faces = [tri for sm in submeshes for tri in sm]
        mesh = bpy.data.meshes.new(muobj.transform.name)
        mesh.from_pydata([tuple(v) for v in mesh_data.verts], [], faces)
        mesh.update()

        # One material slot per submesh, resolved through the renderer's indices.
        mat_indices = getattr(renderer, "materials", None)
        for si in range(len(submeshes)):
            slot = fallback
            if mat_indices and si < len(mat_indices) and 0 <= mat_indices[si] < len(materials):
                slot = materials[mat_indices[si]] or fallback
            mesh.materials.append(slot)

        face_index = 0
        for si, sm in enumerate(submeshes):
            for _ in sm:
                mesh.polygons[face_index].material_index = si
                face_index += 1

        uvs = getattr(mesh_data, "uvs", None)
        if uvs and len(uvs) == len(mesh_data.verts):
            uv_layer = mesh.uv_layers.new(name="UVMap")
            for loop in mesh.loops:
                u, v = uvs[loop.vertex_index]
                uv_layer.data[loop.index].uv = (u, 1.0 - v)

        obj = bpy.data.objects.new(muobj.transform.name, mesh)
        created.append(obj)
    else:
        obj = bpy.data.objects.new(muobj.transform.name, None)

    bpy.context.collection.objects.link(obj)
    obj.parent = parent_obj
    obj.matrix_local = local

    for child in muobj.children:
        _build_recursive(child, obj, materials, fallback, created, overrides, hide_names, servo)


def _read_mu(mu_reader, filepath, cache):
    """Parse a .mu, reusing the LRU cache when one is supplied. The parsed model is
    immutable and read-only during build, so a cached instance is safe to share."""
    if cache is not None:
        return cache.get(mu_reader, filepath)
    mu = mu_reader.Mu()
    if mu.read(filepath) is None:
        raise RuntimeError(f"Not a valid .mu file: {filepath}")
    return mu


def load_mu(mu_reader, filepath, name, fallback_material, deployed=False, hide_names=None,
            texture_override=None, cache=None, servo=None):
    """Read a .mu and build a Blender object tree. Returns (root_empty, [mesh_objects]).

    Materials/textures are built from the .mu itself; fallback_material is used for
    submeshes whose texture can't be resolved. When deployed is True, animated parts
    (solar panels, antennas) are posed to their fully-extended state. hide_names lists
    mesh transform names to omit (e.g. an engine shroud with nothing attached below).
    texture_override replaces the diffuse texture for an active part variant. cache is
    an optional MuCache that skips re-parsing models already read by this worker. servo
    poses a Breaking Ground robotic joint (piston extension / hinge-rotor angle).
    """
    mu = _read_mu(mu_reader, filepath, cache)
    materials = build_materials(mu, os.path.dirname(os.path.abspath(filepath)), fallback_material, texture_override)
    overrides = _deployed_overrides(mu) if deployed else None
    root = bpy.data.objects.new(name, None)
    bpy.context.collection.objects.link(root)
    created = []
    _build_recursive(mu.obj, root, materials, fallback_material, created, overrides, hide_names,
                     servo, force_identity=True)
    return root, created


def scene_bounds(objects):
    lo = Vector((math.inf, math.inf, math.inf))
    hi = Vector((-math.inf, -math.inf, -math.inf))
    found = False
    for obj in objects:
        if obj.type != "MESH":
            continue
        found = True
        for corner in obj.bound_box:
            world = obj.matrix_world @ Vector(corner)
            lo = Vector(map(min, lo, world))
            hi = Vector(map(max, hi, world))
    if not found:
        return Vector((0, 0, 0)), 1.0
    return (lo + hi) / 2.0, max((hi - lo).length / 2.0, 0.1)


def _fit_distance(cam_data, radius, margin=1.12):
    """Distance at which a sphere of the given radius fits within the frame.

    Uses the narrower of the horizontal/vertical fields of view (the limiting axis
    for the current render aspect ratio) so the whole ship fits regardless of shape.
    """
    scene = bpy.context.scene
    rx = max(scene.render.resolution_x, 1)
    ry = max(scene.render.resolution_y, 1)
    base_fov = 2.0 * math.atan((cam_data.sensor_width / 2.0) / cam_data.lens)
    # With AUTO sensor fit the sensor maps to the longer image axis.
    if rx >= ry:
        h_fov, v_fov = base_fov, 2.0 * math.atan(math.tan(base_fov / 2.0) * (ry / rx))
    else:
        v_fov, h_fov = base_fov, 2.0 * math.atan(math.tan(base_fov / 2.0) * (rx / ry))
    limiting = min(h_fov, v_fov)
    return (radius / math.sin(limiting / 2.0)) * margin


def add_camera(name, az_deg, el_deg, center, radius):
    az, el = math.radians(az_deg), math.radians(el_deg)
    cam_data = bpy.data.cameras.new(name)
    cam_data.lens = 50.0
    cam_data.sensor_width = 36.0
    cam_data.sensor_fit = "AUTO"

    dist = _fit_distance(cam_data, radius)
    cam_data.clip_start = max(dist - radius * 2.0, 0.01)
    cam_data.clip_end = dist + radius * 4.0

    offset = Vector((
        dist * math.cos(el) * math.sin(az),
        -dist * math.cos(el) * math.cos(az),
        dist * math.sin(el),
    ))
    cam = bpy.data.objects.new(name, cam_data)
    cam.location = center + offset
    bpy.context.collection.objects.link(cam)
    cam.rotation_euler = (center - cam.location).normalized().to_track_quat("-Z", "Y").to_euler()
    return cam


def _parse_color(text):
    text = (text or "").strip().lstrip("#")
    if len(text) == 6:
        try:
            r = int(text[0:2], 16) / 255.0
            g = int(text[2:4], 16) / 255.0
            b = int(text[4:6], 16) / 255.0
            return (r, g, b, 1.0)
        except ValueError:
            pass
    return None


def setup_world_and_light(background):
    scene = bpy.context.scene
    world = bpy.data.worlds.new("World")
    scene.world = world
    world.use_nodes = True
    bg = world.node_tree.nodes.get("Background")

    color = _parse_color(background)
    transparent = color is None and background == "transparent"
    if bg is not None:
        bg.inputs[0].default_value = (color if color else (0.05, 0.05, 0.06, 1.0))
        # Ambient fill so faces away from the key light are never fully black.
        bg.inputs[1].default_value = 1.0
    scene.render.film_transparent = transparent

    # Multiple suns from different directions keep every camera angle well lit
    # (key from above-front, fill from the opposite side, rim from behind/below).
    suns = (
        ("Key", (55, 10, 40), 3.5),
        ("Fill", (-40, 0, -130), 2.0),
        ("Rim", (110, 0, 200), 1.5),
    )
    for name, angles, energy in suns:
        light_data = bpy.data.lights.new(name, type="SUN")
        light_data.energy = energy
        light_data.use_shadow = False  # flat product lighting, no cast shadows
        light = bpy.data.objects.new(name, light_data)
        light.rotation_euler = tuple(math.radians(a) for a in angles)
        bpy.context.collection.objects.link(light)


def configure_engine(width, height, fmt="png"):
    scene = bpy.context.scene

    # EEVEE Next gives the best look but needs a GPU/GL context, which a headless
    # container usually lacks. KSPSV_RENDER_ENGINE (e.g. "CYCLES") forces a specific
    # engine; Cycles renders reliably on CPU with no display. Default keeps the
    # original EEVEE-first preference for GPU hosts and local dev.
    override = os.environ.get("KSPSV_RENDER_ENGINE", "").strip()
    candidates = (override,) if override else ("BLENDER_EEVEE_NEXT", "BLENDER_EEVEE", "CYCLES")
    for engine in candidates:
        try:
            scene.render.engine = engine
            break
        except TypeError:
            continue

    if scene.render.engine == "CYCLES":
        # CPU device + a low sample count keep headless renders fast and deterministic;
        # the flat product lighting does not need many samples to converge.
        try:
            scene.cycles.device = "CPU"
            scene.cycles.samples = max(1, int(os.environ.get("KSPSV_CYCLES_SAMPLES", "48")))
            scene.cycles.use_denoising = True
        except (AttributeError, TypeError):
            pass

    scene.render.resolution_x = int(width)
    scene.render.resolution_y = int(height)
    scene.render.image_settings.file_format = "WEBP" if fmt == "webp" else "PNG"
    scene.render.image_settings.color_mode = "RGBA"
    return scene.render.engine


def render_views(views, out_dir, mesh_objects, fmt="png", background="transparent"):
    """Render each view to out_dir. Returns [{name, file}] with file relative to out_dir."""
    # Parented model roots get their world matrices lazily; force an evaluation so
    # the bounds (and therefore camera framing) reflect the assembled vessel.
    bpy.context.view_layer.update()
    center, radius = scene_bounds(mesh_objects)
    setup_world_and_light(background)
    ext = "webp" if fmt == "webp" else "png"

    # A sun aligned with the camera guarantees the geometry facing the lens is lit
    # at every angle; the fixed suns above add shape definition.
    head_data = bpy.data.lights.new("Headlamp", type="SUN")
    head_data.energy = 3.0
    head_data.use_shadow = False
    headlamp = bpy.data.objects.new("Headlamp", head_data)
    bpy.context.collection.objects.link(headlamp)

    results = []
    for view in views:
        cam = add_camera(view["name"], view["azimuth"], view["elevation"], center, radius)
        bpy.context.scene.camera = cam
        headlamp.rotation_euler = cam.rotation_euler
        filename = f"view_{view['name']}.{ext}"
        bpy.context.scene.render.filepath = os.path.join(out_dir, filename)
        bpy.ops.render.render(write_still=True)
        results.append({"name": view["name"], "file": filename})
    return results


def assemble(parts, catalog, mu_reader, material, cache=None):
    """Place every resolvable part into the current scene.

    Returns (mesh_objects, missing, skipped):
      missing - name absent from the catalog entirely.
      skipped - in the catalog but no loadable .mu model (e.g. legacy .DAE/.mbm).

    cache is an optional MuCache shared across parts so identical models parse once.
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

        # Breaking Ground robotics: pair the catalog's servo transform name with the
        # saved joint pose from the request so the worker can place the moving joint.
        servo = None
        servo_cfg = entry.get("servo")
        servo_pos = part.get("servoPosition")
        servo_rot = part.get("servoRotation")
        if servo_cfg and servo_cfg.get("transform") and servo_pos and servo_rot:
            servo = {"transform": servo_cfg["transform"], "pos": servo_pos, "rot": servo_rot}

        placed_any = False
        for model in entry["models"]:
            # The .mu reader only handles .mu; legacy formats are skipped, not fatal.
            if os.path.splitext(model["path"])[1].lower() != ".mu" or not os.path.isfile(model["path"]):
                continue
            child_root, created = load_mu(
                mu_reader, model["path"], part["name"], material,
                part.get("deployed", False), hide_names, texture_override, cache, servo,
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


def render_request(parts, settings, catalog, mu_reader, material, out_dir, cache=None):
    """Configure the engine, assemble the vessel, and render the requested views.

    Returns {views, missingParts, skippedParts, error}. error is always None here;
    callers wrap this to capture unexpected failures. Shared by the one-shot worker
    and the persistent worker so both render identically. cache is an optional MuCache
    (used by the warm worker) that persists parsed models across jobs.
    """
    settings = settings or {}
    fmt = settings.get("format", "png")
    background = settings.get("background", "transparent")
    configure_engine(settings.get("width", 512), settings.get("height", 512), fmt)

    mesh_objects, missing, skipped = assemble(parts, catalog, mu_reader, material, cache)
    result = {"views": [], "missingParts": missing, "skippedParts": skipped, "error": None}
    if not mesh_objects:
        return result

    views = settings.get("views") or DEFAULT_VIEWS
    result["views"] = render_views(views, out_dir, mesh_objects, fmt, background)
    return result

"""Coordinate-system conversion between KSP/Unity and Blender.

KSP/Unity is LEFT-handed, Y-up. Blender is RIGHT-handed, Z-up.

The conventions below are taken directly from io_object_mu's mu.py, which is the
ground truth: the .mu reader applies these exact transforms to mesh vertices and
transforms on import, so the per-part transforms read from the vessel file MUST
use the identical convention or parts will be mirrored/misrotated relative to
their own meshes.

  * vector:     Unity (x, y, z)    -> Blender (x, z, y)         (mu.py read_vector)
  * quaternion: Unity (x, y, z, w) -> Blender (w, -x, -z, -y)   (mu.py read_quaternion)

Validated against a full-vessel render of the sample craft.
"""

from mathutils import Matrix, Quaternion, Vector


def unity_position_to_blender(p):
    """Convert a [x, y, z] Unity position to a Blender Vector (swap Y/Z)."""
    return Vector((p[0], p[2], p[1]))


def unity_quaternion_to_blender(q):
    """Convert a [x, y, z, w] Unity quaternion to a Blender Quaternion (w, x, y, z)."""
    return Quaternion((q[3], -q[0], -q[2], -q[1]))


def part_world_matrix(position, rotation, mirror):
    """Build the full Blender world matrix for a part.

    position: [x, y, z]   rotation: [x, y, z, w]   mirror: [sx, sy, sz]
    """
    translation = Matrix.Translation(unity_position_to_blender(position))
    rotation_matrix = unity_quaternion_to_blender(rotation).to_matrix().to_4x4()
    # Mirror scale is a vector, so it swizzles the same way as a position.
    scale = Matrix.Diagonal((mirror[0], mirror[2], mirror[1], 1.0))
    return translation @ rotation_matrix @ scale

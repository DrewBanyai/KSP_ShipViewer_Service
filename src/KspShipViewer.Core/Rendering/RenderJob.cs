using System.Collections.Generic;
using KspShipViewer.Core.Geometry;

namespace KspShipViewer.Core.Rendering
{
    /// <summary>
    /// The normalized, render-engine-agnostic description of a vessel that the
    /// Blender worker consumes. Deliberately free of orbit/resource/module data:
    /// it carries only what is needed to place and skin meshes.
    /// </summary>
    public sealed class RenderJob
    {
        public string VesselId { get; set; } = string.Empty;

        public string VesselName { get; set; } = string.Empty;

        public string VesselType { get; set; } = string.Empty;

        public List<RenderPart> Parts { get; set; } = new();
    }

    /// <summary>A single placed part. Transforms are vessel-root-relative in KSP/Unity space.</summary>
    public sealed class RenderPart
    {
        /// <summary>Index of this part in the source vessel's part list.</summary>
        public int Index { get; set; }

        /// <summary>Index of the parent part, or -1 for the root.</summary>
        public int Parent { get; set; } = -1;

        /// <summary>The KSP part id used to resolve a model from the baked catalog (e.g. <c>solarPanels5</c>).</summary>
        public string Name { get; set; } = string.Empty;

        public Vector3d Position { get; set; }

        public QuaternionD Rotation { get; set; }

        /// <summary>Per-axis scale signs from the part's <c>mirror</c> field (typically 1 or -1).</summary>
        public Vector3d MirrorScale { get; set; } = Vector3d.One;

        /// <summary>The selected <c>moduleVariantName</c>, or <c>null</c> when the part has no variant.</summary>
        public string? VariantName { get; set; }

        /// <summary>True when a deployable module (solar panel, antenna) is saved EXTENDED.</summary>
        public bool Deployed { get; set; }

        /// <summary>
        /// For a Breaking Ground robotic part, the saved local position of its moving servo
        /// transform (KSP/Unity space); <c>null</c> for non-servo parts. KSP persists the joint's
        /// exact pose (already accounting for launch offset, inversion and presets), so the worker
        /// applies it directly rather than deriving it from a target angle/extension.
        /// </summary>
        public Vector3d? ServoPosition { get; set; }

        /// <summary>The saved local rotation of the servo transform (KSP/Unity space), paired with
        /// <see cref="ServoPosition"/>; <c>null</c> when the part has no robotic servo.</summary>
        public QuaternionD? ServoRotation { get; set; }
    }
}

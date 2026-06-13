using System;
using System.Globalization;
using KspShipViewer.Core.Config;
using KspShipViewer.Core.Geometry;

namespace KspShipViewer.Core.Rendering
{
    /// <summary>
    /// Flattens a parsed vessel <see cref="ConfigNode"/> into a <see cref="RenderJob"/>.
    /// In a ProtoVessel the part <c>position</c>/<c>rotation</c> are already expressed
    /// relative to the vessel root, so no parent-tree traversal is required to place parts.
    /// </summary>
    public static class RenderJobBuilder
    {
        public static RenderJob Build(ConfigNode vesselRoot)
        {
            if (vesselRoot is null)
                throw new ArgumentNullException(nameof(vesselRoot));

            var job = new RenderJob
            {
                VesselId = vesselRoot.GetValue("pid") ?? string.Empty,
                VesselName = vesselRoot.GetValue("name") ?? string.Empty,
                VesselType = vesselRoot.GetValue("type") ?? string.Empty,
            };

            var index = 0;
            foreach (var partNode in vesselRoot.GetNodes("PART"))
            {
                job.Parts.Add(BuildPart(partNode, index));
                index++;
            }

            return job;
        }

        private static RenderPart BuildPart(ConfigNode partNode, int index)
        {
            return new RenderPart
            {
                Index = index,
                Name = (partNode.GetValue("name") ?? string.Empty).Trim(),
                Parent = ParseInt(partNode.GetValue("parent"), -1),
                Position = Vector3d.TryParse(partNode.GetValue("position"), out var position)
                    ? position
                    : default,
                Rotation = QuaternionD.TryParse(partNode.GetValue("rotation"), out var rotation)
                    ? rotation
                    : QuaternionD.Identity,
                MirrorScale = Vector3d.TryParse(partNode.GetValue("mirror"), out var mirror)
                    ? mirror
                    : Vector3d.One,
                VariantName = ResolveVariantName(partNode),
                Deployed = IsDeployed(partNode),
            };
        }

        private static string? ResolveVariantName(ConfigNode partNode)
        {
            var variant = partNode.GetValue("moduleVariantName");
            return string.IsNullOrWhiteSpace(variant) ? null : variant.Trim();
        }

        /// <summary>
        /// True when the part carries a deployable module (solar panel, antenna, ...) saved in
        /// the EXTENDED state, so the renderer should pose its model to the deployed animation.
        /// </summary>
        private static bool IsDeployed(ConfigNode partNode)
        {
            foreach (var module in partNode.GetNodes("MODULE"))
            {
                if (string.Equals(module.GetValue("deployState"), "EXTENDED", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static int ParseInt(string? text, int fallback) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : fallback;
    }
}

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
            var (servoPosition, servoRotation) = ResolveServoTransform(partNode);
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
                ServoPosition = servoPosition,
                ServoRotation = servoRotation,
            };
        }

        private static string? ResolveVariantName(ConfigNode partNode)
        {
            var variant = partNode.GetValue("moduleVariantName");
            return string.IsNullOrWhiteSpace(variant) ? null : variant.Trim();
        }

        /// <summary>
        /// True when the part carries a deployable/animated module saved in its extended state, so
        /// the renderer poses the model to the end of its deploy animation. KSP spreads this state
        /// across several module types and persisted fields:
        /// <list type="bullet">
        /// <item><c>ModuleDeployable*</c> (solar panels, antennas): <c>deployState = EXTENDED</c>.</item>
        /// <item><c>ModuleWheelDeployment</c> (landing legs, gear): <c>stateString = Deployed</c>.</item>
        /// <item><c>ModuleAnimateGeneric</c> (the Klaw, misc. animated parts): <c>animTime</c> near 1.</item>
        /// </list>
        /// </summary>
        private static bool IsDeployed(ConfigNode partNode)
        {
            foreach (var module in partNode.GetNodes("MODULE"))
            {
                if (string.Equals(module.GetValue("deployState"), "EXTENDED", StringComparison.OrdinalIgnoreCase))
                    return true;

                // Landing legs / gear (wheel system) persist their deploy state as a string.
                if (string.Equals(module.GetValue("stateString"), "Deployed", StringComparison.OrdinalIgnoreCase))
                    return true;

                if (string.Equals(module.GetValue("name"), "ModuleAnimateGeneric", StringComparison.OrdinalIgnoreCase)
                    && double.TryParse(module.GetValue("animTime"), NumberStyles.Float, CultureInfo.InvariantCulture, out var animTime)
                    && animTime >= 0.5)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// The saved local pose of a Breaking Ground robotic servo transform, or <c>(null, null)</c>.
        /// KSP persists <c>servoTransformPosition</c>/<c>servoTransformRotation</c> for piston, hinge,
        /// rotation-servo and rotor modules; this is the joint's exact in-game pose, so the worker can
        /// apply it directly without reconstructing it from target angle/extension + launch offsets.
        /// </summary>
        private static (Vector3d? Position, QuaternionD? Rotation) ResolveServoTransform(ConfigNode partNode)
        {
            foreach (var module in partNode.GetNodes("MODULE"))
            {
                if (!IsRoboticServo(module.GetValue("name")))
                    continue;

                if (Vector3d.TryParse(module.GetValue("servoTransformPosition"), out var position)
                    && QuaternionD.TryParse(module.GetValue("servoTransformRotation"), out var rotation))
                {
                    return (position, rotation);
                }

                // A servo module without a saved transform (older saves) can't be posed; leave it at rest.
                return (null, null);
            }

            return (null, null);
        }

        private static bool IsRoboticServo(string? name) =>
            string.Equals(name, "ModuleRoboticServoPiston", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "ModuleRoboticServoHinge", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "ModuleRoboticRotationServo", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "ModuleRoboticServoRotor", StringComparison.OrdinalIgnoreCase);

        private static int ParseInt(string? text, int fallback) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : fallback;
    }
}

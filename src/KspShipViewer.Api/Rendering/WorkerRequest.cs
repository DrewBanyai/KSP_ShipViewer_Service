using System.Collections.Generic;
using System.Linq;
using KspShipViewer.Core.Rendering;

namespace KspShipViewer.Api.Rendering
{
    /// <summary>
    /// The JSON payload handed to the Blender worker. Uses plain arrays/primitives so the
    /// Python side stays trivial to deserialize, decoupled from the C# domain types.
    /// </summary>
    public sealed class WorkerRequest
    {
        public WorkerVessel Vessel { get; set; } = new();

        public List<WorkerPart> Parts { get; set; } = new();

        public WorkerRenderSettings Render { get; set; } = new();

        public static WorkerRequest Create(
            RenderJob job,
            RenderOptions options,
            IReadOnlyList<CameraView> cameras)
        {
            return new WorkerRequest
            {
                Vessel = new WorkerVessel
                {
                    Id = job.VesselId,
                    Name = job.VesselName,
                    Type = job.VesselType,
                },
                Parts = job.Parts.Select(part => new WorkerPart
                {
                    Index = part.Index,
                    Parent = part.Parent,
                    Name = part.Name,
                    Position = new[] { part.Position.X, part.Position.Y, part.Position.Z },
                    Rotation = new[] { part.Rotation.X, part.Rotation.Y, part.Rotation.Z, part.Rotation.W },
                    Mirror = new[] { part.MirrorScale.X, part.MirrorScale.Y, part.MirrorScale.Z },
                    Variant = part.VariantName,
                    Deployed = part.Deployed,
                    ServoPosition = part.ServoPosition is { } sp ? new[] { sp.X, sp.Y, sp.Z } : null,
                    ServoRotation = part.ServoRotation is { } sr ? new[] { sr.X, sr.Y, sr.Z, sr.W } : null,
                }).ToList(),
                Render = new WorkerRenderSettings
                {
                    Width = options.Width,
                    Height = options.Height,
                    Format = options.Format.ToString().ToLowerInvariant(),
                    Background = options.Background,
                    Lod = options.Lod,
                    Views = cameras.Select(c => new WorkerView
                    {
                        Name = c.Name,
                        Azimuth = c.AzimuthDeg,
                        Elevation = c.ElevationDeg,
                    }).ToList(),
                },
            };
        }
    }

    public sealed class WorkerVessel
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
    }

    public sealed class WorkerPart
    {
        public int Index { get; set; }
        public int Parent { get; set; }
        public string Name { get; set; } = string.Empty;
        public double[] Position { get; set; } = new double[3];
        public double[] Rotation { get; set; } = { 0, 0, 0, 1 };
        public double[] Mirror { get; set; } = { 1, 1, 1 };
        public string? Variant { get; set; }
        public bool Deployed { get; set; }
        public double[]? ServoPosition { get; set; }
        public double[]? ServoRotation { get; set; }
    }

    public sealed class WorkerRenderSettings
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public string Format { get; set; } = "png";
        public string Background { get; set; } = "transparent";

        /// <summary>When true the worker renders from per-part low-res GLBs (fast route).</summary>
        public bool Lod { get; set; }

        public List<WorkerView> Views { get; set; } = new();
    }

    public sealed class WorkerView
    {
        public string Name { get; set; } = string.Empty;
        public double Azimuth { get; set; }
        public double Elevation { get; set; }
    }

    /// <summary>The result document the worker writes back (result.json).</summary>
    public sealed class WorkerResult
    {
        public List<WorkerResultView> Views { get; set; } = new();

        /// <summary>Part names not present in the catalog at all.</summary>
        public List<string> MissingParts { get; set; } = new();

        /// <summary>
        /// Part names found in the catalog but whose models could not be loaded (e.g. legacy
        /// .DAE/.mbm formats the .mu reader does not handle). These are skipped, not fatal.
        /// </summary>
        public List<string> SkippedParts { get; set; } = new();

        public string? Error { get; set; }
    }

    public sealed class WorkerResultView
    {
        public string Name { get; set; } = string.Empty;
        public string File { get; set; } = string.Empty;
    }
}

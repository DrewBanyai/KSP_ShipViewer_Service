using System.Collections.Generic;

namespace KspShipViewer.Api.Rendering
{
    /// <summary>JSON response used for the <c>separate</c> and <c>both</c> layouts.</summary>
    public sealed class RenderResponse
    {
        public string VesselId { get; set; } = string.Empty;
        public string VesselName { get; set; } = string.Empty;
        public string ContentType { get; set; } = "image/png";

        /// <summary>Individual views, base64 encoded. Populated for <c>separate</c> and <c>both</c>.</summary>
        public List<EncodedImage> Views { get; set; } = new();

        /// <summary>The composite contact sheet, base64 encoded. Populated for <c>both</c>.</summary>
        public EncodedImage? Sheet { get; set; }

        /// <summary>True when some parts could not be drawn, so the image is incomplete.</summary>
        public bool Partial { get; set; }

        /// <summary>Part names absent from the catalog entirely.</summary>
        public IReadOnlyList<string> MissingParts { get; set; } = new List<string>();

        /// <summary>Part names found but not renderable (e.g. legacy .DAE/.mbm models).</summary>
        public IReadOnlyList<string> SkippedParts { get; set; } = new List<string>();
    }

    /// <summary>Body returned with 202 Accepted when a render job is queued or still in progress.</summary>
    public sealed class RenderJobAcceptedResponse
    {
        public string JobId { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string StatusUrl { get; set; } = string.Empty;
    }

    public sealed class EncodedImage
    {
        public string Name { get; set; } = string.Empty;
        public string Base64 { get; set; } = string.Empty;
    }

    /// <summary>Problem payload returned when parts cannot be resolved against the baked catalog.</summary>
    public sealed class UnresolvedPartsResponse
    {
        public string Message { get; set; } = string.Empty;
        public IReadOnlyList<string> MissingParts { get; set; } = new List<string>();
    }
}

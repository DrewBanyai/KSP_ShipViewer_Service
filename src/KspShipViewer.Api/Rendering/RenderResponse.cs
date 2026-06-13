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

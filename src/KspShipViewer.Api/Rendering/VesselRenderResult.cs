using System.Collections.Generic;

namespace KspShipViewer.Api.Rendering
{
    /// <summary>
    /// The outcome of a successful render: the per-view images plus any parts that could not be
    /// drawn. A result with views is still returned when some parts are missing/skipped (a partial
    /// render), so callers can surface that to the user rather than failing the whole request.
    /// </summary>
    public sealed record VesselRenderResult(
        IReadOnlyList<RenderedView> Views,
        IReadOnlyList<string> MissingParts,
        IReadOnlyList<string> SkippedParts)
    {
        /// <summary>True when one or more parts were missing from the catalog or could not be loaded.</summary>
        public bool IsPartial => MissingParts.Count > 0 || SkippedParts.Count > 0;
    }
}

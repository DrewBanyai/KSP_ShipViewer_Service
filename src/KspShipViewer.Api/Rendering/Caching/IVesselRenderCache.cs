using KspShipViewer.Core.Rendering;

namespace KspShipViewer.Api.Rendering.Caching
{
    /// <summary>
    /// A correctness-aware render cache. A hit is only returned when the cached entry is still valid
    /// against the live catalog (the parts it used are unchanged and the parts it could not resolve are
    /// still absent), so stale catalog data never produces a wrong image.
    /// </summary>
    public interface IVesselRenderCache
    {
        /// <summary>Returns a validated cached result for the request, or <c>null</c> on miss/stale.</summary>
        VesselRenderResult? TryGet(RenderJob job, RenderOptions options);

        /// <summary>Caches a render keyed by the request, recording its catalog dependencies.</summary>
        void Store(RenderJob job, RenderOptions options, VesselRenderResult result);
    }
}

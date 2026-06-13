using System.Collections.Generic;

namespace KspShipViewer.Api.Rendering.Caching
{
    /// <summary>
    /// A cached render plus the catalog dependencies needed to revalidate it. <see cref="VesselRenderCache"/>
    /// uses these to decide whether the entry is still correct against the live catalog:
    /// <list type="bullet">
    /// <item><description><see cref="TrackedSignatures"/> — every part that HAD a catalog entry when
    /// rendered (whether it drew or was skipped as a legacy format), mapped to its entry signature.
    /// A change/removal invalidates the entry.</description></item>
    /// <item><description><see cref="MissingParts"/> — parts ABSENT from the catalog at render time.
    /// If one is later added, the cached (partial) image is wrong and the entry is invalidated.</description></item>
    /// </list>
    /// </summary>
    public sealed record CachedRender(
        string RendererVersion,
        IReadOnlyDictionary<string, string> TrackedSignatures,
        IReadOnlyList<string> MissingParts,
        VesselRenderResult Result);

    /// <summary>A raw key/value store for cached renders, with a bounded footprint.</summary>
    public interface IResultCache
    {
        bool TryGet(string key, out CachedRender entry);

        void Set(string key, CachedRender entry);

        void Remove(string key);
    }
}

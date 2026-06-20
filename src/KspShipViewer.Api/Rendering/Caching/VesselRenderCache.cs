using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KspShipViewer.Core.Rendering;
using Microsoft.Extensions.Options;

namespace KspShipViewer.Api.Rendering.Caching
{
    /// <summary>
    /// Computes a deterministic key from the normalized vessel + render options + renderer version,
    /// then stores/validates renders against the live catalog. The catalog version is intentionally
    /// NOT part of the key: unrelated catalog edits must not invalidate everything. Instead, per-part
    /// signatures are validated on each hit so only renders actually affected by a change are dropped.
    /// </summary>
    public sealed class VesselRenderCache : IVesselRenderCache
    {
        private readonly ICatalogIndex _catalog;
        private readonly IResultCache _cache;
        private readonly string _rendererVersion;

        public VesselRenderCache(ICatalogIndex catalog, IResultCache cache, IOptions<BlenderOptions> options)
        {
            _catalog = catalog;
            _cache = cache;
            _rendererVersion = string.IsNullOrWhiteSpace(options.Value.RendererVersion)
                ? "1"
                : options.Value.RendererVersion;
        }

        public VesselRenderResult? TryGet(RenderJob job, RenderOptions options)
        {
            // Without a catalog we cannot validate correctness, so caching is disabled.
            if (!_catalog.IsAvailable)
                return null;

            var key = ComputeKey(job, options);
            if (!_cache.TryGet(key, out var entry))
                return null;

            if (!IsStillValid(entry))
            {
                _cache.Remove(key);
                return null;
            }

            return entry.Result;
        }

        public void Store(RenderJob job, RenderOptions options, VesselRenderResult result)
        {
            if (!_catalog.IsAvailable)
                return;

            // Missing parts are absent from the catalog; everything else (drawn or skipped as a legacy
            // format) has a catalog entry whose signature we must track. Skipped parts are NOT treated
            // as "missing": they already exist in the catalog, so a Contains check would always fire.
            var missing = result.MissingParts.Distinct(StringComparer.Ordinal).ToList();
            var missingSet = new HashSet<string>(missing, StringComparer.Ordinal);

            var tracked = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var name in job.Parts.Select(p => p.Name).Distinct(StringComparer.Ordinal))
            {
                if (missingSet.Contains(name))
                    continue;
                tracked[name] = _catalog.SignatureFor(name) ?? string.Empty;
            }

            var key = ComputeKey(job, options);
            _cache.Set(key, new CachedRender(_rendererVersion, tracked, missing, result));
        }

        private bool IsStillValid(CachedRender entry)
        {
            if (!string.Equals(entry.RendererVersion, _rendererVersion, StringComparison.Ordinal))
                return false;

            // Every part that had a catalog entry must still resolve to the exact same entry. This
            // covers both drawn parts and skipped legacy parts: if a skipped part's entry later gains
            // a renderable model, its signature changes and the cached image is re-rendered.
            foreach (var (name, signature) in entry.TrackedSignatures)
            {
                var current = _catalog.SignatureFor(name);
                if (current is null || !string.Equals(current, signature, StringComparison.Ordinal))
                    return false;
            }

            // A part that was missing must still be absent; if it was added to the catalog the cached
            // (partial) image is now wrong and must be re-rendered.
            foreach (var name in entry.MissingParts)
            {
                if (_catalog.Contains(name))
                    return false;
            }

            return true;
        }

        private string ComputeKey(RenderJob job, RenderOptions options)
        {
            var sb = new StringBuilder(512);
            sb.Append("v=").Append(_rendererVersion).Append('|');
            sb.Append(options.Width).Append('x').Append(options.Height).Append('|');
            sb.Append(options.Format).Append('|');
            sb.Append(options.Background).Append('|');
            // Fast (LOD) and full renders of the same vessel are different images; key them apart.
            sb.Append(options.Lod ? "lod" : "full").Append('|');

            // Layout is excluded: it only changes packaging (the sheet is composed from the same views).
            foreach (var camera in CameraViewResolver.Resolve(options))
            {
                sb.Append(camera.Name).Append(':')
                  .Append(Num(camera.AzimuthDeg)).Append(',')
                  .Append(Num(camera.ElevationDeg)).Append(';');
            }

            sb.Append('#');
            foreach (var part in job.Parts.OrderBy(p => p.Index))
            {
                sb.Append(part.Name).Append('@')
                  .Append(Num(part.Position.X)).Append(',').Append(Num(part.Position.Y)).Append(',').Append(Num(part.Position.Z)).Append('/')
                  .Append(Num(part.Rotation.X)).Append(',').Append(Num(part.Rotation.Y)).Append(',').Append(Num(part.Rotation.Z)).Append(',').Append(Num(part.Rotation.W)).Append('/')
                  .Append(Num(part.MirrorScale.X)).Append(',').Append(Num(part.MirrorScale.Y)).Append(',').Append(Num(part.MirrorScale.Z)).Append('/')
                  .Append(part.VariantName ?? string.Empty).Append('/')
                  .Append(part.Deployed ? '1' : '0').Append('/');
                if (part.ServoPosition is { } sp)
                    sb.Append(Num(sp.X)).Append(',').Append(Num(sp.Y)).Append(',').Append(Num(sp.Z));
                sb.Append('/');
                if (part.ServoRotation is { } sr)
                    sb.Append(Num(sr.X)).Append(',').Append(Num(sr.Y)).Append(',').Append(Num(sr.Z)).Append(',').Append(Num(sr.W));
                sb.Append(';');
            }

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
            return Convert.ToHexString(hash);
        }

        private static string Num(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    }
}

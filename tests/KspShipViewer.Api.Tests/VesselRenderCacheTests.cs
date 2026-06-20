using System.Collections.Generic;
using KspShipViewer.Api.Rendering;
using KspShipViewer.Api.Rendering.Caching;
using KspShipViewer.Core.Rendering;
using Microsoft.Extensions.Options;

namespace KspShipViewer.Api.Tests
{
    public class VesselRenderCacheTests
    {
        private static RenderJob JobWith(params string[] parts)
        {
            var job = new RenderJob { VesselId = "v", VesselName = "v" };
            for (var i = 0; i < parts.Length; i++)
                job.Parts.Add(new RenderPart { Index = i, Parent = i == 0 ? -1 : 0, Name = parts[i] });
            return job;
        }

        private static VesselRenderResult ResultWith(
            IReadOnlyList<string>? missing = null, IReadOnlyList<string>? skipped = null)
        {
            var views = new List<RenderedView> { new("iso", new byte[] { 1, 2, 3 }) };
            return new VesselRenderResult(views, missing ?? new List<string>(), skipped ?? new List<string>());
        }

        private static VesselRenderCache NewCache(FakeCatalogIndex catalog) =>
            new(catalog, new InMemoryResultCache(), Options.Create(new BlenderOptions { RendererVersion = "1" }));

        [Fact]
        public void Hit_Returns_Cached_Result_When_Catalog_Unchanged()
        {
            var catalog = new FakeCatalogIndex { Available = true };
            catalog.Set("podMk1", "sigA");
            var cache = NewCache(catalog);
            var job = JobWith("podMk1");
            var options = new RenderOptions();

            cache.Store(job, options, ResultWith());

            Assert.NotNull(cache.TryGet(job, options));
        }

        [Fact]
        public void Miss_When_Catalog_Unavailable()
        {
            var catalog = new FakeCatalogIndex { Available = false };
            var cache = NewCache(catalog);
            var job = JobWith("podMk1");
            var options = new RenderOptions();

            cache.Store(job, options, ResultWith()); // no-op while unavailable

            Assert.Null(cache.TryGet(job, options));
        }

        [Fact]
        public void Invalidated_When_Used_Part_Signature_Changes()
        {
            var catalog = new FakeCatalogIndex { Available = true };
            catalog.Set("podMk1", "sigA");
            var cache = NewCache(catalog);
            var job = JobWith("podMk1");
            var options = new RenderOptions();
            cache.Store(job, options, ResultWith());

            catalog.Set("podMk1", "sigB"); // catalog entry changed

            Assert.Null(cache.TryGet(job, options));
        }

        [Fact]
        public void Invalidated_When_Previously_Unresolved_Part_Is_Added()
        {
            var catalog = new FakeCatalogIndex { Available = true };
            catalog.Set("podMk1", "sigA");
            var cache = NewCache(catalog);
            var job = JobWith("podMk1", "moddedPart");
            var options = new RenderOptions();

            // moddedPart was missing at render time -> partial render cached.
            cache.Store(job, options, ResultWith(missing: new List<string> { "moddedPart" }));
            Assert.NotNull(cache.TryGet(job, options));

            catalog.Set("moddedPart", "sigNew"); // the mod got installed

            Assert.Null(cache.TryGet(job, options));
        }

        [Fact]
        public void Hit_When_Part_Was_Skipped_But_Still_In_Catalog()
        {
            // A legacy part (e.g. a .DAE strut) is present in the catalog but not renderable, so it is
            // skipped. Repeats must still hit the cache; the Contains check is only for missing parts.
            var catalog = new FakeCatalogIndex { Available = true };
            catalog.Set("podMk1", "sigA");
            catalog.Set("strutConnector", "sigStrut");
            var cache = NewCache(catalog);
            var job = JobWith("podMk1", "strutConnector");
            var options = new RenderOptions();

            cache.Store(job, options, ResultWith(skipped: new List<string> { "strutConnector" }));

            Assert.NotNull(cache.TryGet(job, options));
        }

        [Fact]
        public void Invalidated_When_Skipped_Part_Entry_Changes()
        {
            var catalog = new FakeCatalogIndex { Available = true };
            catalog.Set("podMk1", "sigA");
            catalog.Set("strutConnector", "sigStrut");
            var cache = NewCache(catalog);
            var job = JobWith("podMk1", "strutConnector");
            var options = new RenderOptions();
            cache.Store(job, options, ResultWith(skipped: new List<string> { "strutConnector" }));

            catalog.Set("strutConnector", "sigStrutWithMuModel"); // entry gained a renderable model

            Assert.Null(cache.TryGet(job, options));
        }

        [Fact]
        public void Different_Options_Produce_Different_Keys()
        {
            var catalog = new FakeCatalogIndex { Available = true };
            catalog.Set("podMk1", "sigA");
            var cache = NewCache(catalog);
            var job = JobWith("podMk1");

            cache.Store(job, new RenderOptions { Width = 64, Height = 64 }, ResultWith());

            Assert.Null(cache.TryGet(job, new RenderOptions { Width = 128, Height = 128 }));
        }

        [Fact]
        public void Fast_And_Full_Renders_Produce_Different_Keys()
        {
            var catalog = new FakeCatalogIndex { Available = true };
            catalog.Set("podMk1", "sigA");
            var cache = NewCache(catalog);
            var job = JobWith("podMk1");

            cache.Store(job, new RenderOptions { Lod = false }, ResultWith());

            // The fast (LOD) render of the same vessel is a different image; it must not hit the
            // full-resolution cache entry.
            Assert.Null(cache.TryGet(job, new RenderOptions { Lod = true }));
        }

        private sealed class FakeCatalogIndex : ICatalogIndex
        {
            private readonly Dictionary<string, string> _signatures = new();

            public bool Available { get; set; }
            public bool IsAvailable => Available;
            public string Version => "test";

            public void Set(string name, string signature) => _signatures[name] = signature;

            public bool Contains(string partName) => _signatures.ContainsKey(partName);

            public string? SignatureFor(string partName) =>
                _signatures.TryGetValue(partName, out var s) ? s : null;
        }
    }
}

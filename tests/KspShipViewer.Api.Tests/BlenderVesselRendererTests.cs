using System.Threading;
using System.Threading.Tasks;
using KspShipViewer.Api.Rendering;
using KspShipViewer.Core.Rendering;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KspShipViewer.Api.Tests
{
    public class BlenderVesselRendererTests
    {
        [Fact]
        public async Task Throws_When_Blender_Not_Configured()
        {
            var renderer = new BlenderVesselRenderer(
                Options.Create(new BlenderOptions()),
                NullLogger<BlenderVesselRenderer>.Instance);

            var job = new RenderJob();
            job.Parts.Add(new RenderPart { Name = "probeStackLarge" });

            await Assert.ThrowsAsync<RendererNotConfiguredException>(
                () => renderer.RenderAsync(job, new RenderOptions(), CancellationToken.None));
        }
    }
}

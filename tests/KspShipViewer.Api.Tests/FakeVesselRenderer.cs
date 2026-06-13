using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KspShipViewer.Api.Rendering;
using KspShipViewer.Core.Rendering;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Formats.Png;

namespace KspShipViewer.Api.Tests
{
    /// <summary>Produces deterministic solid-color PNG tiles so the endpoint can be tested without Blender.</summary>
    public sealed class FakeVesselRenderer : IVesselRenderer
    {
        public Task<IReadOnlyList<RenderedView>> RenderAsync(
            RenderJob job, RenderOptions options, CancellationToken cancellationToken)
        {
            var cameras = CameraViewResolver.Resolve(options);
            var views = new List<RenderedView>(cameras.Count);
            foreach (var camera in cameras)
                views.Add(new RenderedView(camera.Name, CreateTile(options.Width, options.Height)));

            return Task.FromResult<IReadOnlyList<RenderedView>>(views);
        }

        private static byte[] CreateTile(int width, int height)
        {
            using var image = new Image<Rgba32>(width, height, new Rgba32(20, 80, 160, 255));
            using var stream = new MemoryStream();
            image.Save(stream, new PngEncoder());
            return stream.ToArray();
        }
    }
}

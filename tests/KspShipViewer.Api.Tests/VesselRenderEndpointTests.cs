using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Threading.Tasks;
using KspShipViewer.Api.Rendering;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace KspShipViewer.Api.Tests
{
    public class VesselRenderEndpointTests : IClassFixture<WebApplicationFactory<Program>>
    {
        private readonly WebApplicationFactory<Program> _factory;

        public VesselRenderEndpointTests(WebApplicationFactory<Program> factory)
        {
            _factory = factory.WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IVesselRenderer>();
                    services.AddSingleton<IVesselRenderer, FakeVesselRenderer>();
                });
            });
        }

        private static StringContent VesselBody()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample-vessel.txt");
            return new StringContent(File.ReadAllText(path), Encoding.UTF8, "text/plain");
        }

        [Fact]
        public async Task Sheet_Layout_Returns_Single_Composite_Image()
        {
            var client = _factory.CreateClient();

            var response = await client.PostAsync(
                "/v1/vessels/render?layout=sheet&views=front,side,top,iso&width=64&height=64", VesselBody());

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);

            var bytes = await response.Content.ReadAsByteArrayAsync();
            using var image = Image.Load<Rgba32>(bytes);

            // Four 64px views tile into a 2x2 grid.
            Assert.Equal(128, image.Width);
            Assert.Equal(128, image.Height);
        }

        [Fact]
        public async Task Separate_Layout_Returns_Json_Views_Without_Sheet()
        {
            var client = _factory.CreateClient();

            var response = await client.PostAsync(
                "/v1/vessels/render?layout=separate&views=front,side&width=64&height=64", VesselBody());

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var payload = await response.Content.ReadFromJsonAsync<RenderResponseDto>();

            Assert.NotNull(payload);
            Assert.Equal(2, payload!.Views.Length);
            Assert.Null(payload.Sheet);
        }

        [Fact]
        public async Task Both_Layout_Returns_Views_And_Sheet()
        {
            var client = _factory.CreateClient();

            var response = await client.PostAsync(
                "/v1/vessels/render?layout=both&angles=6&width=48&height=48", VesselBody());

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var payload = await response.Content.ReadFromJsonAsync<RenderResponseDto>();

            Assert.NotNull(payload);
            Assert.Equal(6, payload!.Views.Length);
            Assert.NotNull(payload.Sheet);
        }

        [Fact]
        public async Task Empty_Body_Returns_BadRequest()
        {
            var client = _factory.CreateClient();

            var response = await client.PostAsync(
                "/v1/vessels/render", new StringContent("", Encoding.UTF8, "text/plain"));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        private sealed class RenderResponseDto
        {
            public EncodedImageDto[] Views { get; set; } = Array.Empty<EncodedImageDto>();
            public EncodedImageDto? Sheet { get; set; }
        }

        private sealed class EncodedImageDto
        {
            public string Name { get; set; } = string.Empty;
            public string Base64 { get; set; } = string.Empty;
        }
    }
}

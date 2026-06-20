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
                "/v1/vessels/render?layout=sheet&views=front,side,top,iso&width=64&height=64&wait=30", VesselBody());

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
                "/v1/vessels/render?layout=separate&views=front,side&width=64&height=64&wait=30", VesselBody());

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var payload = await response.Content.ReadFromJsonAsync<RenderResponseDto>();

            Assert.NotNull(payload);
            Assert.Equal(2, payload!.Views.Length);
            Assert.Null(payload.Sheet);
            Assert.False(payload.Partial);
        }

        [Fact]
        public async Task Both_Layout_Returns_Views_And_Sheet()
        {
            var client = _factory.CreateClient();

            var response = await client.PostAsync(
                "/v1/vessels/render?layout=both&angles=6&width=48&height=48&wait=30", VesselBody());

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var payload = await response.Content.ReadFromJsonAsync<RenderResponseDto>();

            Assert.NotNull(payload);
            Assert.Equal(6, payload!.Views.Length);
            Assert.NotNull(payload.Sheet);
        }

        [Fact]
        public async Task Submit_Without_Wait_Returns_202_With_Poll_Url()
        {
            var client = _factory.CreateClient();

            var response = await client.PostAsync(
                "/v1/vessels/render?layout=separate&views=front,side&width=64&height=64", VesselBody());

            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var accepted = await response.Content.ReadFromJsonAsync<JobAcceptedDto>();

            Assert.NotNull(accepted);
            Assert.False(string.IsNullOrWhiteSpace(accepted!.JobId));
            Assert.Equal($"/v1/jobs/{accepted.JobId}", accepted.StatusUrl);
        }

        [Fact]
        public async Task Polling_Job_Eventually_Returns_Rendered_Views()
        {
            var client = _factory.CreateClient();

            var submit = await client.PostAsync(
                "/v1/vessels/render?layout=separate&views=front,side&width=64&height=64", VesselBody());
            Assert.Equal(HttpStatusCode.Accepted, submit.StatusCode);
            var accepted = await submit.Content.ReadFromJsonAsync<JobAcceptedDto>();

            // Long-poll the job to completion.
            var poll = await client.GetAsync($"/v1/jobs/{accepted!.JobId}?wait=30");

            Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
            var payload = await poll.Content.ReadFromJsonAsync<RenderResponseDto>();
            Assert.NotNull(payload);
            Assert.Equal(2, payload!.Views.Length);
        }

        [Fact]
        public async Task Unknown_Job_Returns_NotFound()
        {
            var client = _factory.CreateClient();

            var response = await client.GetAsync("/v1/jobs/does-not-exist");

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Fact]
        public async Task Empty_Body_Returns_BadRequest()
        {
            var client = _factory.CreateClient();

            var response = await client.PostAsync(
                "/v1/vessels/render", new StringContent("", Encoding.UTF8, "text/plain"));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        [Fact]
        public async Task Liveness_Always_Returns_Ok()
        {
            var client = _factory.CreateClient();

            var response = await client.GetAsync("/health");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        [Fact]
        public async Task Readiness_Returns_503_When_Renderer_Not_Configured()
        {
            // The test host runs in Pool mode with no Blender configured, so the pool stays dormant
            // and readiness reports unavailable even though the fake renderer can serve requests.
            var client = _factory.CreateClient();

            var response = await client.GetAsync("/health/ready");

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var payload = await response.Content.ReadFromJsonAsync<ReadinessDto>();
            Assert.NotNull(payload);
            Assert.False(payload!.Ready);
        }

        [Fact]
        public async Task Fast_Route_Returns_Composite_Image()
        {
            var client = _factory.CreateClient();

            var response = await client.PostAsync(
                "/v1/vessels/render/fast?layout=sheet&views=front,side,top,iso&width=64&height=64&wait=30", VesselBody());

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);

            var bytes = await response.Content.ReadAsByteArrayAsync();
            using var image = Image.Load<Rgba32>(bytes);

            // Four 64px views tile into a 2x2 grid, identical packaging to the full route.
            Assert.Equal(128, image.Width);
            Assert.Equal(128, image.Height);
        }

        private sealed class RenderResponseDto
        {
            public EncodedImageDto[] Views { get; set; } = Array.Empty<EncodedImageDto>();
            public EncodedImageDto? Sheet { get; set; }
            public bool Partial { get; set; }
        }

        private sealed class JobAcceptedDto
        {
            public string JobId { get; set; } = string.Empty;
            public string Status { get; set; } = string.Empty;
            public string StatusUrl { get; set; } = string.Empty;
        }

        private sealed class EncodedImageDto
        {
            public string Name { get; set; } = string.Empty;
            public string Base64 { get; set; } = string.Empty;
        }

        private sealed class ReadinessDto
        {
            public bool Ready { get; set; }
            public bool Configured { get; set; }
            public string Detail { get; set; } = string.Empty;
        }
    }
}

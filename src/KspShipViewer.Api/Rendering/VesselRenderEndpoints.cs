using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KspShipViewer.Api.Imaging;
using KspShipViewer.Core.Config;
using KspShipViewer.Core.Rendering;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace KspShipViewer.Api.Rendering
{
    public static class VesselRenderEndpoints
    {
        public static IEndpointRouteBuilder MapVesselRenderEndpoints(this IEndpointRouteBuilder routes)
        {
            routes.MapPost("/v1/vessels/render", RenderAsync)
                .WithName("RenderVessel")
                .WithTags("Vessels");

            return routes;
        }

        private static async Task<IResult> RenderAsync(
            HttpRequest request,
            IVesselRenderer renderer,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken)
        {
            var logger = loggerFactory.CreateLogger("VesselRender");

            string body;
            using (var reader = new StreamReader(request.Body))
                body = await reader.ReadToEndAsync(cancellationToken);

            if (string.IsNullOrWhiteSpace(body))
                return Results.BadRequest(new { message = "Request body must contain a vessel ConfigNode." });

            RenderJob job;
            try
            {
                var root = ConfigNodeParser.Parse(body);
                job = RenderJobBuilder.Build(root);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to parse vessel body.");
                return Results.BadRequest(new { message = "Could not parse the vessel ConfigNode.", detail = ex.Message });
            }

            if (job.Parts.Count == 0)
                return Results.BadRequest(new { message = "The vessel contains no PART nodes." });

            var options = RenderOptionsBinder.FromQuery(request.Query);

            IReadOnlyList<RenderedView> views;
            try
            {
                views = await renderer.RenderAsync(job, options, cancellationToken);
            }
            catch (RendererNotConfiguredException ex)
            {
                logger.LogError(ex, "Renderer not configured.");
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (UnresolvedPartsException ex)
            {
                return Results.Json(
                    new UnresolvedPartsResponse { Message = ex.Message, MissingParts = ex.PartNames },
                    statusCode: StatusCodes.Status422UnprocessableEntity);
            }
            catch (RenderFailedException ex)
            {
                logger.LogError(ex, "Render failed.");
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway);
            }

            return BuildResult(job, options, views);
        }

        private static IResult BuildResult(RenderJob job, RenderOptions options, IReadOnlyList<RenderedView> views)
        {
            var contentType = options.Format == OutputImageFormat.Webp ? "image/webp" : "image/png";

            switch (options.Layout)
            {
                case RenderLayout.Separate:
                    return Results.Json(BuildJson(job, contentType, views, sheet: null));

                case RenderLayout.Both:
                {
                    var sheetBytes = ContactSheetComposer.Compose(views, options.Format);
                    var sheet = new EncodedImage { Name = "sheet", Base64 = Convert.ToBase64String(sheetBytes) };
                    return Results.Json(BuildJson(job, contentType, views, sheet));
                }

                case RenderLayout.Sheet:
                default:
                {
                    var sheetBytes = ContactSheetComposer.Compose(views, options.Format);
                    return Results.File(sheetBytes, contentType, $"{SafeFileName(job)}.{Extension(options.Format)}");
                }
            }
        }

        private static RenderResponse BuildJson(
            RenderJob job, string contentType, IReadOnlyList<RenderedView> views, EncodedImage? sheet)
        {
            var response = new RenderResponse
            {
                VesselId = job.VesselId,
                VesselName = job.VesselName,
                ContentType = contentType,
                Sheet = sheet,
            };

            foreach (var view in views)
            {
                response.Views.Add(new EncodedImage
                {
                    Name = view.Name,
                    Base64 = Convert.ToBase64String(view.Image),
                });
            }

            return response;
        }

        private static string Extension(OutputImageFormat format) =>
            format == OutputImageFormat.Webp ? "webp" : "png";

        private static string SafeFileName(RenderJob job)
        {
            var name = string.IsNullOrWhiteSpace(job.VesselName) ? "vessel" : job.VesselName;
            foreach (var invalid in Path.GetInvalidFileNameChars())
                name = name.Replace(invalid, '_');
            return name;
        }
    }
}

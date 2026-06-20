using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KspShipViewer.Api.Imaging;
using KspShipViewer.Api.Rendering.Caching;
using KspShipViewer.Api.Rendering.Jobs;
using KspShipViewer.Core.Config;
using KspShipViewer.Core.Rendering;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace KspShipViewer.Api.Rendering
{
    public static class VesselRenderEndpoints
    {
        private const int MaxWaitSeconds = 60;

        public static IEndpointRouteBuilder MapVesselRenderEndpoints(
            this IEndpointRouteBuilder routes, string? rateLimiterPolicy = null)
        {
            // Full-resolution render: parts are drawn from their .mu models.
            var submit = routes.MapPost("/v1/vessels/render",
                    (HttpRequest request, IJobStore jobStore, IVesselRenderCache cache,
                        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
                        => SubmitAsync(request, jobStore, cache, loggerFactory, cancellationToken, lod: false))
                .WithName("RenderVessel")
                .WithTags("Vessels");

            // Fast render: parts are drawn from their baked low-res GLBs when available.
            var submitFast = routes.MapPost("/v1/vessels/render/fast",
                    (HttpRequest request, IJobStore jobStore, IVesselRenderCache cache,
                        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
                        => SubmitAsync(request, jobStore, cache, loggerFactory, cancellationToken, lod: true))
                .WithName("RenderVesselFast")
                .WithTags("Vessels");

            routes.MapGet("/v1/jobs/{jobId}", GetJobAsync)
                .WithName("GetRenderJob")
                .WithTags("Vessels");

            // Throttle only submissions; polling for an existing job stays unthrottled.
            if (!string.IsNullOrWhiteSpace(rateLimiterPolicy))
            {
                submit.RequireRateLimiting(rateLimiterPolicy);
                submitFast.RequireRateLimiting(rateLimiterPolicy);
            }

            return routes;
        }

        /// <summary>
        /// Parses the vessel, queues a render job, and either returns 202 with a poll URL or (when
        /// <c>?wait=</c> is given and the job finishes in time) the rendered result inline. When
        /// <paramref name="lod"/> is true the worker renders from per-part low-res GLBs (fast route).
        /// </summary>
        private static async Task<IResult> SubmitAsync(
            HttpRequest request,
            IJobStore jobStore,
            IVesselRenderCache cache,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken,
            bool lod)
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

            var options = RenderOptionsBinder.FromQuery(request.Query, lod);

            // A valid cache hit returns the image immediately (200), skipping the queue entirely.
            var cached = cache.TryGet(job, options);
            if (cached is not null)
                return BuildSuccess(job, options, cached, request.HttpContext);

            var jobId = jobStore.Submit(job, options);

            var wait = ParseWait(request.Query["wait"]);
            if (wait > TimeSpan.Zero)
            {
                var snapshot = await jobStore.WaitAsync(jobId, wait, cancellationToken);
                if (snapshot is { IsTerminal: true })
                    return BuildOutcome(snapshot, request.HttpContext);
            }

            return Accepted(jobId, RenderJobStatus.Queued);
        }

        /// <summary>Returns a job's status/result, optionally long-polling for completion via <c>?wait=</c>.</summary>
        private static async Task<IResult> GetJobAsync(
            string jobId,
            HttpRequest request,
            IJobStore jobStore,
            CancellationToken cancellationToken)
        {
            var snapshot = jobStore.Get(jobId);
            if (snapshot is null)
                return Results.NotFound(new { message = $"Unknown job '{jobId}'." });

            var wait = ParseWait(request.Query["wait"]);
            if (!snapshot.IsTerminal && wait > TimeSpan.Zero)
                snapshot = await jobStore.WaitAsync(jobId, wait, cancellationToken) ?? snapshot;

            return snapshot.IsTerminal
                ? BuildOutcome(snapshot, request.HttpContext)
                : Accepted(snapshot.JobId, snapshot.Status);
        }

        private static IResult BuildOutcome(RenderJobSnapshot snapshot, HttpContext httpContext)
        {
            if (snapshot.Status == RenderJobStatus.Failed)
                return BuildFailure(snapshot.Error);

            return BuildSuccess(snapshot.Job, snapshot.Options, snapshot.Result!, httpContext);
        }

        private static IResult BuildFailure(RenderJobError? error)
        {
            if (error is null)
                return Results.Problem("Render failed.", statusCode: StatusCodes.Status502BadGateway);

            return error.Kind switch
            {
                RenderJobErrorKind.NotConfigured =>
                    Results.Problem(error.Message, statusCode: StatusCodes.Status503ServiceUnavailable),
                RenderJobErrorKind.QueueFull =>
                    Results.Problem(error.Message, statusCode: StatusCodes.Status503ServiceUnavailable),
                RenderJobErrorKind.Unresolved =>
                    Results.Json(
                        new UnresolvedPartsResponse { Message = error.Message, MissingParts = error.Parts },
                        statusCode: StatusCodes.Status422UnprocessableEntity),
                _ => Results.Problem(error.Message, statusCode: StatusCodes.Status502BadGateway),
            };
        }

        private static IResult BuildSuccess(
            RenderJob job, RenderOptions options, VesselRenderResult result, HttpContext httpContext)
        {
            var contentType = options.Format == OutputImageFormat.Webp ? "image/webp" : "image/png";
            var views = result.Views;

            switch (options.Layout)
            {
                case RenderLayout.Separate:
                    return Results.Json(BuildJson(job, contentType, result, sheet: null));

                case RenderLayout.Both:
                {
                    var sheetBytes = ContactSheetComposer.Compose(views, options.Format);
                    var sheet = new EncodedImage { Name = "sheet", Base64 = Convert.ToBase64String(sheetBytes) };
                    return Results.Json(BuildJson(job, contentType, result, sheet));
                }

                case RenderLayout.Sheet:
                default:
                {
                    // A raw image cannot carry JSON metadata, so partial renders are flagged via headers.
                    if (result.IsPartial)
                        AddPartialHeaders(httpContext, result);
                    var sheetBytes = ContactSheetComposer.Compose(views, options.Format);
                    return Results.File(sheetBytes, contentType, $"{SafeFileName(job)}.{Extension(options.Format)}");
                }
            }
        }

        private static RenderResponse BuildJson(
            RenderJob job, string contentType, VesselRenderResult result, EncodedImage? sheet)
        {
            var response = new RenderResponse
            {
                VesselId = job.VesselId,
                VesselName = job.VesselName,
                ContentType = contentType,
                Sheet = sheet,
                Partial = result.IsPartial,
                MissingParts = result.MissingParts,
                SkippedParts = result.SkippedParts,
            };

            foreach (var view in result.Views)
            {
                response.Views.Add(new EncodedImage
                {
                    Name = view.Name,
                    Base64 = Convert.ToBase64String(view.Image),
                });
            }

            return response;
        }

        private static IResult Accepted(string jobId, RenderJobStatus status)
        {
            var statusUrl = $"/v1/jobs/{jobId}";
            var body = new RenderJobAcceptedResponse
            {
                JobId = jobId,
                Status = StatusText(status),
                StatusUrl = statusUrl,
            };
            return Results.Accepted(statusUrl, body);
        }

        private static void AddPartialHeaders(HttpContext httpContext, VesselRenderResult result)
        {
            httpContext.Response.Headers["X-Partial-Render"] = "true";
            if (result.MissingParts.Count > 0)
                httpContext.Response.Headers["X-Missing-Parts"] = string.Join(",", result.MissingParts);
            if (result.SkippedParts.Count > 0)
                httpContext.Response.Headers["X-Skipped-Parts"] = string.Join(",", result.SkippedParts);
        }

        private static TimeSpan ParseWait(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || !int.TryParse(value, out var seconds))
                return TimeSpan.Zero;
            return TimeSpan.FromSeconds(Math.Clamp(seconds, 0, MaxWaitSeconds));
        }

        private static string StatusText(RenderJobStatus status) => status switch
        {
            RenderJobStatus.Queued => "queued",
            RenderJobStatus.Running => "running",
            RenderJobStatus.Succeeded => "succeeded",
            RenderJobStatus.Failed => "failed",
            _ => "unknown",
        };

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

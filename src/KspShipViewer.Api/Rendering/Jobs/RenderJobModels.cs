using System;
using System.Collections.Generic;
using KspShipViewer.Core.Rendering;

namespace KspShipViewer.Api.Rendering.Jobs
{
    /// <summary>Lifecycle state of an asynchronous render job.</summary>
    public enum RenderJobStatus
    {
        Queued = 0,
        Running = 1,
        Succeeded = 2,
        Failed = 3,
    }

    /// <summary>Classifies why a render job failed, so the API can pick the right HTTP status.</summary>
    public enum RenderJobErrorKind
    {
        /// <summary>The renderer is not configured (e.g. Blender path missing) -> 503.</summary>
        NotConfigured = 0,

        /// <summary>Requested parts are not in the catalog and nothing rendered -> 422.</summary>
        Unresolved = 1,

        /// <summary>The worker failed for a server-side reason -> 502.</summary>
        Failed = 2,

        /// <summary>The pool queue was full and the job was rejected -> 503.</summary>
        QueueFull = 3,
    }

    /// <summary>A render failure with enough context for the API to build a response.</summary>
    public sealed record RenderJobError(RenderJobErrorKind Kind, string Message, IReadOnlyList<string> Parts);

    /// <summary>An immutable point-in-time view of a job, safe to hand to request handlers.</summary>
    public sealed record RenderJobSnapshot(
        string JobId,
        RenderJobStatus Status,
        DateTimeOffset CreatedAt,
        DateTimeOffset? CompletedAt,
        RenderJob Job,
        RenderOptions Options,
        VesselRenderResult? Result,
        RenderJobError? Error)
    {
        public bool IsTerminal => Status is RenderJobStatus.Succeeded or RenderJobStatus.Failed;
    }
}

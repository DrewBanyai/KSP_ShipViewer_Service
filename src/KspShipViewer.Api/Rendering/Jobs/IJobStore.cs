using System;
using System.Threading;
using System.Threading.Tasks;
using KspShipViewer.Core.Rendering;

namespace KspShipViewer.Api.Rendering.Jobs
{
    /// <summary>
    /// Accepts render jobs, runs them in the background, and exposes their status/result. Enables the
    /// async API (202 + poll) and long-poll (<c>?wait=</c>) without blocking a request thread on Blender.
    /// </summary>
    public interface IJobStore
    {
        /// <summary>Queues a job for background rendering and returns its id immediately.</summary>
        string Submit(RenderJob job, RenderOptions options);

        /// <summary>Returns a snapshot of the job, or <c>null</c> when the id is unknown.</summary>
        RenderJobSnapshot? Get(string jobId);

        /// <summary>
        /// Awaits the job's completion for up to <paramref name="timeout"/>, then returns its current
        /// snapshot. Returns immediately if already complete (or <paramref name="timeout"/> is zero),
        /// and <c>null</c> when the id is unknown.
        /// </summary>
        Task<RenderJobSnapshot?> WaitAsync(string jobId, TimeSpan timeout, CancellationToken cancellationToken);
    }
}

using System.Threading;
using System.Threading.Tasks;

namespace KspShipViewer.Api.Rendering
{
    /// <summary>
    /// A prepared Blender render unit: the request has already been marshalled to
    /// <paramref name="RequestPath"/> and the executor must produce <paramref name="ResultPath"/>
    /// (plus the view images under <paramref name="OutDir"/>).
    /// </summary>
    public sealed record BlenderJob(string JobId, string RequestPath, string ResultPath, string OutDir);

    /// <summary>
    /// Executes a prepared <see cref="BlenderJob"/> to completion, abstracting over whether a fresh
    /// (cold) Blender process is launched per job or a warm worker from a pool is reused.
    /// </summary>
    /// <remarks>
    /// Implementations own only the process lifecycle and the worker protocol. Marshalling the
    /// request and interpreting result.json/images is the renderer's responsibility, keeping
    /// execution strategy and result handling cleanly separated.
    /// </remarks>
    public interface IBlenderExecutor
    {
        /// <summary>
        /// Runs the job. Throws <see cref="RenderFailedException"/> on a worker/process failure and
        /// <see cref="RenderQueueFullException"/> when the pool cannot accept more work. Completion
        /// only means result.json was produced; per-job render errors are reported inside it.
        /// </summary>
        Task ExecuteAsync(BlenderJob job, CancellationToken cancellationToken);
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KspShipViewer.Api.Rendering.Caching;
using KspShipViewer.Core.Rendering;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KspShipViewer.Api.Rendering.Jobs
{
    /// <summary>
    /// In-memory <see cref="IJobStore"/>: each submitted job runs on a background task via the
    /// <see cref="IVesselRenderer"/> and its result is held in process for polling/long-poll.
    /// Completed jobs are trimmed once a retention cap is exceeded to bound memory.
    /// </summary>
    /// <remarks>
    /// Results live only in this process; a future durable/distributed store can replace this without
    /// touching the API surface. Concurrency is bounded downstream by the worker pool, so this store
    /// intentionally does not throttle submission.
    /// </remarks>
    public sealed class InMemoryJobStore : IJobStore
    {
        private const int MaxRetainedJobs = 500;

        private readonly IVesselRenderer _renderer;
        private readonly IVesselRenderCache _cache;
        private readonly ILogger<InMemoryJobStore> _logger;
        private readonly CancellationToken _appStopping;
        private readonly ConcurrentDictionary<string, JobRecord> _jobs = new();

        public InMemoryJobStore(
            IVesselRenderer renderer,
            IVesselRenderCache cache,
            ILogger<InMemoryJobStore> logger,
            IHostApplicationLifetime lifetime)
        {
            _renderer = renderer;
            _cache = cache;
            _logger = logger;
            _appStopping = lifetime.ApplicationStopping;
        }

        public string Submit(RenderJob job, RenderOptions options)
        {
            var record = new JobRecord(Guid.NewGuid().ToString("N"), job, options);
            _jobs[record.JobId] = record;
            Trim();
            _ = Task.Run(() => ProcessAsync(record));
            return record.JobId;
        }

        public RenderJobSnapshot? Get(string jobId) =>
            _jobs.TryGetValue(jobId, out var record) ? record.Snapshot() : null;

        public async Task<RenderJobSnapshot?> WaitAsync(
            string jobId, TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (!_jobs.TryGetValue(jobId, out var record))
                return null;

            if (!record.Completion.Task.IsCompleted && timeout > TimeSpan.Zero)
            {
                try
                {
                    await record.Completion.Task.WaitAsync(timeout, cancellationToken);
                }
                catch (TimeoutException)
                {
                    // Long-poll window elapsed; return the still-pending snapshot.
                }
            }

            return record.Snapshot();
        }

        private async Task ProcessAsync(JobRecord record)
        {
            record.MarkRunning();
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(_appStopping);
                var result = await _renderer.RenderAsync(record.Job, record.Options, linked.Token);
                // Cache only successful renders (partial included); failures are never cached.
                _cache.Store(record.Job, record.Options, result);
                record.MarkSucceeded(result);
            }
            catch (RendererNotConfiguredException ex)
            {
                record.MarkFailed(new RenderJobError(RenderJobErrorKind.NotConfigured, ex.Message, Array.Empty<string>()));
            }
            catch (RenderQueueFullException ex)
            {
                record.MarkFailed(new RenderJobError(RenderJobErrorKind.QueueFull, ex.Message, Array.Empty<string>()));
            }
            catch (UnresolvedPartsException ex)
            {
                record.MarkFailed(new RenderJobError(RenderJobErrorKind.Unresolved, ex.Message, ex.PartNames));
            }
            catch (RenderFailedException ex)
            {
                record.MarkFailed(new RenderJobError(RenderJobErrorKind.Failed, ex.Message, Array.Empty<string>()));
            }
            catch (OperationCanceledException)
            {
                record.MarkFailed(new RenderJobError(
                    RenderJobErrorKind.Failed, "Render was canceled (server shutting down).", Array.Empty<string>()));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected failure rendering job {JobId}.", record.JobId);
                record.MarkFailed(new RenderJobError(
                    RenderJobErrorKind.Failed, "An unexpected error occurred while rendering.", Array.Empty<string>()));
            }
        }

        private void Trim()
        {
            if (_jobs.Count <= MaxRetainedJobs)
                return;

            var toRemove = _jobs.Values
                .Where(r => r.IsTerminal)
                .OrderBy(r => r.CreatedAt)
                .Take(_jobs.Count - MaxRetainedJobs)
                .ToList();

            foreach (var record in toRemove)
                _jobs.TryRemove(record.JobId, out _);
        }

        private sealed class JobRecord
        {
            private readonly object _gate = new();
            private RenderJobStatus _status = RenderJobStatus.Queued;
            private DateTimeOffset? _completedAt;
            private VesselRenderResult? _result;
            private RenderJobError? _error;

            public JobRecord(string jobId, RenderJob job, RenderOptions options)
            {
                JobId = jobId;
                Job = job;
                Options = options;
                CreatedAt = DateTimeOffset.UtcNow;
            }

            public string JobId { get; }
            public RenderJob Job { get; }
            public RenderOptions Options { get; }
            public DateTimeOffset CreatedAt { get; }
            public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public bool IsTerminal
            {
                get { lock (_gate) { return _status is RenderJobStatus.Succeeded or RenderJobStatus.Failed; } }
            }

            public void MarkRunning()
            {
                lock (_gate)
                {
                    if (_status == RenderJobStatus.Queued)
                        _status = RenderJobStatus.Running;
                }
            }

            public void MarkSucceeded(VesselRenderResult result)
            {
                lock (_gate)
                {
                    _status = RenderJobStatus.Succeeded;
                    _result = result;
                    _completedAt = DateTimeOffset.UtcNow;
                }
                Completion.TrySetResult();
            }

            public void MarkFailed(RenderJobError error)
            {
                lock (_gate)
                {
                    _status = RenderJobStatus.Failed;
                    _error = error;
                    _completedAt = DateTimeOffset.UtcNow;
                }
                Completion.TrySetResult();
            }

            public RenderJobSnapshot Snapshot()
            {
                lock (_gate)
                {
                    return new RenderJobSnapshot(JobId, _status, CreatedAt, _completedAt, Job, Options, _result, _error);
                }
            }
        }
    }
}

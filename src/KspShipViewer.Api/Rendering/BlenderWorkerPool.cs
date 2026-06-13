using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KspShipViewer.Api.Rendering
{
    /// <summary>
    /// A pool of persistent (warm) Blender workers fronted by a bounded queue. Eliminates per-request
    /// cold starts and bounds concurrency: at most <c>PoolSize</c> renders run at once and at most
    /// <c>MaxQueueLength</c> jobs wait, beyond which work is rejected with backpressure.
    /// </summary>
    public sealed class BlenderWorkerPool : IHostedService, IBlenderExecutor, IRenderReadiness, IDisposable
    {
        private readonly BlenderOptions _options;
        private readonly ILogger<BlenderWorkerPool> _logger;
        private readonly ILoggerFactory _loggerFactory;
        private readonly List<Task> _consumers = new();
        private readonly CancellationTokenSource _stopping = new();

        private Channel<RenderWorkItem>? _queue;
        private BlenderWorker?[] _slots = Array.Empty<BlenderWorker?>();
        private int _poolSize;
        private bool _configured;
        private bool _disposed;

        public BlenderWorkerPool(
            IOptions<BlenderOptions> options,
            ILoggerFactory loggerFactory)
        {
            _options = options.Value;
            _loggerFactory = loggerFactory;
            _logger = loggerFactory.CreateLogger<BlenderWorkerPool>();
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            if (!TryValidateConfiguration(out var reason))
            {
                // Stay dormant rather than crash the host; the renderer reports a clear 503 if used.
                _logger.LogWarning("Blender worker pool is dormant: {Reason}", reason);
                return Task.CompletedTask;
            }

            _poolSize = _options.PoolSize > 0
                ? _options.PoolSize
                : Math.Max(1, Math.Min(Environment.ProcessorCount, 2));

            var capacity = _options.MaxQueueLength > 0 ? _options.MaxQueueLength : 32;
            _queue = Channel.CreateBounded<RenderWorkItem>(new BoundedChannelOptions(capacity)
            {
                SingleReader = false,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait,
            });

            _slots = new BlenderWorker?[_poolSize];
            _configured = true;
            for (var i = 0; i < _poolSize; i++)
            {
                var slot = i;
                _consumers.Add(Task.Run(() => ConsumerLoopAsync(slot, _stopping.Token)));
            }

            _logger.LogInformation(
                "Blender worker pool starting with {PoolSize} warm worker(s), queue capacity {Capacity}.",
                _poolSize, capacity);
            return Task.CompletedTask;
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            _queue?.Writer.TryComplete();
            CancelStopping();
            try
            {
                await Task.WhenAll(_consumers).WaitAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Blender worker pool did not stop cleanly.");
            }
        }

        public async Task ExecuteAsync(BlenderJob job, CancellationToken cancellationToken)
        {
            if (!_configured || _queue is null)
                throw new RenderFailedException("Blender worker pool is not available.");

            var item = new RenderWorkItem(job, cancellationToken);
            using var registration = cancellationToken.Register(static state =>
                ((RenderWorkItem)state!).Completion.TrySetCanceled(), item);

            if (!_queue.Writer.TryWrite(item))
                throw new RenderQueueFullException(_options.MaxQueueLength);

            await item.Completion.Task;
        }

        public bool IsConfigured => _configured;

        public bool IsReady
        {
            get
            {
                if (!_configured)
                    return false;
                foreach (var worker in _slots)
                    if (worker is { IsReady: true })
                        return true;
                return false;
            }
        }

        public string Detail
        {
            get
            {
                if (!_configured)
                    return "Blender worker pool is dormant (not configured).";
                var ready = 0;
                foreach (var worker in _slots)
                    if (worker is { IsReady: true })
                        ready++;
                return $"{ready}/{_poolSize} warm worker(s) ready.";
            }
        }

        private async Task ConsumerLoopAsync(int slot, CancellationToken stopToken)
        {
            var workerName = $"w{slot}";
            BlenderWorker? worker = null;
            try
            {
                while (!stopToken.IsCancellationRequested)
                {
                    if (worker is null || !worker.IsHealthy)
                    {
                        worker?.Dispose();
                        _slots[slot] = null;
                        worker = await TryStartWorkerAsync(workerName, stopToken);
                        _slots[slot] = worker;
                        if (worker is null)
                        {
                            // Startup failed; back off so a misconfiguration does not spin hot.
                            try { await Task.Delay(TimeSpan.FromSeconds(5), stopToken); }
                            catch (OperationCanceledException) { break; }
                            continue;
                        }
                    }

                    RenderWorkItem item;
                    try
                    {
                        item = await _queue!.Reader.ReadAsync(stopToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (ChannelClosedException)
                    {
                        break;
                    }

                    if (item.Completion.Task.IsCompleted)
                        continue; // cancelled while queued

                    try
                    {
                        await worker.ExecuteAsync(
                            item.Job, TimeSpan.FromSeconds(_options.TimeoutSeconds), item.CancellationToken);
                        item.Completion.TrySetResult();
                    }
                    catch (OperationCanceledException)
                    {
                        item.Completion.TrySetCanceled();
                    }
                    catch (Exception ex)
                    {
                        item.Completion.TrySetException(ex);
                    }

                    if (!worker.IsHealthy ||
                        (_options.MaxJobsPerWorker > 0 && worker.JobsProcessed >= _options.MaxJobsPerWorker))
                    {
                        _logger.LogInformation(
                            "Recycling warm worker '{Worker}' after {Jobs} job(s) (healthy: {Healthy}).",
                            workerName, worker.JobsProcessed, worker.IsHealthy);
                        worker.Dispose();
                        worker = null;
                        _slots[slot] = null;
                    }
                }
            }
            finally
            {
                worker?.Dispose();
                if (slot < _slots.Length)
                    _slots[slot] = null;
            }
        }

        private async Task<BlenderWorker?> TryStartWorkerAsync(string workerName, CancellationToken stopToken)
        {
            var worker = new BlenderWorker(workerName, _options, _loggerFactory.CreateLogger<BlenderWorker>());
            try
            {
                await worker.StartAsync(stopToken);
                return worker;
            }
            catch (OperationCanceledException)
            {
                worker.Dispose();
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to start warm Blender worker '{Worker}'.", workerName);
                worker.Dispose();
                return null;
            }
        }

        private bool TryValidateConfiguration(out string reason)
        {
            if (string.IsNullOrWhiteSpace(_options.ExecutablePath) || !File.Exists(_options.ExecutablePath))
            {
                reason = "Blender executable is not configured (Blender:ExecutablePath).";
                return false;
            }

            if (!File.Exists(_options.WorkerScriptPath))
            {
                reason = $"Warm worker script not found at '{_options.WorkerScriptPath}'.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(_options.CatalogPath) || !File.Exists(_options.CatalogPath))
            {
                reason = "Part catalog is not configured (Blender:CatalogPath).";
                return false;
            }

            if (string.IsNullOrWhiteSpace(_options.MuReaderPath) || !Directory.Exists(_options.MuReaderPath))
            {
                reason = "mu.py reader directory is not configured (Blender:MuReaderPath).";
                return false;
            }

            reason = string.Empty;
            return true;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            CancelStopping();
            _stopping.Dispose();
        }

        private void CancelStopping()
        {
            try
            {
                _stopping.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Shutdown can run StopAsync and Dispose in either order across hosts; ignore.
            }
        }

        private sealed class RenderWorkItem
        {
            public RenderWorkItem(BlenderJob job, CancellationToken cancellationToken)
            {
                Job = job;
                CancellationToken = cancellationToken;
            }

            public BlenderJob Job { get; }

            public CancellationToken CancellationToken { get; }

            public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}

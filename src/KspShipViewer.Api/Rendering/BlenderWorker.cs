using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace KspShipViewer.Api.Rendering
{
    /// <summary>
    /// Wraps a single persistent (warm) Blender process running worker_server.py. Pays Blender's
    /// startup + catalog-load cost once, then renders jobs over a line protocol on stdin/stdout.
    /// </summary>
    /// <remarks>
    /// Not thread-safe: exactly one job may be in flight at a time. The owning
    /// <see cref="BlenderWorkerPool"/> consumer loop guarantees serialized calls to
    /// <see cref="ExecuteAsync"/>. Any process exit or dispatch failure marks the worker
    /// unhealthy so the pool can recycle it.
    /// </remarks>
    internal sealed class BlenderWorker : IDisposable
    {
        private const string ReadyPrefix = "KSPSV::READY";
        private const string DonePrefix = "KSPSV::DONE";
        private const string ErrorPrefix = "KSPSV::ERROR";

        private static readonly JsonSerializerOptions EnvelopeJson = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        private readonly BlenderOptions _options;
        private readonly ILogger _logger;
        private readonly string _name;
        private readonly object _gate = new();
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly StringBuilder _recentStderr = new();

        private Process? _process;
        private StreamWriter? _stdin;
        private PendingJob? _pending;
        private volatile bool _faulted;
        private int _jobsProcessed;

        public BlenderWorker(string name, BlenderOptions options, ILogger logger)
        {
            _name = name;
            _options = options;
            _logger = logger;
        }

        public int JobsProcessed => _jobsProcessed;

        public bool IsHealthy => !_faulted && _process is { HasExited: false };

        /// <summary>True once the worker has finished its one-time init and is ready for jobs.</summary>
        public bool IsReady => _ready.Task.IsCompletedSuccessfully && IsHealthy;

        public string? CatalogVersion { get; private set; }

        /// <summary>Launches Blender and waits for the worker's READY sentinel (one-time init).</summary>
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            if (!File.Exists(_options.WorkerScriptPath))
                throw new RendererNotConfiguredException(
                    $"Warm worker script not found at '{_options.WorkerScriptPath}'.");

            var startInfo = new ProcessStartInfo
            {
                FileName = _options.ExecutablePath,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            startInfo.ArgumentList.Add("--background");
            startInfo.ArgumentList.Add("--python");
            startInfo.ArgumentList.Add(_options.WorkerScriptPath);
            startInfo.ArgumentList.Add("--");
            startInfo.ArgumentList.Add("--catalog");
            startInfo.ArgumentList.Add(_options.CatalogPath);
            startInfo.ArgumentList.Add("--mu-lib");
            startInfo.ArgumentList.Add(_options.MuReaderPath);
            if (_options.MeshCacheSize > 0)
            {
                startInfo.ArgumentList.Add("--mesh-cache-size");
                startInfo.ArgumentList.Add(_options.MeshCacheSize.ToString(CultureInfo.InvariantCulture));
            }

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => OnStdout(e.Data);
            process.ErrorDataReceived += (_, e) => OnStderr(e.Data);
            process.Exited += (_, _) => OnExited();

            if (!process.Start())
                throw new RenderFailedException($"Failed to start warm Blender worker '{_name}'.");

            _process = process;
            WindowsProcessJob.TryAssign(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _stdin = process.StandardInput;

            try
            {
                await _ready.Task.WaitAsync(TimeSpan.FromSeconds(_options.StartupTimeoutSeconds), cancellationToken);
            }
            catch (TimeoutException)
            {
                _faulted = true;
                throw new RenderFailedException(
                    $"Warm Blender worker '{_name}' did not become ready within {_options.StartupTimeoutSeconds}s.");
            }

            _logger.LogInformation("Warm Blender worker '{Worker}' ready (catalog version {Version}).",
                _name, CatalogVersion ?? "unknown");
        }

        /// <summary>Renders one prepared job, producing result.json. Throws on worker/process failure.</summary>
        public async Task ExecuteAsync(BlenderJob job, TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (!IsHealthy)
                throw new RenderFailedException($"Warm Blender worker '{_name}' is not healthy.");

            var pending = new PendingJob(job.JobId);
            lock (_gate)
            {
                if (_pending != null)
                    throw new InvalidOperationException($"Worker '{_name}' already has a job in flight.");
                _pending = pending;
            }

            var envelope = JsonSerializer.Serialize(
                new Envelope(job.JobId, job.RequestPath, job.ResultPath, job.OutDir), EnvelopeJson);

            try
            {
                await _stdin!.WriteLineAsync(envelope.AsMemory(), cancellationToken);
                await _stdin.FlushAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _faulted = true;
                ClearPending();
                throw new RenderFailedException($"Failed to dispatch job to warm worker '{_name}'.", ex);
            }

            Interlocked.Increment(ref _jobsProcessed);

            try
            {
                await pending.Completion.Task.WaitAsync(timeout, cancellationToken);
            }
            catch (TimeoutException)
            {
                _faulted = true;
                ClearPending();
                throw new RenderFailedException($"Warm Blender render timed out after {timeout.TotalSeconds:N0}s.");
            }
            catch (OperationCanceledException)
            {
                // Blender cannot abort a render mid-flight; recycle the worker so the next job is clean.
                _faulted = true;
                ClearPending();
                throw;
            }
        }

        private void OnStdout(string? line)
        {
            if (string.IsNullOrEmpty(line))
                return;

            if (line.StartsWith(ReadyPrefix, StringComparison.Ordinal))
            {
                CatalogVersion = Remainder(line, ReadyPrefix);
                _ready.TrySetResult();
                return;
            }

            if (line.StartsWith(DonePrefix, StringComparison.Ordinal))
            {
                CompletePending(Remainder(line, DonePrefix), error: null);
                return;
            }

            if (line.StartsWith(ErrorPrefix, StringComparison.Ordinal))
            {
                var rest = Remainder(line, ErrorPrefix);
                var split = rest.IndexOf(' ');
                var jobId = split < 0 ? rest : rest[..split];
                var message = split < 0 ? "worker error" : rest[(split + 1)..];
                CompletePending(jobId, message);
            }
            // Anything else is ordinary Blender stdout noise and is ignored.
        }

        private void OnStderr(string? line)
        {
            if (string.IsNullOrEmpty(line))
                return;
            lock (_recentStderr)
            {
                _recentStderr.AppendLine(line);
                if (_recentStderr.Length > 4000)
                    _recentStderr.Remove(0, _recentStderr.Length - 4000);
            }
        }

        private void OnExited()
        {
            _faulted = true;
            var detail = RecentStderr();
            lock (_gate)
            {
                _pending?.Completion.TrySetException(new RenderFailedException(
                    $"Warm Blender worker '{_name}' exited unexpectedly (code {ExitCodeSafe()}). {detail}"));
                _pending = null;
            }
            _ready.TrySetException(new RenderFailedException(
                $"Warm Blender worker '{_name}' exited during startup (code {ExitCodeSafe()}). {detail}"));
        }

        private void CompletePending(string jobId, string? error)
        {
            lock (_gate)
            {
                var pending = _pending;
                if (pending == null)
                    return;
                if (!string.Equals(pending.JobId, jobId, StringComparison.Ordinal))
                {
                    _logger.LogWarning("Worker '{Worker}' sentinel for job {Got} but {Expected} was in flight.",
                        _name, jobId, pending.JobId);
                }

                _pending = null;
                if (error == null)
                    pending.Completion.TrySetResult();
                else
                    pending.Completion.TrySetException(
                        new RenderFailedException($"Warm worker '{_name}' reported error: {error}"));
            }
        }

        private void ClearPending()
        {
            lock (_gate)
            {
                _pending = null;
            }
        }

        private static string Remainder(string line, string prefix) =>
            line.Length > prefix.Length ? line[prefix.Length..].Trim() : string.Empty;

        private int ExitCodeSafe()
        {
            try
            {
                return _process is { HasExited: true } p ? p.ExitCode : -1;
            }
            catch
            {
                return -1;
            }
        }

        private string RecentStderr()
        {
            lock (_recentStderr)
            {
                return _recentStderr.Length == 0 ? string.Empty : $"stderr: {_recentStderr}";
            }
        }

        public void Dispose()
        {
            try
            {
                if (_process is { HasExited: false })
                {
                    try
                    {
                        _stdin?.WriteLine("EXIT");
                        _stdin?.Flush();
                    }
                    catch
                    {
                        // ignore; we kill below if it does not exit promptly
                    }

                    if (!_process.WaitForExit(2000))
                        _process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Best effort shutdown.
            }
            finally
            {
                _process?.Dispose();
            }
        }

        private sealed class PendingJob
        {
            public PendingJob(string jobId) => JobId = jobId;

            public string JobId { get; }

            public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private sealed record Envelope(string JobId, string Request, string Result, string Out);
    }
}

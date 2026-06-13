using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KspShipViewer.Api.Rendering
{
    /// <summary>
    /// Launches a fresh Blender process (render_vessel.py) for every job. Simple and isolated, but
    /// pays Blender's cold-start cost each time; use <see cref="BlenderWorkerPool"/> for throughput.
    /// </summary>
    public sealed class OneShotBlenderExecutor : IBlenderExecutor
    {
        private readonly BlenderOptions _options;
        private readonly ILogger<OneShotBlenderExecutor> _logger;

        public OneShotBlenderExecutor(IOptions<BlenderOptions> options, ILogger<OneShotBlenderExecutor> logger)
        {
            _options = options.Value;
            _logger = logger;
        }

        public async Task ExecuteAsync(BlenderJob job, CancellationToken cancellationToken)
        {
            if (!File.Exists(_options.RenderScriptPath))
                throw new RendererNotConfiguredException(
                    $"Render worker script not found at '{_options.RenderScriptPath}'.");

            var startInfo = new ProcessStartInfo
            {
                FileName = _options.ExecutablePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            startInfo.ArgumentList.Add("--background");
            startInfo.ArgumentList.Add("--python");
            startInfo.ArgumentList.Add(_options.RenderScriptPath);
            startInfo.ArgumentList.Add("--");
            startInfo.ArgumentList.Add("--request");
            startInfo.ArgumentList.Add(job.RequestPath);
            startInfo.ArgumentList.Add("--result");
            startInfo.ArgumentList.Add(job.ResultPath);
            startInfo.ArgumentList.Add("--out");
            startInfo.ArgumentList.Add(job.OutDir);
            startInfo.ArgumentList.Add("--catalog");
            startInfo.ArgumentList.Add(_options.CatalogPath);
            startInfo.ArgumentList.Add("--mu-lib");
            startInfo.ArgumentList.Add(_options.MuReaderPath);

            using var process = new Process { StartInfo = startInfo };
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            process.OutputDataReceived += (_, e) => { if (e.Data != null) stdout.AppendLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };

            if (!process.Start())
                throw new RenderFailedException("Failed to start the Blender process.");

            WindowsProcessJob.TryAssign(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(_options.TimeoutSeconds));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            try
            {
                await process.WaitForExitAsync(linkedCts.Token);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                if (cancellationToken.IsCancellationRequested)
                    throw;
                throw new RenderFailedException($"Blender render timed out after {_options.TimeoutSeconds}s.");
            }

            if (process.ExitCode != 0)
            {
                _logger.LogError("Blender exited with {ExitCode}. stdout: {StdOut} stderr: {StdErr}",
                    process.ExitCode, stdout.ToString(), stderr.ToString());
                throw new RenderFailedException($"Blender exited with code {process.ExitCode}.");
            }
        }

        private static void TryKill(Process process)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best effort; the process may have already exited.
            }
        }
    }
}

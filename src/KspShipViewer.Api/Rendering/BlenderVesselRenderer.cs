using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KspShipViewer.Core.Rendering;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KspShipViewer.Api.Rendering
{
    /// <summary>
    /// Renders a vessel by invoking Blender in background mode against the worker script.
    /// The C# side is responsible only for marshalling the request, launching the process,
    /// and collecting the produced images; all geometry/material work lives in the Python worker.
    /// </summary>
    public sealed class BlenderVesselRenderer : IVesselRenderer
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
        };

        private readonly BlenderOptions _options;
        private readonly ILogger<BlenderVesselRenderer> _logger;

        public BlenderVesselRenderer(IOptions<BlenderOptions> options, ILogger<BlenderVesselRenderer> logger)
        {
            _options = options.Value;
            _logger = logger;
        }

        public async Task<IReadOnlyList<RenderedView>> RenderAsync(
            RenderJob job,
            RenderOptions options,
            CancellationToken cancellationToken)
        {
            EnsureConfigured();

            var cameras = CameraViewResolver.Resolve(options);
            var request = WorkerRequest.Create(job, options, cameras);

            var workDir = CreateWorkDirectory();
            try
            {
                var requestPath = Path.Combine(workDir, "request.json");
                var resultPath = Path.Combine(workDir, "result.json");
                await File.WriteAllTextAsync(requestPath, JsonSerializer.Serialize(request, JsonOptions), cancellationToken);

                await RunBlenderAsync(requestPath, resultPath, workDir, cancellationToken);

                var result = await ReadResultAsync(resultPath, cancellationToken);

                if (!string.IsNullOrEmpty(result.Error))
                    throw new RenderFailedException(result.Error!);

                // Only fail when nothing rendered. A partial vessel (e.g. legacy .DAE struts
                // the .mu reader can't load) still returns a useful image.
                if (result.Views.Count == 0)
                {
                    var unresolved = result.MissingParts.Concat(result.SkippedParts).ToList();
                    if (unresolved.Count > 0)
                        throw new UnresolvedPartsException(unresolved);
                    throw new RenderFailedException("Worker produced no views.");
                }

                if (result.MissingParts.Count > 0 || result.SkippedParts.Count > 0)
                {
                    _logger.LogWarning(
                        "Vessel rendered partially. Missing: {Missing}. Skipped: {Skipped}.",
                        string.Join(", ", result.MissingParts), string.Join(", ", result.SkippedParts));
                }

                return await ReadViewsAsync(result, workDir, cancellationToken);
            }
            finally
            {
                TryDeleteDirectory(workDir);
            }
        }

        private void EnsureConfigured()
        {
            if (string.IsNullOrWhiteSpace(_options.ExecutablePath) || !File.Exists(_options.ExecutablePath))
                throw new RendererNotConfiguredException(
                    "Blender executable is not configured. Set Blender:ExecutablePath to a valid Blender install.");

            if (!File.Exists(_options.RenderScriptPath))
                throw new RendererNotConfiguredException(
                    $"Render worker script not found at '{_options.RenderScriptPath}'.");

            if (string.IsNullOrWhiteSpace(_options.CatalogPath) || !File.Exists(_options.CatalogPath))
                throw new RendererNotConfiguredException(
                    "Part catalog is not configured. Run build_catalog.py and set Blender:CatalogPath.");

            if (string.IsNullOrWhiteSpace(_options.MuReaderPath) || !Directory.Exists(_options.MuReaderPath))
                throw new RendererNotConfiguredException(
                    "mu.py reader directory is not configured. Set Blender:MuReaderPath to the io_object_mu folder.");
        }

        private string CreateWorkDirectory()
        {
            var root = string.IsNullOrWhiteSpace(_options.WorkRoot)
                ? Path.Combine(Path.GetTempPath(), "ksp-shipviewer")
                : _options.WorkRoot;

            var dir = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private async Task RunBlenderAsync(string requestPath, string resultPath, string workDir, CancellationToken cancellationToken)
        {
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
            startInfo.ArgumentList.Add(requestPath);
            startInfo.ArgumentList.Add("--result");
            startInfo.ArgumentList.Add(resultPath);
            startInfo.ArgumentList.Add("--out");
            startInfo.ArgumentList.Add(workDir);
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
                throw new RenderFailedException(
                    $"Blender render timed out after {_options.TimeoutSeconds}s.");
            }

            if (process.ExitCode != 0)
            {
                _logger.LogError("Blender exited with {ExitCode}. stdout: {StdOut} stderr: {StdErr}",
                    process.ExitCode, stdout.ToString(), stderr.ToString());
                throw new RenderFailedException($"Blender exited with code {process.ExitCode}.");
            }
        }

        private static async Task<WorkerResult> ReadResultAsync(string resultPath, CancellationToken cancellationToken)
        {
            if (!File.Exists(resultPath))
                throw new RenderFailedException("Worker did not produce a result file.");

            var json = await File.ReadAllTextAsync(resultPath, cancellationToken);
            var result = JsonSerializer.Deserialize<WorkerResult>(json, JsonOptions);
            return result ?? throw new RenderFailedException("Worker produced an unreadable result file.");
        }

        private static async Task<IReadOnlyList<RenderedView>> ReadViewsAsync(
            WorkerResult result, string workDir, CancellationToken cancellationToken)
        {
            var views = new List<RenderedView>(result.Views.Count);
            foreach (var view in result.Views)
            {
                var path = Path.IsPathRooted(view.File) ? view.File : Path.Combine(workDir, view.File);
                if (!File.Exists(path))
                    throw new RenderFailedException($"Worker reported view '{view.Name}' but '{path}' is missing.");

                var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
                views.Add(new RenderedView(view.Name, bytes));
            }

            return views;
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

        private static void TryDeleteDirectory(string dir)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // Scratch directory cleanup is best effort.
            }
        }
    }
}

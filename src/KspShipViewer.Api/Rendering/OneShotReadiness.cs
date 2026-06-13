using System.IO;
using Microsoft.Extensions.Options;

namespace KspShipViewer.Api.Rendering
{
    /// <summary>
    /// Readiness for one-shot mode: there is no warm state to wait on, so the service is ready as soon
    /// as Blender, the catalog, the mu reader, and the render script are all present.
    /// </summary>
    public sealed class OneShotReadiness : IRenderReadiness
    {
        private readonly BlenderOptions _options;

        public OneShotReadiness(IOptions<BlenderOptions> options) => _options = options.Value;

        public bool IsConfigured => Describe() is null;

        public bool IsReady => IsConfigured;

        public string Detail => Describe() ?? "ready (one-shot)";

        private string? Describe()
        {
            if (string.IsNullOrWhiteSpace(_options.ExecutablePath) || !File.Exists(_options.ExecutablePath))
                return "Blender executable is not configured.";
            if (!File.Exists(_options.RenderScriptPath))
                return $"Render script not found at '{_options.RenderScriptPath}'.";
            if (string.IsNullOrWhiteSpace(_options.CatalogPath) || !File.Exists(_options.CatalogPath))
                return "Part catalog is not configured.";
            if (string.IsNullOrWhiteSpace(_options.MuReaderPath) || !Directory.Exists(_options.MuReaderPath))
                return "mu.py reader directory is not configured.";
            return null;
        }
    }
}

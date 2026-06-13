namespace KspShipViewer.Api.Rendering
{
    /// <summary>Configuration for the Blender-based renderer, bound from the <c>Blender</c> section.</summary>
    public sealed class BlenderOptions
    {
        public const string SectionName = "Blender";

        /// <summary>Absolute path to the Blender executable. When empty, the renderer is treated as not configured.</summary>
        public string ExecutablePath { get; set; } = string.Empty;

        /// <summary>Path to the render worker script (render_vessel.py).</summary>
        public string RenderScriptPath { get; set; } = "worker/render_vessel.py";

        /// <summary>
        /// Path to the part catalog.json produced by build_catalog.py. Parts are resolved by
        /// name from here, so it must exist for any vessel to render.
        /// </summary>
        public string CatalogPath { get; set; } = string.Empty;

        /// <summary>
        /// Directory containing io_object_mu's standalone mu.py reader. The worker imports it
        /// to read .mu models.
        /// </summary>
        public string MuReaderPath { get; set; } = string.Empty;

        /// <summary>Working directory for per-request scratch files (job json + output PNGs).</summary>
        public string WorkRoot { get; set; } = string.Empty;

        /// <summary>Maximum time to allow a single Blender invocation before aborting.</summary>
        public int TimeoutSeconds { get; set; } = 120;
    }
}

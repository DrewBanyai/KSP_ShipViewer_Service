namespace KspShipViewer.Api.Rendering
{
    /// <summary>Selects how Blender renders are executed.</summary>
    public enum WorkerMode
    {
        /// <summary>A pool of persistent (warm) Blender processes reused across requests.</summary>
        Pool = 0,

        /// <summary>A fresh Blender process is launched (cold) for every request.</summary>
        OneShot = 1,
    }

    /// <summary>Configuration for the Blender-based renderer, bound from the <c>Blender</c> section.</summary>
    public sealed class BlenderOptions
    {
        public const string SectionName = "Blender";

        /// <summary>Absolute path to the Blender executable. When empty, the renderer is treated as not configured.</summary>
        public string ExecutablePath { get; set; } = string.Empty;

        /// <summary>How renders are executed (warm <see cref="WorkerMode.Pool"/> or cold <see cref="WorkerMode.OneShot"/>).</summary>
        public WorkerMode Mode { get; set; } = WorkerMode.Pool;

        /// <summary>Path to the one-shot render worker script, used in <see cref="WorkerMode.OneShot"/>.</summary>
        public string RenderScriptPath { get; set; } = "worker/render_vessel.py";

        /// <summary>Path to the persistent warm-worker script, used in <see cref="WorkerMode.Pool"/>.</summary>
        public string WorkerScriptPath { get; set; } = "worker/worker_server.py";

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

        /// <summary>Maximum time to allow a single render before aborting (per job, both modes).</summary>
        public int TimeoutSeconds { get; set; } = 120;

        /// <summary>
        /// Number of warm workers in the pool. When &lt;= 0 it auto-sizes to
        /// min(processorCount, 2), a safe default for local development.
        /// </summary>
        public int PoolSize { get; set; } = 0;

        /// <summary>
        /// Maximum number of jobs allowed to wait in the queue before new requests are rejected
        /// with backpressure (HTTP 503). Does not count jobs already executing on a worker.
        /// </summary>
        public int MaxQueueLength { get; set; } = 32;

        /// <summary>
        /// Recycle a warm worker after it has processed this many jobs, bounding any slow leak in
        /// the long-lived Blender process. &lt;= 0 disables recycling.
        /// </summary>
        public int MaxJobsPerWorker { get; set; } = 200;

        /// <summary>Maximum time to wait for a warm worker to finish its one-time init (READY).</summary>
        public int StartupTimeoutSeconds { get; set; } = 120;

        /// <summary>
        /// Number of distinct parsed .mu models a warm worker keeps cached (LRU). Reusing parsed
        /// models across parts and jobs avoids repeated disk reads/decodes. &lt;= 0 falls back to the
        /// worker default. Only applies in <see cref="WorkerMode.Pool"/>.
        /// </summary>
        public int MeshCacheSize { get; set; } = 128;

        /// <summary>
        /// Opaque version of the render pipeline, mixed into the cache key. Bump it whenever a code
        /// change alters rendered output so previously cached images are no longer served.
        /// </summary>
        public string RendererVersion { get; set; } = "3";
    }
}

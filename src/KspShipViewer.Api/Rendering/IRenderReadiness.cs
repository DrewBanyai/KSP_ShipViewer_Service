namespace KspShipViewer.Api.Rendering
{
    /// <summary>
    /// Reports whether the renderer can serve traffic, for the <c>/health/ready</c> probe. Liveness
    /// (the process is up) is separate from readiness (Blender is configured and, in pool mode, a warm
    /// worker has finished initializing).
    /// </summary>
    public interface IRenderReadiness
    {
        /// <summary>True when Blender, the catalog, and the worker script are all configured/present.</summary>
        bool IsConfigured { get; }

        /// <summary>True when the renderer is ready to accept a render immediately.</summary>
        bool IsReady { get; }

        /// <summary>Human-readable reason, surfaced in the readiness payload.</summary>
        string Detail { get; }
    }
}

namespace KspShipViewer.Api.Rendering.Caching
{
    /// <summary>
    /// A live, read-only view of the part catalog the worker renders against. Used to validate cached
    /// renders: a cache entry is only trusted while the parts it used still have the same signature and
    /// the parts it could not resolve are still absent.
    /// </summary>
    public interface ICatalogIndex
    {
        /// <summary>True when a catalog file is configured and was loaded; caching is disabled otherwise.</summary>
        bool IsAvailable { get; }

        /// <summary>The catalog's content version (from build_catalog), or empty when unavailable.</summary>
        string Version { get; }

        /// <summary>Whether the catalog currently contains the given part id.</summary>
        bool Contains(string partName);

        /// <summary>
        /// A stable signature of the part's catalog entry (changes whenever its model paths, variants,
        /// rescale, etc. change), or <c>null</c> when the part is absent.
        /// </summary>
        string? SignatureFor(string partName);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace KspShipViewer.Api.Rendering
{
    /// <summary>Thrown when the renderer is requested but not correctly configured (e.g. Blender missing).</summary>
    public sealed class RendererNotConfiguredException : Exception
    {
        public RendererNotConfiguredException(string message) : base(message)
        {
        }
    }

    /// <summary>Thrown when the worker fails for a reason that is not a client error.</summary>
    public sealed class RenderFailedException : Exception
    {
        public RenderFailedException(string message) : base(message)
        {
        }
    }

    /// <summary>Thrown when one or more parts could not be resolved against the baked catalog.</summary>
    public sealed class UnresolvedPartsException : Exception
    {
        public UnresolvedPartsException(IEnumerable<string> partNames)
            : base("One or more parts are not present in the baked asset catalog.")
        {
            PartNames = partNames.Distinct().OrderBy(name => name).ToArray();
        }

        public IReadOnlyList<string> PartNames { get; }
    }
}

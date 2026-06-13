using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KspShipViewer.Core.Rendering;

namespace KspShipViewer.Api.Rendering
{
    /// <summary>Renders a normalized <see cref="RenderJob"/> into one image per requested view.</summary>
    public interface IVesselRenderer
    {
        Task<IReadOnlyList<RenderedView>> RenderAsync(
            RenderJob job,
            RenderOptions options,
            CancellationToken cancellationToken);
    }
}

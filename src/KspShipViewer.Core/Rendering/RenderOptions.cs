using System.Collections.Generic;

namespace KspShipViewer.Core.Rendering
{
    public enum RenderLayout
    {
        /// <summary>A single composite image containing every view (one blob).</summary>
        Sheet,

        /// <summary>One image per view, returned as JSON.</summary>
        Separate,

        /// <summary>Both the composite sheet and the individual views.</summary>
        Both,
    }

    public enum OutputImageFormat
    {
        Png,
        Webp,
    }

    /// <summary>Render request parameters shared by the API and the Blender worker contract.</summary>
    public sealed class RenderOptions
    {
        /// <summary>Named camera views to render (e.g. <c>front</c>, <c>side</c>, <c>top</c>, <c>iso</c>).</summary>
        public IReadOnlyList<string> Views { get; init; } = DefaultViews;

        /// <summary>
        /// When set, overrides <see cref="Views"/> with an evenly spaced turntable of N angles
        /// around the vessel (named <c>angle_000</c>, <c>angle_045</c>, ...).
        /// </summary>
        public int? TurntableAngles { get; init; }

        public int Width { get; init; } = 512;

        public int Height { get; init; } = 512;

        public OutputImageFormat Format { get; init; } = OutputImageFormat.Png;

        public RenderLayout Layout { get; init; } = RenderLayout.Sheet;

        /// <summary><c>transparent</c> or a <c>#RRGGBB</c> hex color.</summary>
        public string Background { get; init; } = "transparent";

        public static readonly IReadOnlyList<string> DefaultViews =
            new[] { "front", "side", "top", "iso" };
    }
}

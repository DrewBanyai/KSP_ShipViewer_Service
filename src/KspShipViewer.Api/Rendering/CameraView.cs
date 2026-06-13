using System;
using System.Collections.Generic;
using System.Globalization;
using KspShipViewer.Core.Rendering;

namespace KspShipViewer.Api.Rendering
{
    /// <summary>A camera placement around the vessel, expressed in spherical degrees.</summary>
    public sealed record CameraView(string Name, double AzimuthDeg, double ElevationDeg);

    /// <summary>Resolves <see cref="RenderOptions"/> into concrete camera placements.</summary>
    public static class CameraViewResolver
    {
        private static readonly IReadOnlyDictionary<string, CameraView> NamedViews =
            new Dictionary<string, CameraView>(StringComparer.OrdinalIgnoreCase)
            {
                ["front"] = new CameraView("front", 0, 0),
                ["back"] = new CameraView("back", 180, 0),
                ["side"] = new CameraView("side", 90, 0),
                ["left"] = new CameraView("left", -90, 0),
                ["right"] = new CameraView("right", 90, 0),
                ["top"] = new CameraView("top", 0, 89),
                ["bottom"] = new CameraView("bottom", 0, -89),
                ["iso"] = new CameraView("iso", 45, 30),
            };

        public static IReadOnlyList<CameraView> Resolve(RenderOptions options)
        {
            if (options.TurntableAngles is int angles && angles > 0)
                return BuildTurntable(angles);

            var views = new List<CameraView>();
            foreach (var name in options.Views)
            {
                if (NamedViews.TryGetValue(name, out var view))
                    views.Add(view);
            }

            return views.Count > 0 ? views : BuildTurntable(4);
        }

        private static IReadOnlyList<CameraView> BuildTurntable(int angles)
        {
            var views = new List<CameraView>(angles);
            for (var i = 0; i < angles; i++)
            {
                var azimuth = i * (360.0 / angles);
                var name = "angle_" + ((int)Math.Round(azimuth)).ToString("D3", CultureInfo.InvariantCulture);
                views.Add(new CameraView(name, azimuth, 20));
            }

            return views;
        }
    }
}

using System;
using System.Linq;
using KspShipViewer.Core.Rendering;
using Microsoft.AspNetCore.Http;

namespace KspShipViewer.Api.Rendering
{
    /// <summary>Builds a <see cref="RenderOptions"/> from request query parameters with safe clamping.</summary>
    public static class RenderOptionsBinder
    {
        private const int MinDimension = 64;
        private const int MaxDimension = 2048;
        private const int MaxTurntableAngles = 36;

        public static RenderOptions FromQuery(IQueryCollection query, bool lod = false)
        {
            return new RenderOptions
            {
                Views = ParseViews(query["views"]),
                TurntableAngles = ParseTurntable(query["angles"]),
                Width = ParseDimension(query["width"], 512),
                Height = ParseDimension(query["height"], 512),
                Format = ParseFormat(query["format"]),
                Layout = ParseLayout(query["layout"]),
                Background = ParseBackground(query["background"]),
                Lod = lod,
            };
        }

        private static string[] ParseViews(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return RenderOptions.DefaultViews.ToArray();

            var views = value
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToArray();

            return views.Length > 0 ? views : RenderOptions.DefaultViews.ToArray();
        }

        private static int? ParseTurntable(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || !int.TryParse(value, out var angles))
                return null;

            return Math.Clamp(angles, 1, MaxTurntableAngles);
        }

        private static int ParseDimension(string? value, int fallback)
        {
            if (string.IsNullOrWhiteSpace(value) || !int.TryParse(value, out var dimension))
                return fallback;

            return Math.Clamp(dimension, MinDimension, MaxDimension);
        }

        private static OutputImageFormat ParseFormat(string? value) =>
            string.Equals(value, "webp", StringComparison.OrdinalIgnoreCase)
                ? OutputImageFormat.Webp
                : OutputImageFormat.Png;

        private static RenderLayout ParseLayout(string? value) => value?.ToLowerInvariant() switch
        {
            "separate" => RenderLayout.Separate,
            "both" => RenderLayout.Both,
            _ => RenderLayout.Sheet,
        };

        private static string ParseBackground(string? value) =>
            string.IsNullOrWhiteSpace(value) ? "transparent" : value.Trim();
    }
}

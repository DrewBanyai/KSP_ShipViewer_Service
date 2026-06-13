using System;
using System.Collections.Generic;
using System.IO;
using KspShipViewer.Api.Rendering;
using KspShipViewer.Core.Rendering;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;

namespace KspShipViewer.Api.Imaging
{
    /// <summary>Composes individual rendered views into a single grid (contact sheet) image.</summary>
    public static class ContactSheetComposer
    {
        public static byte[] Compose(IReadOnlyList<RenderedView> views, OutputImageFormat format)
        {
            if (views is null || views.Count == 0)
                throw new ArgumentException("At least one view is required to compose a sheet.", nameof(views));

            var tiles = new List<Image<Rgba32>>(views.Count);
            try
            {
                foreach (var view in views)
                    tiles.Add(Image.Load<Rgba32>(view.Image));

                var columns = (int)Math.Ceiling(Math.Sqrt(tiles.Count));
                var rows = (int)Math.Ceiling(tiles.Count / (double)columns);
                var tileWidth = MaxWidth(tiles);
                var tileHeight = MaxHeight(tiles);

                using var sheet = new Image<Rgba32>(tileWidth * columns, tileHeight * rows);
                for (var i = 0; i < tiles.Count; i++)
                {
                    var tile = tiles[i];
                    var column = i % columns;
                    var row = i / columns;
                    var x = column * tileWidth + (tileWidth - tile.Width) / 2;
                    var y = row * tileHeight + (tileHeight - tile.Height) / 2;
                    sheet.Mutate(ctx => ctx.DrawImage(tile, new Point(x, y), 1f));
                }

                return Encode(sheet, format);
            }
            finally
            {
                foreach (var tile in tiles)
                    tile.Dispose();
            }
        }

        private static int MaxWidth(IReadOnlyList<Image<Rgba32>> images)
        {
            var max = 1;
            foreach (var image in images)
                max = Math.Max(max, image.Width);
            return max;
        }

        private static int MaxHeight(IReadOnlyList<Image<Rgba32>> images)
        {
            var max = 1;
            foreach (var image in images)
                max = Math.Max(max, image.Height);
            return max;
        }

        private static byte[] Encode(Image<Rgba32> image, OutputImageFormat format)
        {
            using var stream = new MemoryStream();
            if (format == OutputImageFormat.Webp)
                image.Save(stream, new WebpEncoder());
            else
                image.Save(stream, new PngEncoder());

            return stream.ToArray();
        }
    }
}

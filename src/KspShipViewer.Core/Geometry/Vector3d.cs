using System;
using System.Globalization;

namespace KspShipViewer.Core.Geometry
{
    /// <summary>Immutable double-precision 3-vector in KSP/Unity (left-handed, Y-up) space.</summary>
    public readonly struct Vector3d
    {
        public Vector3d(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double X { get; }
        public double Y { get; }
        public double Z { get; }

        public static Vector3d One => new(1, 1, 1);

        /// <summary>Parses a KSP comma-separated triple such as <c>"0,0.221,0"</c>.</summary>
        public static Vector3d Parse(string text)
        {
            if (!TryParse(text, out var value))
                throw new FormatException($"'{text}' is not a valid Vector3.");

            return value;
        }

        public static bool TryParse(string? text, out Vector3d value)
        {
            value = default;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            var parts = text.Split(',');
            if (parts.Length != 3)
                return false;

            if (TryParseComponent(parts[0], out var x) &&
                TryParseComponent(parts[1], out var y) &&
                TryParseComponent(parts[2], out var z))
            {
                value = new Vector3d(x, y, z);
                return true;
            }

            return false;
        }

        private static bool TryParseComponent(string text, out double value) =>
            double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        public override string ToString() =>
            string.Format(CultureInfo.InvariantCulture, "{0},{1},{2}", X, Y, Z);
    }
}

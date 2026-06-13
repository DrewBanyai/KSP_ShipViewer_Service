using System;
using System.Globalization;

namespace KspShipViewer.Core.Geometry
{
    /// <summary>Immutable double-precision quaternion in KSP/Unity (left-handed, Y-up) space.</summary>
    public readonly struct QuaternionD
    {
        public QuaternionD(double x, double y, double z, double w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }

        public double X { get; }
        public double Y { get; }
        public double Z { get; }
        public double W { get; }

        public static QuaternionD Identity => new(0, 0, 0, 1);

        /// <summary>Parses a KSP comma-separated quaternion such as <c>"0,0,0,1"</c>.</summary>
        public static QuaternionD Parse(string text)
        {
            if (!TryParse(text, out var value))
                throw new FormatException($"'{text}' is not a valid Quaternion.");

            return value;
        }

        public static bool TryParse(string? text, out QuaternionD value)
        {
            value = default;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            var parts = text.Split(',');
            if (parts.Length != 4)
                return false;

            if (TryParseComponent(parts[0], out var x) &&
                TryParseComponent(parts[1], out var y) &&
                TryParseComponent(parts[2], out var z) &&
                TryParseComponent(parts[3], out var w))
            {
                value = new QuaternionD(x, y, z, w);
                return true;
            }

            return false;
        }

        private static bool TryParseComponent(string text, out double value) =>
            double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        public override string ToString() =>
            string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3}", X, Y, Z, W);
    }
}

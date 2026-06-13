using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace KspShipViewer.Api.Rendering.Caching
{
    /// <summary>
    /// Reads the catalog.json the worker uses (the same <c>Blender:CatalogPath</c>) and exposes per-part
    /// signatures. Reloads lazily when the file changes so cache validation always reflects the catalog
    /// the next render would use. Tolerates both the wrapped ({version, parts}) and legacy flat shapes.
    /// </summary>
    public sealed class CatalogIndex : ICatalogIndex
    {
        private readonly string _path;
        private readonly object _gate = new();
        private Snapshot _snapshot = Snapshot.Empty;
        private DateTime _loadedStamp;

        public CatalogIndex(IOptions<BlenderOptions> options)
        {
            _path = options.Value.CatalogPath ?? string.Empty;
        }

        public bool IsAvailable => Current().IsLoaded;

        public string Version => Current().Version;

        public bool Contains(string partName) => Current().Signatures.ContainsKey(partName);

        public string? SignatureFor(string partName) =>
            Current().Signatures.TryGetValue(partName, out var signature) ? signature : null;

        private Snapshot Current()
        {
            lock (_gate)
            {
                if (string.IsNullOrWhiteSpace(_path) || !File.Exists(_path))
                {
                    _snapshot = Snapshot.Empty;
                    return _snapshot;
                }

                var stamp = File.GetLastWriteTimeUtc(_path);
                if (_snapshot.IsLoaded && stamp == _loadedStamp)
                    return _snapshot;

                try
                {
                    _snapshot = Load(_path);
                    _loadedStamp = stamp;
                }
                catch
                {
                    // A malformed/partly-written catalog disables caching rather than corrupting it.
                    _snapshot = Snapshot.Empty;
                }

                return _snapshot;
            }
        }

        private static Snapshot Load(string path)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;

            var version = string.Empty;
            JsonElement parts = root;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("parts", out var wrapped) &&
                wrapped.ValueKind == JsonValueKind.Object)
            {
                parts = wrapped;
                if (root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String)
                    version = v.GetString() ?? string.Empty;
            }

            if (parts.ValueKind != JsonValueKind.Object)
                return Snapshot.Empty;

            var signatures = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in parts.EnumerateObject())
                signatures[entry.Name] = Hash(entry.Value.GetRawText());

            return new Snapshot(true, version, signatures);
        }

        private static string Hash(string content)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(content));
            return Convert.ToHexString(bytes);
        }

        private sealed record Snapshot(bool IsLoaded, string Version, Dictionary<string, string> Signatures)
        {
            public static readonly Snapshot Empty =
                new(false, string.Empty, new Dictionary<string, string>(StringComparer.Ordinal));
        }
    }
}

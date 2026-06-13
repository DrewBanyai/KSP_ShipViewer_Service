using System.Collections.Generic;
using System.Linq;

namespace KspShipViewer.Core.Config
{
    /// <summary>
    /// A minimal, dependency-free representation of a KSP/LMP ConfigNode tree.
    /// Mirrors the shape of stock KSP's ConfigNode (ordered values + child nodes,
    /// duplicate keys and duplicate node names allowed) without taking a dependency
    /// on the proprietary Assembly-CSharp.dll types.
    /// </summary>
    public sealed class ConfigNode
    {
        public ConfigNode(string name)
        {
            Name = name;
        }

        public string Name { get; }

        /// <summary>Ordered key/value pairs. Duplicate keys are preserved (e.g. <c>attN</c>, <c>sym</c>).</summary>
        public List<KeyValuePair<string, string>> Values { get; } = new();

        /// <summary>Ordered child nodes. Duplicate node names are preserved (e.g. <c>PART</c>).</summary>
        public List<ConfigNode> Nodes { get; } = new();

        /// <summary>Returns the first value for <paramref name="key"/>, or <c>null</c> when absent.</summary>
        public string? GetValue(string key)
        {
            foreach (var pair in Values)
            {
                if (pair.Key == key)
                    return pair.Value;
            }

            return null;
        }

        /// <summary>Returns every value declared for <paramref name="key"/> in document order.</summary>
        public IEnumerable<string> GetValues(string key) =>
            Values.Where(pair => pair.Key == key).Select(pair => pair.Value);

        /// <summary>Returns the first child node named <paramref name="name"/>, or <c>null</c>.</summary>
        public ConfigNode? GetNode(string name)
        {
            foreach (var node in Nodes)
            {
                if (node.Name == name)
                    return node;
            }

            return null;
        }

        /// <summary>Returns every child node named <paramref name="name"/> in document order.</summary>
        public IEnumerable<ConfigNode> GetNodes(string name) =>
            Nodes.Where(node => node.Name == name);
    }
}

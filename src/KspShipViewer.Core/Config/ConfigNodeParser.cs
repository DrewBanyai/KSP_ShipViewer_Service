using System;
using System.Collections.Generic;
using System.IO;

namespace KspShipViewer.Core.Config
{
    /// <summary>
    /// Parses the textual KSP/LMP ConfigNode format used by vessel files.
    /// The format is line oriented:
    /// <list type="bullet">
    /// <item><description><c>key = value</c> declares a value on the current node.</description></item>
    /// <item><description>A bare token (e.g. <c>PART</c>) names the next child node.</description></item>
    /// <item><description><c>{</c> opens the most recently named child node.</description></item>
    /// <item><description><c>}</c> closes the current node.</description></item>
    /// </list>
    /// The document root is synthetic so that top-level values (<c>pid</c>, <c>name</c>, ...)
    /// and top-level nodes (<c>ORBIT</c>, <c>PART</c>, ...) can coexist.
    /// </summary>
    public static class ConfigNodeParser
    {
        public static ConfigNode Parse(string text)
        {
            if (text is null)
                throw new ArgumentNullException(nameof(text));

            using var reader = new StringReader(text);
            return Parse(reader);
        }

        public static ConfigNode Parse(TextReader reader)
        {
            if (reader is null)
                throw new ArgumentNullException(nameof(reader));

            var root = new ConfigNode("root");
            var stack = new Stack<ConfigNode>();
            stack.Push(root);

            string? pendingNodeName = null;

            string? rawLine;
            var lineNumber = 0;
            while ((rawLine = reader.ReadLine()) != null)
            {
                lineNumber++;
                var line = StripComment(rawLine).Trim();
                if (line.Length == 0)
                    continue;

                // Inline open brace, e.g. "MODULE {" — split the name from the brace.
                if (line.Length > 1 && line.EndsWith("{", StringComparison.Ordinal))
                {
                    pendingNodeName = line.Substring(0, line.Length - 1).Trim();
                    line = "{";
                }

                if (line == "{")
                {
                    var name = pendingNodeName ?? string.Empty;
                    pendingNodeName = null;
                    var node = new ConfigNode(name);
                    stack.Peek().Nodes.Add(node);
                    stack.Push(node);
                    continue;
                }

                if (line == "}")
                {
                    // The root must never be popped; ignore stray closers defensively.
                    if (stack.Count > 1)
                        stack.Pop();
                    continue;
                }

                var equalsIndex = line.IndexOf('=');
                if (equalsIndex >= 0)
                {
                    var key = line.Substring(0, equalsIndex).Trim();
                    var value = line.Substring(equalsIndex + 1).Trim();
                    stack.Peek().Values.Add(new KeyValuePair<string, string>(key, value));
                    continue;
                }

                // Otherwise the line names the child node that the next '{' will open.
                pendingNodeName = line;
            }

            return root;
        }

        private static string StripComment(string line)
        {
            // KSP ConfigNodes use "//" for line comments. Values do not contain "//".
            var index = line.IndexOf("//", StringComparison.Ordinal);
            return index >= 0 ? line.Substring(0, index) : line;
        }
    }
}

using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace SkillCenter;

// Only explicit MCP declarations count. A tool name in a tutorial or a package
// description is neither a dependency nor evidence of who owns the skill.
internal static class McpDependencies
{
    // Display hints only, never promote an optional server to dependencies.
    internal static string[] Optional(string compatibility)
    {
        if (compatibility.Length is 0 or > 4096) return [];
        const string sentence = @"(?:\A\s*|(?<=[.!?])\s+)Optional ([A-Za-z0-9][A-Za-z0-9._-]{0,127})( MCP)? server(?: for live sessions)?\.(?=\s|\z)";
        return Regex.Matches(compatibility, sentence, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            .Where(m => m.Groups[2].Success ||
                m.Groups[1].Value.Split('-', '_', '.').Contains("mcp", StringComparer.OrdinalIgnoreCase))
            .Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).Take(64).Order(StringComparer.Ordinal).ToArray();
    }

    internal static string[] Read(string header, string? agentMetadata)
    {
        var servers = new HashSet<string>(StringComparer.Ordinal);
        if (agentMetadata != null) ReadDocument(agentMetadata);
        if (header.Contains("mcp", StringComparison.OrdinalIgnoreCase))
        {
            var lines = header.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
            int end = Array.FindIndex(lines, 1, l => l.TrimEnd() == "---");
            if (end > 1 && lines[0].TrimEnd() == "---") ReadDocument(string.Join('\n', lines[1..end]));
        }
        return servers.Order(StringComparer.Ordinal).ToArray();

        void ReadDocument(string text)
        {
            List<string> found = [];
            try
            {
                var parser = new Parser(new StringReader(text.TrimStart('\uFEFF')));
                parser.Consume<StreamStart>();
                parser.Consume<DocumentStart>();
                Map((name, value) =>
                {
                    if (name == "dependencies" && value.Accept<MappingStart>(out _))
                        Map((field, sub) =>
                        {
                            if (field == "tools" && sub.TryConsume<SequenceStart>(out _))
                            {
                                while (!sub.TryConsume<SequenceEnd>(out _))
                                {
                                    string? type = null, server = null;
                                    Map((key, item) =>
                                    {
                                        if (key == "type") type = item.Consume<Scalar>().Value;
                                        else if (key == "value") server = item.Consume<Scalar>().Value;
                                        else item.SkipThisAndNestedEvents();
                                    });
                                    if (type == "mcp" && server != null) Add(server);
                                }
                            }
                            else sub.SkipThisAndNestedEvents();
                        });
                    else if (name is "allowed-tools" or "mcp_servers")
                    {
                        if (value.TryConsume<SequenceStart>(out _))
                            while (!value.TryConsume<SequenceEnd>(out _)) Field(value.Consume<Scalar>().Value);
                        else Field(value.Consume<Scalar>().Value);
                        void Field(string field)
                        {
                            foreach (string token in field.Split([',', ' ', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries))
                            {
                                if (name == "mcp_servers") Add(token);
                                else if (token.Split("__", 3) is ["mcp", var server, { Length: > 0 }]) Add(server);
                            }
                        }
                    }
                    else value.SkipThisAndNestedEvents();
                });
                parser.Consume<DocumentEnd>();
                parser.Consume<StreamEnd>();
                servers.UnionWith(found);

                void Map(Action<string, IParser> read)
                {
                    parser.Consume<MappingStart>();
                    while (!parser.TryConsume<MappingEnd>(out _)) read(parser.Consume<Scalar>().Value, parser);
                }

                void Add(string name)
                {
                    if (found.Count < 64 && Regex.IsMatch(name, @"\A[A-Za-z0-9._-]{1,128}\z")) found.Add(name);
                }
            }
            catch (Exception e) when (e is YamlException or InvalidOperationException or ArgumentException)
            {
                // Optional metadata must not change the result of reading the skill itself.
            }
        }
    }
}

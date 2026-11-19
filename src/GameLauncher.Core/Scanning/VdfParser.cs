using System.Text;

namespace GameLauncher.Core.Scanning;

internal sealed class VdfNode
{
    public string? Value { get; set; }
    public Dictionary<string, VdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    public VdfNode? Child(string name) => Children.TryGetValue(name, out var node) ? node : null;

    public string? Get(string name) => Child(name)?.Value;
}

internal static class VdfParser
{
    public static VdfNode Parse(string text)
    {
        if (text.Length > 0 && text[0] == '\uFEFF')
            text = text[1..];

        var reader = new VdfReader(text);
        var root = new VdfNode();
        ParsePairs(reader, root, stopOnClose: false);
        return root;
    }

    private static void ParsePairs(VdfReader reader, VdfNode parent, bool stopOnClose)
    {
        while (true)
        {
            if (reader.End)
                return;

            if (stopOnClose && reader.Peek('}'))
            {
                reader.Consume('}');
                return;
            }

            if (!reader.TryReadString(out var key))
                return;

            if (reader.Peek('{'))
            {
                reader.Consume('{');
                var child = new VdfNode();
                ParsePairs(reader, child, stopOnClose: true);
                parent.Children[key] = child;
            }
            else if (reader.TryReadString(out var value))
            {
                parent.Children[key] = new VdfNode { Value = value };
            }
            else
            {
                return;
            }
        }
    }

    private sealed class VdfReader(string text)
    {
        private int _index;

        public bool End
        {
            get
            {
                Skip();
                return _index >= text.Length;
            }
        }

        public bool Peek(char expected)
        {
            Skip();
            return _index < text.Length && text[_index] == expected;
        }

        public bool Consume(char expected)
        {
            if (!Peek(expected))
                return false;
            _index++;
            return true;
        }

        public bool TryReadString(out string value)
        {
            Skip();
            if (_index >= text.Length || text[_index] != '"')
            {
                value = "";
                return false;
            }

            _index++;
            var builder = new StringBuilder();
            while (_index < text.Length)
            {
                var current = text[_index++];
                if (current == '\\' && _index < text.Length)
                {
                    var escaped = text[_index++];
                    builder.Append(escaped switch
                    {
                        'n' => '\n',
                        't' => '\t',
                        'r' => '\r',
                        _ => escaped,
                    });
                    continue;
                }

                if (current == '"')
                {
                    value = builder.ToString();
                    return true;
                }

                builder.Append(current);
            }

            value = builder.ToString();
            return true;
        }

        private void Skip()
        {
            while (_index < text.Length)
            {
                var current = text[_index];
                if (char.IsWhiteSpace(current))
                {
                    _index++;
                    continue;
                }

                if (current == '/' && _index + 1 < text.Length && text[_index + 1] == '/')
                {
                    while (_index < text.Length && text[_index] != '\n')
                        _index++;
                    continue;
                }

                return;
            }
        }
    }
}

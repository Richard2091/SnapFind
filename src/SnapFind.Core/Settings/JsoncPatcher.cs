using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SnapFind.Core.Settings;

/// <summary>
/// Comment-preserving JSONC patcher: locates a property by path with <see cref="Utf8JsonReader"/> byte offsets and
/// splices only that value (or inserts the missing member at the end of its parent object). Every other byte of the
/// file — comments, blank lines, indentation, trailing commas — is left untouched.
/// </summary>
public static class JsoncPatcher
{
    public static readonly JsonReaderOptions ReaderOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions ScalarOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed class Frame
    {
        public required int Matched { get; init; } // path segments matched to reach this object
        public required int OpenIndex { get; init; }
        public int MemberCount { get; set; }
        public int LastValueEnd { get; set; } = -1;
    }

    public static string SetValue(string text, IReadOnlyList<string> path, JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(path);
        if (path.Count == 0)
        {
            throw new ArgumentException("Path must not be empty.", nameof(path));
        }

        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(bytes, ReaderOptions);
        var stack = new Stack<Frame>();

        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new InvalidDataException("JSONC root must be an object.");
        }

        stack.Push(new Frame { Matched = 0, OpenIndex = (int)reader.TokenStartIndex });

        while (reader.Read())
        {
            Frame frame = stack.Peek();
            switch (reader.TokenType)
            {
                case JsonTokenType.PropertyName:
                {
                    bool onPath = frame.Matched < path.Count && reader.ValueTextEquals(path[frame.Matched]);
                    if (!reader.Read())
                    {
                        throw new InvalidDataException("Unexpected end of JSONC.");
                    }

                    int valueStart = (int)reader.TokenStartIndex;
                    if (onPath && frame.Matched == path.Count - 1)
                    {
                        int valueEnd = SkipValue(ref reader, bytes);
                        string indent = LineIndent(bytes, valueStart);
                        return Splice(bytes, valueStart, valueEnd, FormatValue(value, indent, newline, compact: false));
                    }

                    if (onPath && reader.TokenType == JsonTokenType.StartObject)
                    {
                        frame.MemberCount++;
                        stack.Push(new Frame { Matched = frame.Matched + 1, OpenIndex = valueStart });
                        continue;
                    }

                    if (onPath)
                    {
                        // An intermediate path segment holds a non-object: replace it with the nested object.
                        int blockedEnd = SkipValue(ref reader, bytes);
                        string indent = LineIndent(bytes, valueStart);
                        JsonNode nested = BuildNested(path, frame.Matched + 1, value);
                        return Splice(bytes, valueStart, blockedEnd, FormatValue(nested, indent, newline, compact: false));
                    }

                    frame.MemberCount++;
                    frame.LastValueEnd = SkipValue(ref reader, bytes);
                    break;
                }

                case JsonTokenType.EndObject:
                    // Only on-path objects are ever entered (everything else is skipped), so reaching a
                    // closing brace means the next path segment is missing here: insert it.
                    stack.Pop();
                    return InsertMember(bytes, frame, (int)reader.TokenStartIndex, path, value, newline);
            }
        }

        throw new InvalidDataException("Unterminated JSONC object.");
    }

    /// <summary>Consumes the value the reader is positioned on and returns the exclusive end offset.</summary>
    private static int SkipValue(ref Utf8JsonReader reader, byte[] bytes)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
            case JsonTokenType.StartArray:
                reader.Skip();
                return (int)reader.TokenStartIndex + 1;

            case JsonTokenType.String:
            {
                // ValueSpan holds the raw (still escaped) bytes between the quotes.
                int end = (int)reader.TokenStartIndex + reader.ValueSpan.Length + 2;
                return Math.Min(end, bytes.Length);
            }

            default:
                return (int)reader.TokenStartIndex + reader.ValueSpan.Length;
        }
    }

    private static string InsertMember(
        byte[] bytes,
        Frame frame,
        int closeIndex,
        IReadOnlyList<string> path,
        JsonNode? value,
        string newline)
    {
        string name = path[frame.Matched];
        JsonNode? memberValue = frame.Matched == path.Count - 1 ? value : BuildNested(path, frame.Matched + 1, value);
        string quotedName = JsonSerializer.Serialize(name, ScalarOptions);

        int closeLineStart = LineStart(bytes, closeIndex);
        bool closeOnOwnLine = IsWhitespaceOnly(bytes, closeLineStart, closeIndex) && closeLineStart > frame.OpenIndex;

        bool hasMembers = frame.MemberCount > 0 && frame.LastValueEnd >= 0;
        bool hasTrailingComma = hasMembers && HasCommaOutsideComments(bytes, frame.LastValueEnd, closeIndex);

        var edits = new List<(int Offset, string Text)>();
        if (closeOnOwnLine)
        {
            string closeIndent = LineIndent(bytes, closeIndex);
            string memberIndent = closeIndent + (closeIndent.Contains('\t', StringComparison.Ordinal) ? "\t" : "  ");
            string member = $"{memberIndent}{quotedName}: {FormatValue(memberValue, memberIndent, newline, compact: false)}{(hasTrailingComma ? "," : string.Empty)}{newline}";
            edits.Add((closeLineStart, member));
            if (hasMembers && !hasTrailingComma)
            {
                edits.Add((frame.LastValueEnd, ","));
            }
        }
        else
        {
            string member = $"{quotedName}: {FormatValue(memberValue, string.Empty, newline, compact: true)}";
            if (!hasMembers)
            {
                edits.Add((closeIndex, $" {member} "));
            }
            else if (hasTrailingComma)
            {
                bool spaceBefore = closeIndex > 0 && bytes[closeIndex - 1] == (byte)' ';
                edits.Add((closeIndex, spaceBefore ? member + " " : " " + member + " "));
            }
            else
            {
                edits.Add((frame.LastValueEnd, ", " + member));
            }
        }

        // Apply from the end so earlier offsets stay valid.
        edits.Sort(static (a, b) => b.Offset.CompareTo(a.Offset));
        byte[] current = bytes;
        foreach ((int offset, string insert) in edits)
        {
            current = SpliceBytes(current, offset, offset, insert);
        }

        return Encoding.UTF8.GetString(current);
    }

    private static JsonNode BuildNested(IReadOnlyList<string> path, int fromIndex, JsonNode? leaf)
    {
        JsonNode? node = leaf?.DeepClone();
        for (int i = path.Count - 1; i >= fromIndex; i--)
        {
            node = new JsonObject { [path[i]] = node };
        }

        return node!;
    }

    /// <summary>
    /// Arrays with 2+ items and non-empty objects are written one entry per line, indented one level deeper
    /// than <paramref name="indent"/>; scalars and short arrays stay inline.
    /// </summary>
    public static string FormatValue(JsonNode? node, string indent, string newline, bool compact)
    {
        string inner = indent + (indent.Contains('\t', StringComparison.Ordinal) ? "\t" : "  ");
        switch (node)
        {
            case JsonArray array when compact || array.Count < 2:
                return "[" + string.Join(", ", array.Select(x => FormatValue(x, indent, newline, compact: true))) + "]";

            case JsonArray array:
                return "[" + newline
                    + string.Join("," + newline, array.Select(x => inner + FormatValue(x, inner, newline, compact: false)))
                    + newline + indent + "]";

            case JsonObject obj when obj.Count == 0:
                return "{}";

            case JsonObject obj when compact:
                return "{ " + string.Join(", ", obj.Select(kv =>
                    $"{JsonSerializer.Serialize(kv.Key, ScalarOptions)}: {FormatValue(kv.Value, indent, newline, compact: true)}")) + " }";

            case JsonObject obj:
                return "{" + newline
                    + string.Join("," + newline, obj.Select(kv =>
                        $"{inner}{JsonSerializer.Serialize(kv.Key, ScalarOptions)}: {FormatValue(kv.Value, inner, newline, compact: false)}"))
                    + newline + indent + "}";

            case null:
                return "null";

            default:
                return node.ToJsonString(ScalarOptions);
        }
    }

    private static string Splice(byte[] bytes, int start, int end, string replacement)
        => Encoding.UTF8.GetString(SpliceBytes(bytes, start, end, replacement));

    private static byte[] SpliceBytes(byte[] bytes, int start, int end, string replacement)
    {
        byte[] insert = Encoding.UTF8.GetBytes(replacement);
        byte[] result = new byte[bytes.Length - (end - start) + insert.Length];
        Buffer.BlockCopy(bytes, 0, result, 0, start);
        Buffer.BlockCopy(insert, 0, result, start, insert.Length);
        Buffer.BlockCopy(bytes, end, result, start + insert.Length, bytes.Length - end);
        return result;
    }

    private static int LineStart(byte[] bytes, int index)
    {
        int i = index;
        while (i > 0 && bytes[i - 1] != (byte)'\n')
        {
            i--;
        }

        return i;
    }

    private static string LineIndent(byte[] bytes, int index)
    {
        int start = LineStart(bytes, index);
        int i = start;
        while (i < bytes.Length && (bytes[i] == (byte)' ' || bytes[i] == (byte)'\t'))
        {
            i++;
        }

        return Encoding.ASCII.GetString(bytes, start, i - start);
    }

    private static bool IsWhitespaceOnly(byte[] bytes, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            if (bytes[i] is not ((byte)' ' or (byte)'\t' or (byte)'\r'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Scans the gap between the last member and the closing brace for a trailing comma, skipping comments.</summary>
    private static bool HasCommaOutsideComments(byte[] bytes, int start, int end)
    {
        int i = start;
        while (i < end)
        {
            byte b = bytes[i];
            if (b == (byte)',')
            {
                return true;
            }

            if (b == (byte)'/' && i + 1 < end && bytes[i + 1] == (byte)'/')
            {
                while (i < end && bytes[i] != (byte)'\n') i++;
                continue;
            }

            if (b == (byte)'/' && i + 1 < end && bytes[i + 1] == (byte)'*')
            {
                i += 2;
                while (i + 1 < end && !(bytes[i] == (byte)'*' && bytes[i + 1] == (byte)'/')) i++;
                i += 2;
                continue;
            }

            i++;
        }

        return false;
    }
}

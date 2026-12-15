using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace OmniToolbox.Data;

internal sealed class GameDataCSV(string[] header, IReadOnlyList<GameDataCSV.Row> rows)
{
    internal string[] Header { get; } = header;
    internal IReadOnlyList<Row> Rows { get; } = rows;

    internal static string[] ReadHeader(string content)
    {
        var records = ReadRecords(content, CancellationToken.None, allowComments: true, trimFields: true, maxRecords: 1);
        if (records.Count == 0)
            throw new InvalidDataException("Empty game data CSV.");
        return records[0];
    }

    internal static GameDataCSV Parse(string content, CancellationToken cancellationToken) =>
        Parse(content, cancellationToken, allowComments: true, trimFields: true);

    internal static GameDataCSV Parse
    (
        string            content,
        CancellationToken cancellationToken,
        bool              allowComments,
        bool              trimFields
    )
    {
        if (!TryParse(content, cancellationToken, allowComments, trimFields, out var table))
            throw new InvalidDataException("Empty game data CSV.");
        return table!;
    }

    internal static bool TryParse
    (
        string            content,
        CancellationToken cancellationToken,
        bool              allowComments,
        bool              trimFields,
        out GameDataCSV?  table
    )
    {
        var records = ReadRecords(content, cancellationToken, allowComments, trimFields, maxRecords: int.MaxValue);
        if (records.Count == 0)
        {
            table = null;
            return false;
        }
        var header = records[0];
        var indexes = new Dictionary<string, int>(header.Length, StringComparer.Ordinal);
        for (var index = 0; index < header.Length; index++)
            if (!indexes.TryAdd(header[index], index))
                throw new InvalidDataException("Duplicate game data CSV column.");
        var rows = new List<Row>(Math.Max(0, records.Count - 1));
        for (var index = 1; index < records.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var record = records[index];
            if (record.Length != header.Length)
                throw new InvalidDataException("Inconsistent game data CSV column count.");
            rows.Add(new(indexes, record));
        }
        table = new(header, rows.AsReadOnly());
        return true;
    }

    internal static void WriteRow(TextWriter writer, ReadOnlySpan<string?> fields, string? newLine = null)
    {
        for (var index = 0; index < fields.Length; index++)
        {
            if (index > 0)
                writer.Write(',');
            WriteField(writer, fields[index]);
        }
        writer.Write(newLine ?? writer.NewLine);
    }

    internal static string FormatField(object? value) => value switch
    {
        null => string.Empty,
        string text => text,
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };

    private static void WriteField(TextWriter writer, string? value)
    {
        if (string.IsNullOrEmpty(value))
            return;
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0)
        {
            writer.Write(value);
            return;
        }
        writer.Write('"');
        foreach (var ch in value)
        {
            if (ch == '"')
                writer.Write("\"\"");
            else
                writer.Write(ch);
        }
        writer.Write('"');
    }

    private static List<string[]> ReadRecords
    (
        string            content,
        CancellationToken cancellationToken,
        bool              allowComments,
        bool              trimFields,
        int               maxRecords
    )
    {
        var result = new List<string[]>();
        if (string.IsNullOrEmpty(content))
            return result;

        var pos = content[0] == '\uFEFF' ? 1 : 0;
        var length = content.Length;
        var field = new StringBuilder();
        var record = new List<string>();

        while (pos < length && result.Count < maxRecords)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Skip blank lines and optional '#' comment lines at record start.
            if (content[pos] is '\r' or '\n')
            {
                pos = ConsumeLineEnding(content, pos);
                continue;
            }
            if (allowComments && content[pos] == '#')
            {
                while (pos < length && content[pos] is not ('\r' or '\n'))
                    pos++;
                pos = ConsumeLineEnding(content, pos);
                continue;
            }
            if (IsBlankLine(content, pos, out var afterBlank))
            {
                pos = afterBlank;
                continue;
            }

            record.Clear();
            while (true)
            {
                field.Clear();
                if (trimFields)
                {
                    while (pos < length && content[pos] is ' ' or '\t')
                        pos++;
                }

                if (pos < length && content[pos] == '"')
                {
                    pos++;
                    var closed = false;
                    while (pos < length)
                    {
                        var ch = content[pos++];
                        if (ch == '"')
                        {
                            if (pos < length && content[pos] == '"')
                            {
                                field.Append('"');
                                pos++;
                            }
                            else
                            {
                                closed = true;
                                break;
                            }
                        }
                        else
                        {
                            field.Append(ch);
                        }
                    }
                    if (!closed)
                        throw new InvalidDataException("Unterminated quoted CSV field.");
                    if (trimFields)
                    {
                        while (pos < length && content[pos] is ' ' or '\t')
                            pos++;
                    }
                    var value = trimFields ? field.ToString().Trim() : field.ToString();
                    record.Add(value);
                }
                else
                {
                    var start = pos;
                    while (pos < length && content[pos] is not (',' or '\r' or '\n'))
                        pos++;
                    var span = content.AsSpan(start, pos - start);
                    record.Add(trimFields ? span.Trim().ToString() : span.ToString());
                }

                if (pos < length && content[pos] == ',')
                {
                    pos++;
                    continue;
                }

                if (pos < length)
                {
                    if (content[pos] is '\r' or '\n')
                        pos = ConsumeLineEnding(content, pos);
                    else
                        throw new InvalidDataException("Unexpected character after quoted CSV field.");
                }
                break;
            }

            result.Add(record.ToArray());
        }

        return result;
    }

    private static bool IsBlankLine(string content, int pos, out int nextPos)
    {
        var scan = pos;
        while (scan < content.Length && content[scan] is ' ' or '\t')
            scan++;
        if (scan >= content.Length || content[scan] is '\r' or '\n')
        {
            nextPos = scan < content.Length ? ConsumeLineEnding(content, scan) : scan;
            return true;
        }
        nextPos = pos;
        return false;
    }

    private static int ConsumeLineEnding(string content, int pos)
    {
        if (pos < content.Length && content[pos] == '\r')
        {
            pos++;
            if (pos < content.Length && content[pos] == '\n')
                pos++;
            return pos;
        }
        if (pos < content.Length && content[pos] == '\n')
            pos++;
        return pos;
    }

    internal readonly struct Row(IReadOnlyDictionary<string, int> indexes, string[] values)
    {
        internal string GetField(string name) => values[indexes[name]];
        internal string GetField(int index) => values[index];

        internal T? GetField<T>(string name) => ConvertField<T>(GetField(name), name);

        internal T? GetField<T>(int index) => ConvertField<T>(values[index], index.ToString(CultureInfo.InvariantCulture));

        private static T? ConvertField<T>(string text, string name)
        {
            var nullableType = Nullable.GetUnderlyingType(typeof(T));
            if (nullableType is not null && string.IsNullOrWhiteSpace(text))
                return default;
            var type = nullableType ?? typeof(T);
            try
            {
                return (T)(type.IsEnum
                    ? Enum.Parse(type, text)
                    : Convert.ChangeType(text, type, CultureInfo.InvariantCulture));
            }
            catch (Exception exception) when (exception is FormatException or OverflowException or ArgumentException)
            {
                throw new InvalidDataException($"Invalid game data field: {name}", exception);
            }
        }
    }
}

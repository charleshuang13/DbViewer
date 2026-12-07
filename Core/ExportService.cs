using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DbViewer.Core;

public enum ExportFormat
{
    Csv,
    Json,
    SqlInsert,
    Markdown,
}

/// <summary>Converts result sets into CSV / JSON / INSERT script / Markdown.</summary>
public static class ExportService
{
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    public static string ToCsv(IReadOnlyList<string> headers, IEnumerable<object?[]> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", headers.Select(h => EscapeCsv(h))));
        foreach (var row in rows)
        {
            sb.AppendLine(string.Join(",", row.Select(EscapeCsv)));
        }

        return sb.ToString();
    }

    public static string ToJson(IReadOnlyList<string> headers, IEnumerable<object?[]> rows)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartArray();
            foreach (var row in rows)
            {
                writer.WriteStartObject();
                for (var i = 0; i < headers.Count; i++)
                {
                    writer.WritePropertyName(headers[i]);
                    WriteJsonValue(writer, i < row.Length ? row[i] : null);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static string ToSqlInserts(DbProvider provider, string qualifiedTable, IReadOnlyList<string> headers, IEnumerable<object?[]> rows)
    {
        var sb = new StringBuilder();
        var columns = string.Join(", ", headers.Select(provider.Quote));
        foreach (var row in rows)
        {
            sb.Append("INSERT INTO ").Append(qualifiedTable).Append(" (").Append(columns).Append(") VALUES (");
            sb.Append(string.Join(", ", row.Select(provider.SqlLiteral)));
            sb.AppendLine(");");
        }

        return sb.ToString();
    }

    public static string ToMarkdown(IReadOnlyList<string> headers, IEnumerable<object?[]> rows)
    {
        var sb = new StringBuilder();
        sb.Append("| ").Append(string.Join(" | ", headers.Select(EscapeMarkdown))).AppendLine(" |");
        sb.Append("| ").Append(string.Join(" | ", headers.Select(_ => "---"))).AppendLine(" |");
        foreach (var row in rows)
        {
            sb.Append("| ").Append(string.Join(" | ", row.Select(v => EscapeMarkdown(Format(v))))).AppendLine(" |");
        }

        return sb.ToString();
    }

    public static string ToText(ExportFormat format, DbProvider provider, string qualifiedTable, IReadOnlyList<string> headers, IEnumerable<object?[]> rows) =>
        format switch
        {
            ExportFormat.Csv => ToCsv(headers, rows),
            ExportFormat.Json => ToJson(headers, rows),
            ExportFormat.SqlInsert => ToSqlInserts(provider, qualifiedTable, headers, rows),
            _ => ToMarkdown(headers, rows),
        };

    public static async Task WriteFileAsync(string path, string content, CancellationToken ct = default)
    {
        await File.WriteAllTextAsync(path, content, Utf8WithBom, ct);
    }

    private static string EscapeCsv(object? value)
    {
        var text = Format(value);
        return text.Contains('"') || text.Contains(',') || text.Contains('\n') || text.Contains('\r')
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;
    }

    private static string EscapeMarkdown(string text) =>
        text.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

    private static string Format(object? value) => value switch
    {
        null => string.Empty,
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("yyyy-MM-dd HH:mm:ss.fffffff zzz", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>Streams a large result straight into a CSV file (used by "export whole table").</summary>
    public static async Task<long> ExportCsvFromQueryAsync(
        DbConnection connection,
        string sql,
        string path,
        IProgress<long>? progress = null,
        CancellationToken ct = default)
    {
        using var cmd = SchemaService.CreateCommand(connection, sql);
        cmd.CommandTimeout = 0;
        using var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct);
        await using var writer = new StreamWriter(path, append: false, Utf8WithBom);

        var count = reader.FieldCount;
        var headers = new string[count];
        for (var i = 0; i < count; i++)
        {
            headers[i] = EscapeCsv(reader.GetName(i));
        }

        await writer.WriteLineAsync(string.Join(",", headers));

        long rows = 0;
        var values = new object?[count];
        while (await reader.ReadAsync(ct))
        {
            for (var i = 0; i < count; i++)
            {
                var value = reader.GetValue(i);
                values[i] = value is DBNull ? null : value;
            }

            await writer.WriteLineAsync(string.Join(",", values.Select(EscapeCsv)));
            rows++;
            if (rows % 5000 == 0)
            {
                progress?.Report(rows);
            }
        }

        progress?.Report(rows);
        return rows;
    }

    private static void WriteJsonValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case byte[] bytes:
                writer.WriteBase64StringValue(bytes);
                break;
            case bool b:
                writer.WriteBooleanValue(b);
                break;
            case byte or sbyte or short or ushort or int or uint or long or ulong:
                writer.WriteNumberValue(Convert.ToDecimal(value, CultureInfo.InvariantCulture));
                break;
            case float f:
                writer.WriteNumberValue(f);
                break;
            case double d:
                writer.WriteNumberValue(d);
                break;
            case decimal m:
                writer.WriteNumberValue(m);
                break;
            case DateTime dt:
                writer.WriteStringValue(dt.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture));
                break;
            case DateTimeOffset dto:
                writer.WriteStringValue(dto);
                break;
            default:
                writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }
}

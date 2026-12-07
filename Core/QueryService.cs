using System.Data.Common;
using System.Diagnostics;

namespace DbViewer.Core;

public sealed class QueryResultSet
{
    public List<string> Columns { get; } = new();
    public List<object?[]> Rows { get; } = new();
    public bool Truncated { get; set; }
}

public sealed class QueryExecutionResult
{
    public List<QueryResultSet> ResultSets { get; } = new();
    public int RecordsAffected { get; set; }
    public TimeSpan Elapsed { get; set; }

    public bool HasResultSets => ResultSets.Count > 0;
    public int TotalRows => ResultSets.Sum(r => r.Rows.Count);
}

public static class QueryService
{
    /// <summary>Executes any SQL text, returning every result set (only the first <paramref name="maxRows"/> rows are kept).</summary>
    public static async Task<QueryExecutionResult> ExecuteAsync(
        DbConnection connection,
        string sql,
        int maxRows = 5000,
        CancellationToken ct = default)
    {
        var result = new QueryExecutionResult();
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var cmd = SchemaService.CreateCommand(connection, sql);
            using var reader = await cmd.ExecuteReaderAsync(ct);
            do
            {
                if (reader.FieldCount == 0)
                {
                    continue;
                }

                var set = new QueryResultSet();
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    set.Columns.Add(reader.GetName(i));
                }

                while (set.Rows.Count < maxRows && await reader.ReadAsync(ct))
                {
                    var values = new object?[reader.FieldCount];
                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        var value = reader.GetValue(i);
                        values[i] = value is DBNull ? null : value;
                    }

                    set.Rows.Add(values);
                }

                if (set.Rows.Count >= maxRows)
                {
                    set.Truncated = true;
                }

                result.ResultSets.Add(set);
            }
            while (!result.ResultSets.Any(s => s.Truncated) && await reader.NextResultAsync(ct));

            if (reader.RecordsAffected > 0)
            {
                result.RecordsAffected = reader.RecordsAffected;
            }
        }
        finally
        {
            stopwatch.Stop();
            result.Elapsed = stopwatch.Elapsed;
        }

        return result;
    }

    /// <summary>Runs a single non-query command and returns the number of affected rows.</summary>
    public static async Task<int> ExecuteNonQueryAsync(DbConnection connection, string sql, CancellationToken ct = default)
    {
        using var cmd = SchemaService.CreateCommand(connection, sql);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Runs a prepared command (parameterized DML) and returns the number of affected rows.</summary>
    public static async Task<int> ExecuteCommandAsync(DbCommand cmd, CancellationToken ct = default)
    {
        using (cmd)
        {
            return await cmd.ExecuteNonQueryAsync(ct);
        }
    }
}

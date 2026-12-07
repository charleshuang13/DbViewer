using System.Data.Common;
using System.Text;

namespace DbViewer.Core;

/// <summary>
/// Creates parameterized INSERT / UPDATE / DELETE commands. Updates and deletes always
/// target the table's primary key so a mis-click cannot wipe a whole table.
/// </summary>
public static class DataEditor
{
    public static DbCommand CreateInsertCommand(
        DbConnection connection,
        DbProvider provider,
        TableDetails details,
        IReadOnlyDictionary<string, object?> values)
    {
        var columns = details.Columns
            .Where(c => values.ContainsKey(c.Name))
            .ToList();

        if (columns.Count == 0)
        {
            throw new InvalidOperationException("没有可写入的列。");
        }

        var cmd = connection.CreateCommand();
        var names = string.Join(", ", columns.Select(c => provider.Quote(c.Name)));
        var parameters = string.Join(", ", columns.Select((_, i) => "@v" + i));
        cmd.CommandText = $"INSERT INTO {details.Object.QualifiedName(provider)} ({names}) VALUES ({parameters})";
        for (var i = 0; i < columns.Count; i++)
        {
            AddParameter(cmd, "@v" + i, values[columns[i].Name]);
        }

        return cmd;
    }

    public static DbCommand CreateUpdateCommand(
        DbConnection connection,
        DbProvider provider,
        TableDetails details,
        IReadOnlyDictionary<string, object?> values,
        IReadOnlyDictionary<string, object?> keyValues)
    {
        var pk = details.PrimaryKeyColumns;
        if (pk.Count == 0)
        {
            throw new InvalidOperationException("该表没有主键，无法安全地更新。");
        }

        var settable = details.Columns
            .Where(c => !c.IsPrimaryKey && values.ContainsKey(c.Name))
            .ToList();

        if (settable.Count == 0)
        {
            throw new InvalidOperationException("没有需要更新的列。");
        }

        var sb = new StringBuilder();
        sb.Append("UPDATE ").Append(details.Object.QualifiedName(provider)).Append(" SET ");
        sb.Append(string.Join(", ", settable.Select((c, i) => provider.Quote(c.Name) + " = @v" + i)));
        sb.Append(" WHERE ");
        sb.Append(string.Join(" AND ", pk.Select((c, i) => provider.Quote(c.Name) + " = @k" + i)));

        var cmd = connection.CreateCommand();
        cmd.CommandText = sb.ToString();
        for (var i = 0; i < settable.Count; i++)
        {
            AddParameter(cmd, "@v" + i, values[settable[i].Name]);
        }

        for (var i = 0; i < pk.Count; i++)
        {
            AddParameter(cmd, "@k" + i, keyValues[pk[i].Name]);
        }

        return cmd;
    }

    public static DbCommand CreateDeleteCommand(
        DbConnection connection,
        DbProvider provider,
        TableDetails details,
        IReadOnlyDictionary<string, object?> keyValues)
    {
        var pk = details.PrimaryKeyColumns;
        if (pk.Count == 0)
        {
            throw new InvalidOperationException("该表没有主键，无法安全地删除。");
        }

        var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM " + details.Object.QualifiedName(provider) +
                          " WHERE " + string.Join(" AND ", pk.Select((c, i) => provider.Quote(c.Name) + " = @k" + i));
        for (var i = 0; i < pk.Count; i++)
        {
            AddParameter(cmd, "@k" + i, keyValues[pk[i].Name]);
        }

        return cmd;
    }

    private static void AddParameter(DbCommand cmd, string name, object? value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        cmd.Parameters.Add(p);
    }
}

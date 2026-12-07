using System.Text;

namespace DbViewer.Core;

/// <summary>Generates a readable DDL script from the schema metadata (works for every provider).</summary>
public static class DdlBuilder
{
    public static string Build(DbProvider provider, TableDetails details)
    {
        var sb = new StringBuilder();
        var kind = details.Object.IsView ? "VIEW" : "TABLE";
        sb.Append("CREATE ").Append(kind).Append(' ').Append(details.Object.QualifiedName(provider)).AppendLine(" (");

        var parts = new List<string>();
        foreach (var column in details.Columns.OrderBy(c => c.Ordinal))
        {
            var line = "    " + provider.Quote(column.Name) + " " +
                       (string.IsNullOrWhiteSpace(column.DataType) ? "TEXT" : column.DataType);
            if (!column.IsNullable)
            {
                line += " NOT NULL";
            }

            if (!string.IsNullOrWhiteSpace(column.DefaultValue))
            {
                line += " DEFAULT " + column.DefaultValue;
            }

            parts.Add(line);
        }

        var pk = details.PrimaryKeyColumns;
        if (pk.Count > 0 && !details.Object.IsView)
        {
            parts.Add("    PRIMARY KEY (" + string.Join(", ", pk.Select(c => provider.Quote(c.Name))) + ")");
        }

        sb.AppendLine(string.Join("," + Environment.NewLine, parts));
        sb.AppendLine(");");

        foreach (var index in details.Indexes.Where(i => !i.IsPrimary && i.Columns.Count > 0))
        {
            sb.AppendLine();
            sb.Append("CREATE ").Append(index.IsUnique ? "UNIQUE " : string.Empty).Append("INDEX ")
              .Append(provider.Quote(index.Name)).Append(" ON ").Append(details.Object.QualifiedName(provider))
              .Append(" (").Append(string.Join(", ", index.Columns.Select(provider.Quote))).AppendLine(");");
        }

        foreach (var fk in details.ForeignKeys)
        {
            sb.AppendLine();
            sb.Append("ALTER TABLE ").Append(details.Object.QualifiedName(provider))
              .Append(" ADD CONSTRAINT ").Append(provider.Quote(fk.Name))
              .Append(" FOREIGN KEY (").Append(string.Join(", ", fk.Columns.Select(provider.Quote))).Append(')')
              .Append(" REFERENCES ").Append(provider.Qualify(fk.ReferencedSchema, fk.ReferencedTable))
              .Append(" (").Append(string.Join(", ", fk.ReferencedColumns.Select(provider.Quote))).AppendLine(");");
        }

        return sb.ToString();
    }
}

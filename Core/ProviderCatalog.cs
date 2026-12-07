using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;

namespace DbViewer.Core;

public static class ProviderCatalog
{
    private static readonly DbProvider SqliteProvider = new(
        DbProviderKind.Sqlite,
        "SQLite",
        "Data Source=",
        0,
        cs => new SqliteConnection(cs));

    private static readonly DbProvider SqlServerProvider = new(
        DbProviderKind.SqlServer,
        "SQL Server",
        "Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True",
        1433,
        cs => new SqlConnection(cs));

    private static readonly DbProvider MySqlProvider = new(
        DbProviderKind.MySql,
        "MySQL / MariaDB",
        "Server=localhost;Port=3306;Database=mysql;User ID=root;Password=;",
        3306,
        cs => new MySqlConnection(cs));

    private static readonly DbProvider PostgreSqlProvider = new(
        DbProviderKind.PostgreSql,
        "PostgreSQL",
        "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=",
        5432,
        cs => new NpgsqlConnection(cs));

    public static IReadOnlyList<DbProvider> All { get; } = new[] { SqliteProvider, SqlServerProvider, MySqlProvider, PostgreSqlProvider };

    public static DbProvider Get(DbProviderKind kind) => All.First(p => p.Kind == kind);
}
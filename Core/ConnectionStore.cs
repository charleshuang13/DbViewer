using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbViewer.Core;

public sealed class ConnectionInfo
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public DbProviderKind Provider { get; set; } = DbProviderKind.Sqlite;
    public string ConnectionString { get; set; } = string.Empty;
    public DateTime LastUsedUtc { get; set; }

    [JsonIgnore]
    public DbProvider ProviderInfo => ProviderCatalog.Get(Provider);

    public ConnectionInfo Clone() => new()
    {
        Id = Id,
        Name = Name,
        Provider = Provider,
        ConnectionString = ConnectionString,
        LastUsedUtc = LastUsedUtc,
    };

    public override string ToString() => Name;
}

public sealed class QueryHistoryEntry
{
    public string Sql { get; set; } = string.Empty;
    public string ConnectionName { get; set; } = string.Empty;
    public DateTime ExecutedAtUtc { get; set; }
    public long ElapsedMs { get; set; }
    public bool Success { get; set; }

    public string Display => $"{ExecutedAtUtc.ToLocalTime():MM-dd HH:mm:ss}  {FirstLine(Sql)}";

    public override string ToString() => (Success ? string.Empty : "× ") + Display;

    private static string FirstLine(string sql)
    {
        var line = sql.Replace("\r", " ").Replace("\n", " ").Trim();
        return line.Length <= 90 ? line : line[..90] + "…";
    }
}

public sealed class AppSettings
{
    public int PageSize { get; set; } = 200;
    public Guid? LastConnectionId { get; set; }
    public List<QueryHistoryEntry> History { get; set; } = new();
}

/// <summary>Persists connections and settings under %APPDATA%\DbViewer.</summary>
public sealed class ConnectionStore
{
    public static string AppDataDir { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DbViewer");

    private static string ConnectionsPath => Path.Combine(AppDataDir, "connections.json");
    private static string SettingsPath => Path.Combine(AppDataDir, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public List<ConnectionInfo> Connections { get; private set; } = new();
    public AppSettings Settings { get; private set; } = new();

    public void Load()
    {
        Connections = ReadFile<List<ConnectionInfo>>(ConnectionsPath) ?? new List<ConnectionInfo>();
        Settings = ReadFile<AppSettings>(SettingsPath) ?? new AppSettings();
        Connections = Connections.Where(c => c is not null).ToList();
        Settings.History ??= new List<QueryHistoryEntry>();
    }

    public void SaveConnections()
    {
        Directory.CreateDirectory(AppDataDir);
        File.WriteAllText(ConnectionsPath, JsonSerializer.Serialize(Connections, JsonOptions));
    }

    public void SaveSettings()
    {
        Directory.CreateDirectory(AppDataDir);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(Settings, JsonOptions));
    }

    public void AddHistory(QueryHistoryEntry entry)
    {
        Settings.History.Insert(0, entry);
        if (Settings.History.Count > 100)
        {
            Settings.History.RemoveRange(100, Settings.History.Count - 100);
        }

        SaveSettings();
    }

    private static T? ReadFile<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}

using Microsoft.Data.Sqlite;
using DbViewer.Core;

namespace DbViewer.UI;

/// <summary>Opening an existing SQLite file: file picker, command line, drag &amp; drop.</summary>
public sealed partial class MainForm
{
    private const string SqliteFileFilter =
        "SQLite 数据库 (*.db;*.sqlite;*.sqlite3;*.db3)|*.db;*.sqlite;*.sqlite3;*.db3|所有文件 (*.*)|*.*";

    /// <summary>Asks the user for a SQLite file and connects to it.</summary>
    private void OpenDatabaseFile()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "打开 SQLite 数据库",
            Filter = SqliteFileFilter,
            CheckFileExists = true,
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _ = OpenDatabaseFileAsync(dialog.FileName);
        }
    }

    /// <summary>Connects to an existing SQLite file and remembers it in the connection list.</summary>
    private async Task OpenDatabaseFileAsync(string file)
    {
        string path;
        try
        {
            path = Path.GetFullPath(file);
        }
        catch
        {
            path = file;
        }

        if (!File.Exists(path))
        {
            Ui.ShowError(this, "找不到数据库文件：" + path, "打开数据库");
            return;
        }

        var info = _store.Connections.FirstOrDefault(c =>
            c.Provider == DbProviderKind.Sqlite &&
            string.Equals(SqlitePath(c.ConnectionString), path, StringComparison.OrdinalIgnoreCase));

        if (info is null)
        {
            info = new ConnectionInfo
            {
                Name = SuggestConnectionName(path),
                Provider = DbProviderKind.Sqlite,
                ConnectionString = new SqliteConnectionStringBuilder { DataSource = path }.ToString(),
            };
            _store.Connections.Add(info);

            try
            {
                _store.SaveConnections();
            }
            catch
            {
                // an unwritable settings folder must not stop us from opening the file
            }

            LoadConnectionsIntoBox();
        }

        _connectionBox.SelectedItem = info;
        await ConnectAsync(info);

        if (IsConnected && _current?.Id == info.Id)
        {
            SelectTab("dataPage");
            SetRowStatus("已打开 " + path);
        }
    }

    /// <summary>Startup: honour a command-line file, then reconnect the last session, then offer to open a file.</summary>
    private async Task StartAsync()
    {
        if (!string.IsNullOrWhiteSpace(_initialFile))
        {
            await OpenDatabaseFileAsync(_initialFile);
            return;
        }

        var needsDatabase = await AutoConnectAsync();
        if (needsDatabase && !Ui.SuppressDialogs)
        {
            OpenDatabaseFile();
        }
    }

    private string SuggestConnectionName(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = "SQLite";
        }

        var taken = _store.Connections.Any(c => string.Equals(c.Name, stem, StringComparison.OrdinalIgnoreCase));
        if (!taken)
        {
            return stem;
        }

        var folder = Path.GetFileName(Path.GetDirectoryName(path) ?? string.Empty);
        return string.IsNullOrEmpty(folder) ? $"{stem} ({_store.Connections.Count + 1})" : $"{stem} ({folder})";
    }

    private void EnableDatabaseDrop()
    {
        AllowDrop = true;
        DragEnter += (_, e) =>
        {
            e.Effect = DroppedDatabaseFile(e.Data) is null ? DragDropEffects.None : DragDropEffects.Copy;
        };
        DragDrop += (_, e) =>
        {
            if (DroppedDatabaseFile(e.Data) is { } file)
            {
                _ = OpenDatabaseFileAsync(file);
            }
        };
    }

    private static string? DroppedDatabaseFile(IDataObject? data)
    {
        if (data?.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files)
        {
            return null;
        }

        return files.FirstOrDefault(IsSqliteFile);
    }

    private static bool IsSqliteFile(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".db", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".sqlite", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".sqlite3", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".db3", StringComparison.OrdinalIgnoreCase);
    }
}

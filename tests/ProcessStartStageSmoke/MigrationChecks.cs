using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;

internal static class MigrationChecks
{
    public static async Task LiveCopy(string output)
    {
        var livePath = Environment.GetEnvironmentVariable("TODO_GRAPH_DB") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2", "todo-graph.db");
        var backupPath = Path.Combine(output, "before-start-stage.db");
        var copyPath = Path.Combine(output, "migration-check.db");
        using (var live = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = livePath, Mode = SqliteOpenMode.ReadOnly }.ToString()))
        using (var backup = new SqliteConnection($"Data Source={backupPath}"))
        using (var copy = new SqliteConnection($"Data Source={copyPath}"))
        {
            await live.OpenAsync(); await backup.OpenAsync(); await copy.OpenAsync();
            live.BackupDatabase(backup); backup.BackupDatabase(copy);
        }
        var options = new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite($"Data Source={copyPath}").Options;
        await using var db = new TodoGraphDbContext(options);
        await db.Database.OpenConnectionAsync();
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        var columns = new Dictionary<string, string[]>();
        using (var query = connection.CreateCommand())
        {
            query.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name != '__EFMigrationsHistory'";
            using var reader = query.ExecuteReader(); while (reader.Read()) columns.Add(reader.GetString(0), []);
        }
        foreach (var table in columns.Keys.ToArray())
        {
            using var query = connection.CreateCommand(); query.CommandText = $"PRAGMA table_info(\"{table}\")";
            using var reader = query.ExecuteReader(); var names = new List<string>();
            while (reader.Read()) names.Add(reader.GetString(1)); columns[table] = names.ToArray();
        }
        var before = Fingerprint(connection, columns);
        await db.Database.MigrateAsync();
        if (db.Database.HasPendingModelChanges() || before != Fingerprint(connection, columns)) throw new Exception("Copy migration changed pre-existing values or has model drift");
        Console.WriteLine($"PASS: migrated COPY of live DB; all pre-existing values in {columns.Count} tables unchanged. Backup: {backupPath}");
    }
    private static string Fingerprint(SqliteConnection connection, Dictionary<string, string[]> columns)
    {
        var tables = new List<string>();
        foreach (var (table, names) in columns.OrderBy(item => item.Key))
        {
            using var query = connection.CreateCommand();
            query.CommandText = "SELECT " + string.Join(",", names.Select(name => $"\"{name}\"")) + $" FROM \"{table}\"";
            using var reader = query.ExecuteReader(); var rows = new List<string>();
            while (reader.Read())
            {
                var values = new object[reader.FieldCount]; reader.GetValues(values);
                rows.Add(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(values.Select(value => value is DBNull ? null : value))))));
            }
            rows.Sort(StringComparer.Ordinal); tables.Add(table + ":" + string.Join(";", rows));
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", tables))));
    }
}

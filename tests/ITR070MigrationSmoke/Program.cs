using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;

if (args.Length > 0 && args[0] == "--normalize-seed")
{
    var process = ProcessTemplateLoader.CreateDefault();
    var block = process.Blocks.Single();
    if (block.Stages.Count != 10 || block.Stages.Any(stage => stage.Role != ProcessStageRole.Standard) ||
        !block.Stages[1].Instructions.Contains("скилл") || block.Stages[6].Title != "Внутреннее ревью артефактов" ||
        block.Stages[9].BackwardLink?.TargetStageId != block.Stages[8].Id)
        throw new InvalidOperationException("The default template lost its instruction-only stages or review repeat.");
    Console.WriteLine("PASS: the editable template uses instruction-only stages and internal Markdown review before GitLab.");
    return;
}

if (args.Length > 0)
{
    var readOnlyConnectionString = new SqliteConnectionStringBuilder
    {
        DataSource = args[0],
        Mode = SqliteOpenMode.ReadOnly,
    }.ToString();
    await using var liveConnection = new SqliteConnection(readOnlyConnectionString);
    await liveConnection.OpenAsync();
    await using var liveCommand = liveConnection.CreateCommand();
    liveCommand.CommandText = "SELECT p.Id, p.Name, COUNT(s.Id), GROUP_CONCAT(s.Position || ':' || s.Title || '[' || s.Role || ']', ' | ') FROM processes p JOIN process_blocks b ON b.ProcessId = p.Id JOIN process_stages s ON s.ProcessBlockId = b.Id WHERE p.IsBuiltInDefault = 1 GROUP BY p.Id, p.Name";
    await using var liveReader = await liveCommand.ExecuteReaderAsync();
    while (await liveReader.ReadAsync())
        Console.WriteLine($"PROCESS id={liveReader.GetString(0)} name={liveReader.GetString(1)} count={liveReader.GetInt32(2)} stages={liveReader.GetString(3)}");
    return;
}

var databasePath = Path.Combine(Path.GetTempPath(), $"todograph-migration-smoke-{Guid.NewGuid():N}.db");
try
{
    var options = new DbContextOptionsBuilder<TodoGraphDbContext>()
        .UseSqlite($"Data Source={databasePath}")
        .Options;
    await using var db = new TodoGraphDbContext(options);
    await db.Database.MigrateAsync("20261105094642_AddProcessRunArtifacts");

    var projectId = Guid.NewGuid();
    var taskId = Guid.NewGuid();
    var processId = Guid.NewGuid();
    var blockId = Guid.NewGuid();
    var stageId = Guid.NewGuid();
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO projects (Id, Name, FullPath) VALUES ({projectId}, 'Migration smoke', '/tmp/migration-smoke')");
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO project_tasks (Id, Description, ProjectId) VALUES ({taskId}, 'Original task request', {projectId})");
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO processes (Id, Name) VALUES ({processId}, 'Migration smoke process')");
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_blocks (Id, Position, ProcessId) VALUES ({blockId}, 0, {processId})");
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_stages (Id, Position, Instructions, ProcessBlockId) VALUES ({stageId}, 0, 'Legacy stage', {blockId})");

    await db.Database.MigrateAsync();
    await using var connection = new SqliteConnection($"Data Source={databasePath}");
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = "SELECT (SELECT InitialDescription FROM project_tasks LIMIT 1), (SELECT Title FROM process_stages LIMIT 1)";
    await using var reader = await command.ExecuteReaderAsync();
    if (!await reader.ReadAsync()) throw new InvalidOperationException("The migrated task or Stage row was not found.");
    if (reader.IsDBNull(0) || reader.IsDBNull(1))
    {
        var taskDescription = reader.IsDBNull(0) ? "<NULL>" : reader.GetString(0);
        var stageTitle = reader.IsDBNull(1) ? "<NULL>" : reader.GetString(1);
        throw new InvalidOperationException($"Migration backfill returned NULL values: task={taskDescription}, stage={stageTitle}.");
    }
    if (reader.GetString(0) != "Original task request" || reader.GetString(1) != "Этап 1")
        throw new InvalidOperationException("The migration did not backfill legacy task and Stage values correctly.");

    Console.WriteLine("PASS: the new migration upgrades a populated prior schema and backfills immutable task description and Stage title.");
}
finally
{
    SqliteConnection.ClearAllPools();
    if (File.Exists(databasePath)) File.Delete(databasePath);
    if (File.Exists(databasePath + "-shm")) File.Delete(databasePath + "-shm");
    if (File.Exists(databasePath + "-wal")) File.Delete(databasePath + "-wal");
}

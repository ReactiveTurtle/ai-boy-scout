using Microsoft.Data.Sqlite;

namespace RangePrototype;

sealed record Claim(int JobId, int Attempt, string Envelope, string Owner, int Epoch, string BindingHash, bool NewCall);
sealed record Reply(string BindingHash, string Conclusion);
sealed record State(string Status, int Calls, int Epoch, int Completed, int Running, long ReceivedCharacters, long ThroughCharacters, string? Reason);
sealed class Clock
{
    private long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long Now => Interlocked.Read(ref now);
    public void Advance(TimeSpan value) => Interlocked.Add(ref now, (long)value.TotalMilliseconds);
}

/// <summary>Disposable schema ONLY: no EF migration/product database or supported API.</summary>
sealed class RangeStore
{
    private readonly string connection;
    private readonly PinnedPlan plan;
    private RangeStore(string file, PinnedPlan plan)
    {
        var full = Path.GetFullPath(file); var artifacts = Path.GetFullPath("artifacts") + Path.DirectorySeparatorChar;
        if (!full.StartsWith(artifacts, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(full) != "prototype.db")
            throw new InvalidOperationException("Only a private artifacts/.../prototype.db is allowed.");
        connection = new SqliteConnectionStringBuilder { DataSource = full, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 10 }.ToString();
        this.plan = plan;
    }
    public static RangeStore Create(string directory, PinnedPlan plan, Clock clock, int slots = 4, int passLimit = 100)
    {
        if (Directory.Exists(directory)) throw new IOException("Use a NEW isolated output directory.");
        var store = new RangeStore(Path.Combine(directory, "prototype.db"), plan);
        Directory.CreateDirectory(directory);
        using (var create = new SqliteConnection(new SqliteConnectionStringBuilder(store.connection) { Mode = SqliteOpenMode.ReadWriteCreate }.ToString()))
        {
            create.Open(); using var command = create.CreateCommand(); command.CommandText = "PRAGMA journal_mode=WAL;"; command.ExecuteNonQuery();
        }
        using var u = store.Open(true);
        u.Execute("""
            CREATE TABLE prototype_runs(id INTEGER PRIMARY KEY CHECK(id=1), plan_hash TEXT NOT NULL, state TEXT NOT NULL, epoch INTEGER NOT NULL,
                calls INTEGER NOT NULL, cycle_start INTEGER NOT NULL, pass_limit INTEGER NOT NULL, minute_limit INTEGER NOT NULL, slots INTEGER NOT NULL, reason TEXT);
            CREATE TABLE files(id INTEGER PRIMARY KEY,total INTEGER NOT NULL,through INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE jobs(id INTEGER PRIMARY KEY,binding TEXT NOT NULL,state TEXT NOT NULL DEFAULT 'Pending',attempt INTEGER NOT NULL DEFAULT 0,
                envelope TEXT,owner TEXT,lease_until INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE dependencies(job INTEGER NOT NULL,parent INTEGER NOT NULL,PRIMARY KEY(job,parent));
            CREATE TABLE ranges(job INTEGER NOT NULL,file INTEGER NOT NULL,start INTEGER NOT NULL,end INTEGER NOT NULL,PRIMARY KEY(file,start),CHECK(end>start));
            CREATE TABLE receipts(job INTEGER PRIMARY KEY,envelope TEXT UNIQUE NOT NULL,binding TEXT NOT NULL,conclusion TEXT NOT NULL);
            CREATE TABLE answers(envelope TEXT PRIMARY KEY,binding TEXT NOT NULL,conclusion TEXT NOT NULL);
            """);
        u.Execute("INSERT INTO prototype_runs VALUES(1,$p0,'Active',0,0,$p1,$p2,30,$p3,NULL)", plan.Hash, clock.Now, passLimit, slots);
        foreach (var source in plan.Definition.Files) u.Execute("INSERT INTO files(id,total) VALUES($p0,$p1)", source.Id, source.Characters);
        foreach (var job in plan.Definition.Jobs)
        {
            u.Execute("INSERT INTO jobs(id,binding) VALUES($p0,$p1)", job.Id, plan.Binding(job));
            foreach (var parent in job.Dependencies) u.Execute("INSERT INTO dependencies VALUES($p0,$p1)", job.Id, parent);
            foreach (var slice in job.Ranges) u.Execute("INSERT INTO ranges VALUES($p0,$p1,$p2,$p3)", job.Id, slice.FileId, slice.Offset, slice.End);
        }
        u.Commit(); return store;
    }
    public static RangeStore Reopen(string directory, PinnedPlan plan)
    {
        var store = new RangeStore(Path.Combine(directory, "prototype.db"), plan);
        using var u = store.Open(); PinnedPlan.Check(u.Text("SELECT plan_hash FROM prototype_runs") == plan.Hash, "Restart cannot change pinned plan."); return store;
    }
    private Unit Open(bool write = false) => new(connection, write);

    public Claim? Claim(Clock clock)
    {
        using var u = Open(true);
        ExpireCycle(u, clock.Now);
        var state = u.Text("SELECT state FROM prototype_runs");
        if (state is not ("Active" or "Draining")) { u.Commit(); return null; }
        // Recover expired lease/envelope BEFORE considering another logical call or budget reservation.
        var id = (int)u.Number("SELECT COALESCE(MIN(id),0) FROM jobs WHERE state='Running' AND lease_until <= $p0", clock.Now);
        var fresh = id == 0;
        if (fresh)
        {
            if (state == "Draining" || u.Number("SELECT calls>=pass_limit FROM prototype_runs") == 1)
            { u.Execute("UPDATE prototype_runs SET state='Draining'"); Settle(u); u.Commit(); return null; }
            if (u.Number("SELECT COUNT(*) FROM jobs WHERE state='Running'") >= u.Number("SELECT slots FROM prototype_runs")) { u.Commit(); return null; }
            id = (int)u.Number("""
                SELECT COALESCE(MIN(j.id),0) FROM jobs j WHERE j.state='Pending' AND NOT EXISTS
                (SELECT 1 FROM dependencies d JOIN jobs p ON p.id=d.parent WHERE d.job=j.id AND p.state<>'Completed')
                """);
            if (id == 0) { Settle(u); u.Commit(); return null; }
            var attempt = u.Number("SELECT attempt FROM jobs WHERE id=$p0", id);
            u.Execute("UPDATE jobs SET envelope=$p1 WHERE id=$p0", id, $"proto_{plan.Hash}_{id}_{attempt}");
            u.Execute("UPDATE prototype_runs SET calls=calls+1");
        }
        var owner = Guid.NewGuid().ToString("N");
        u.Execute("UPDATE jobs SET state='Running',owner=$p1,lease_until=$p2 WHERE id=$p0", id, owner, clock.Now + 30000);
        var result = new Claim(id, (int)u.Number("SELECT attempt FROM jobs WHERE id=$p0", id), u.Text("SELECT envelope FROM jobs WHERE id=$p0", id)!,
            owner, (int)u.Number("SELECT epoch FROM prototype_runs"), u.Text("SELECT binding FROM jobs WHERE id=$p0", id)!, fresh);
        u.Commit(); return result;
    }

    public SavedContext[] Contexts(Claim claim)
    {
        using var u = Open(); var job = plan.Definition.Jobs.Single(j => j.Id == claim.JobId);
        return job.Dependencies.Select(id => new SavedContext(id, plan.Definition.Jobs.Single(j => j.Id == id).Ranges,
            u.Text("SELECT conclusion FROM receipts WHERE job=$p0", id) ?? throw new InvalidDataException("Canonical receipt missing before dispatch."))).ToArray();
    }
    public Reply? Answer(string envelope)
    {
        using var u = Open(); var binding = u.Text("SELECT binding FROM answers WHERE envelope=$p0", envelope);
        return binding == null ? null : new(binding, u.Text("SELECT conclusion FROM answers WHERE envelope=$p0", envelope)!);
    }
    public void SaveAnswer(string envelope, Reply reply)
    {
        using var u = Open(true);
        u.Execute("INSERT OR IGNORE INTO answers VALUES($p0,$p1,$p2)", envelope, reply.BindingHash, reply.Conclusion);
        PinnedPlan.Check(u.Text("SELECT binding FROM answers WHERE envelope=$p0", envelope) == reply.BindingHash &&
            u.Text("SELECT conclusion FROM answers WHERE envelope=$p0", envelope) == reply.Conclusion, "Stable external envelope cannot change answer."); u.Commit();
    }

    public bool Complete(Claim claim, Reply reply, Clock clock)
    {
        using var u = Open(true); ExpireCycle(u, clock.Now);
        if (u.Text("SELECT state FROM prototype_runs") is not ("Active" or "Draining") || u.Number("SELECT epoch FROM prototype_runs") != claim.Epoch ||
            u.Number("SELECT COUNT(*) FROM jobs WHERE id=$p0 AND state='Running' AND owner=$p1 AND envelope=$p2 AND lease_until>$p3", claim.JobId, claim.Owner, claim.Envelope, clock.Now) != 1)
        { u.Commit(); return false; }
        if (reply.BindingHash != claim.BindingHash || claim.BindingHash != plan.Binding(plan.Definition.Jobs.Single(j => j.Id == claim.JobId)) ||
            string.IsNullOrWhiteSpace(reply.Conclusion) || reply.Conclusion.Length > 8000)
        { StartPause(u, "Invalid reply or pinned input: repair/native integration is outside this prototype."); u.Commit(); return false; }
        u.Execute("INSERT INTO receipts VALUES($p0,$p1,$p2,$p3)", claim.JobId, claim.Envelope, claim.BindingHash, reply.Conclusion);
        u.Execute("UPDATE jobs SET state='Completed',owner=NULL,lease_until=0 WHERE id=$p0", claim.JobId);
        // Receive out of order, but never manufacture a contiguous cursor through an unfinished hole.
        foreach (var file in plan.Definition.Jobs.Single(j => j.Id == claim.JobId).Ranges.Select(r => r.FileId).Distinct())
        {
            var through = u.Number("SELECT through FROM files WHERE id=$p0", file);
            while (u.Number("SELECT COUNT(*) FROM ranges r JOIN receipts c ON c.job=r.job WHERE r.file=$p0 AND r.start=$p1", file, through) == 1)
                through = u.Number("SELECT r.end FROM ranges r JOIN receipts c ON c.job=r.job WHERE r.file=$p0 AND r.start=$p1", file, through);
            u.Execute("UPDATE files SET through=$p1 WHERE id=$p0", file, through);
        }
        Settle(u); u.Commit(); return true;
    }
    public void Pause(string reason = "User") { using var u = Open(true); StartPause(u, reason); u.Commit(); }
    public void FinishPause() { using var u = Open(true); u.Execute("UPDATE prototype_runs SET state='Paused' WHERE state='Pausing'"); u.Commit(); }
    public void Resume(Clock clock)
    {
        using var u = Open(true); PinnedPlan.Check(u.Text("SELECT state FROM prototype_runs") == "Paused", "Explicit resume only from drained Paused.");
        u.Execute("UPDATE prototype_runs SET state='Active',epoch=epoch+1,calls=0,cycle_start=$p0,reason=NULL", clock.Now); u.Commit();
    }
    public void CheckDeadline(Clock clock) { using var u = Open(true); ExpireCycle(u, clock.Now); u.Commit(); }
    private static void ExpireCycle(Unit u, long now)
    {
        if (u.Text("SELECT state FROM prototype_runs") is "Active" or "Draining" && now >= u.Number("SELECT cycle_start + minute_limit*60000 FROM prototype_runs"))
            StartPause(u, "Time budget30min");
    }
    private static void StartPause(Unit u, string reason)
    {
        if (u.Text("SELECT state FROM prototype_runs") is not ("Active" or "Draining")) return;
        u.Execute("UPDATE prototype_runs SET state='Pausing',epoch=epoch+1,reason=$p0", reason);
        u.Execute("UPDATE jobs SET state='Pending',attempt=attempt+1,envelope=NULL,owner=NULL,lease_until=0 WHERE state='Running'");
    }
    private static void Settle(Unit u)
    {
        if (u.Number("SELECT COUNT(*) FROM jobs WHERE state<>'Completed'") == 0)
        {
            PinnedPlan.Check(u.Number("SELECT COUNT(*) FROM files WHERE through<>total") == 0, "Full receipts must close every source exactly.");
            u.Execute("UPDATE prototype_runs SET state='Completed'");
        }
        else if (u.Text("SELECT state FROM prototype_runs") == "Draining" && u.Number("SELECT COUNT(*) FROM jobs WHERE state='Running'") == 0)
            u.Execute("UPDATE prototype_runs SET state='Paused',reason='Call budget'");
    }
    public State Read()
    {
        using var u = Open(); return new(u.Text("SELECT state FROM prototype_runs")!, (int)u.Number("SELECT calls FROM prototype_runs"),
            (int)u.Number("SELECT epoch FROM prototype_runs"), (int)u.Number("SELECT COUNT(*) FROM receipts"), (int)u.Number("SELECT COUNT(*) FROM jobs WHERE state='Running'"),
            u.Number("SELECT COALESCE(SUM(r.end-r.start),0) FROM ranges r JOIN receipts c ON r.job=c.job"), u.Number("SELECT SUM(through) FROM files"), u.Text("SELECT reason FROM prototype_runs"));
    }
    public bool JobCompleted(int id) { using var u = Open(); return u.Text("SELECT state FROM jobs WHERE id=$p0", id) == "Completed"; }

    private sealed class Unit : IDisposable
    {
        private readonly SqliteConnection db;
        private readonly SqliteTransaction? transaction;
        public Unit(string connection, bool write)
        {
            db = new(connection); db.Open(); if (write) transaction = db.BeginTransaction(deferred: false);
        }
        private SqliteCommand Command(string sql, object?[] args)
        {
            var command = db.CreateCommand(); command.Transaction = transaction; command.CommandText = sql;
            for (var i = 0; i < args.Length; i++) command.Parameters.AddWithValue("$p" + i, args[i] ?? DBNull.Value); return command;
        }
        public void Execute(string sql, params object?[] args) { using var cmd = Command(sql, args); cmd.ExecuteNonQuery(); }
        public long Number(string sql, params object?[] args) { using var cmd = Command(sql, args); return Convert.ToInt64(cmd.ExecuteScalar()); }
        public string? Text(string sql, params object?[] args) { using var cmd = Command(sql, args); return cmd.ExecuteScalar() is string value ? value : null; }
        public void Commit() => transaction?.Commit();
        public void Dispose() { transaction?.Dispose(); db.Dispose(); }
    }
}

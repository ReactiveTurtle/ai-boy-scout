#!/usr/bin/env dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property Nullable=enable
#:property ImplicitUsings=enable

using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

// Публикация этого измерителя идёт под build/test lock. Сам согласованный runtime SM
// работает со своими component/build leases и не занимает очередь сборок TodoGraph.
if ( !string.IsNullOrEmpty( Environment.GetEnvironmentVariable( "BOY_SCOUT_VERIFY_SESSION" ) ) ) throw new InvalidOperationException( "Run the prepared measurement executable outside the TodoGraph build/test queue." );
if ( args.Length is < 4 or > 6 ) throw new ArgumentException( "control.exe, exact worktree, new output, project UUID, optional rounds and components required." );
string executable = Path.GetFullPath( args[ 0 ] ), worktree = Path.TrimEndingDirectorySeparator( Path.GetFullPath( args[ 1 ] ) );
string output = Path.GetFullPath( args[ 2 ] ); Guid project = Guid.Parse( args[ 3 ] );
int rounds = args.Length >= 5 ? int.Parse( args[ 4 ] ) : 3;
if ( rounds is < 1 or > 3 ) throw new ArgumentException( "Only1..3 explicit measurement rounds are allowed." );
string[] components = args.Length == 6 ? args[ 5 ].Split( ',' ) : [ "nginx", "ExtranetApi", "ExtranetWeb" ];
if ( components.Length == 0 || components.Distinct().Count() != components.Length || components.Any( component => component is not ("nginx" or "ExtranetApi" or "ExtranetWeb") ) )
    throw new ArgumentException( "Only the explicitly approved independent components are allowed." );
if ( !File.Exists( executable ) || Directory.Exists( output ) ) throw new InvalidOperationException( "Executable missing or evidence output already exists." );
Directory.CreateDirectory( output );
using var http = new HttpClient( new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false } ) { Timeout = TimeSpan.FromSeconds( 20 ) };
var samples = new JsonArray(); var owned = new List<(string Component, Guid Id, int Round)>(); var stopped = new HashSet<Guid>();
var result = new JsonObject { [ "passed" ] = false, [ "realServiceManagementApplications" ] = true, [ "worktree" ] = worktree,
    [ "scope" ] = "Explicitly approved up to3 rounds of ExtranetWeb/ExtranetApi/nginx only; no business requests or InternalApi; no cache clearing.", [ "rounds" ] = rounds,
    [ "components" ] = new JsonArray( components.Select( component => (JsonNode) JsonValue.Create( component )! ).ToArray() ), [ "samples" ] = samples };

async Task Save() => await File.WriteAllTextAsync( Path.Combine( output, "result.json" ), result.ToJsonString() );
async Task Event( JsonObject value ) => await File.AppendAllTextAsync( Path.Combine( output, "events.jsonl" ), value.ToJsonString() + "\n" );
async Task<(int Code, JsonObject State, double Milliseconds)> Command( params string[] command )
{
    long started = Stopwatch.GetTimestamp();
    var info = new ProcessStartInfo( executable ) { WorkingDirectory = worktree, UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
    foreach ( string value in command ) info.ArgumentList.Add( value );
    using Process process = Process.Start( info ) ?? throw new InvalidOperationException( "Control did not start." );
    Task<string> stdout = process.StandardOutput.ReadToEndAsync(), stderr = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync().WaitAsync( TimeSpan.FromSeconds( 50 ) );
    string raw = await stdout, error = await stderr;
    string? json = (raw + "\n" + error).Split( '\n', StringSplitOptions.RemoveEmptyEntries ).LastOrDefault( line => line.TrimStart().StartsWith( '{' ) );
    JsonObject state = json is null ? new JsonObject { [ "state" ] = "invalid-response", [ "stderr" ] = error } : JsonNode.Parse( json )!.AsObject();
    double elapsed = Stopwatch.GetElapsedTime( started ).TotalMilliseconds;
    await Event( new JsonObject { [ "at" ] = DateTimeOffset.UtcNow, [ "command" ] = string.Join( ' ', command.Take( 1 ) ), [ "code" ] = process.ExitCode,
        [ "elapsedMs" ] = elapsed, [ "state" ] = state.DeepClone() } );

    return (process.ExitCode, state, elapsed);
}
string[] Scope( string command, string component, Guid id ) => [ command, "--worktree", worktree, "--component", component, "--run-id", id.ToString(), "--json" ];
async Task Stop( (string Component, Guid Id, int Round) run )
{
    if ( !stopped.Add( run.Id ) ) return;
    await Event( new JsonObject { [ "intent" ] = "stop", [ "component" ] = run.Component, [ "runId" ] = run.Id, [ "round" ] = run.Round } );
    var end = await Command( Scope( "stop", run.Component, run.Id ) );
    samples.Add( new JsonObject { [ "kind" ] = "stop", [ "round" ] = run.Round, [ "component" ] = run.Component, [ "runId" ] = run.Id,
        [ "commandMs" ] = end.Milliseconds, [ "state" ] = end.State[ "state" ]?.DeepClone(), [ "cleanup" ] = end.State[ "cleanup" ]?.DeepClone() } );
    await Save();
    if ( end.Code != 0 || end.State[ "state" ]?.GetValue<string>() != "stopped" ) throw new InvalidOperationException( "Stop outcome not confirmed: " + run.Component + "/" + run.Id );
}
try
{
    // Существующий host admission проверяется до нового независимого benchmark, не обходится.
    string hostPath = $"http://127.0.0.1:5207/api/projects/{project}/worktree/application?directory={Uri.EscapeDataString( worktree )}";
    JsonObject host = JsonNode.Parse( await http.GetStringAsync( hostPath ) )!.AsObject();
    if ( host[ "instanceId" ] is not null || host[ "decision" ] is not null || host[ "services" ]!.AsArray().Any( service =>
        service![ "decision" ] is not null || service[ "processIds" ]!.AsArray().Count > 0 ) ) throw new InvalidOperationException( "Original host has an active/unknown launch at this worktree. No standalone bypass." );
    var before = await Command( "list", "--worktree", worktree, "--json" );
    if ( before.Code != 0 || before.State[ "activeCount" ]!.GetValue<int>() != 0 || before.State[ "unreachableCount" ]!.GetValue<int>() != 0 || before.State[ "invalidCount" ]!.GetValue<int>() != 0 )
        throw new InvalidOperationException( "An existing SM launch or unconfirmed record prevents this isolated benchmark." );
    result[ "initialRegistry" ] = before.State.DeepClone(); await Save();
    for ( int round = 1; round <= rounds; round++ )
    {
        foreach ( string component in components )
        {
            var run = (Component: component, Id: Guid.NewGuid(), Round: round); owned.Add( run );
            await Event( new JsonObject { [ "intent" ] = "start", [ "component" ] = component, [ "runId" ] = run.Id, [ "round" ] = round } );
            long began = Stopwatch.GetTimestamp(); DateTimeOffset beganAt = DateTimeOffset.UtcNow;
            var accepted = await Command( Scope( "start", component, run.Id ) );
            if ( accepted.Code != 0 ) throw new InvalidOperationException( "Start was not acknowledged: " + accepted.State.ToJsonString() );
            var sample = new JsonObject { [ "kind" ] = "start", [ "component" ] = component, [ "round" ] = round, [ "runId" ] = run.Id,
                [ "ackMs" ] = accepted.Milliseconds, [ "ackState" ] = accepted.State[ "state" ]?.DeepClone(), [ "ownerAckMs" ] = accepted.State[ "commandElapsedMs" ]?.DeepClone() };
            samples.Add( sample ); await Save();
            JsonObject state;
            do
            {
                var read = await Command( Scope( "status", component, run.Id ) ); state = read.State;
                if ( read.Code != 0 || state[ "state" ]?.GetValue<string>() is "failed" or "stopped" or "unreachable" ) throw new InvalidOperationException( "Launch failed/unconfirmed: " + state.ToJsonString() );
                if ( Stopwatch.GetElapsedTime( began ) > TimeSpan.FromMinutes( 12 ) ) throw new TimeoutException( "Readiness budget exceeded; this UUID is not repeated." );
                if ( state[ "state" ]?.GetValue<string>() != "ready" ) await Task.Delay( 1000 );
            }
            while ( state[ "state" ]?.GetValue<string>() != "ready" );
            sample[ "readyObservedMs" ] = Stopwatch.GetElapsedTime( began ).TotalMilliseconds;
            sample[ "ownerReportedReadyMs" ] = state[ "updatedAt" ]!.GetValue<DateTimeOffset>().Subtract( beganAt ).TotalMilliseconds;
            sample[ "ownerElapsedMs" ] = state[ "elapsedMs" ]?.DeepClone(); sample[ "cacheHit" ] = state[ "cacheHit" ]?.DeepClone();
            sample[ "manifestPath" ] = state[ "manifestPath" ]?.DeepClone(); sample[ "ownerPid" ] = state[ "ownerPid" ]?.DeepClone();
            int port = state[ "port" ]!.GetValue<int>();
            string path = component == "nginx" ? "/__sm_stand/health" : component == "ExtranetWeb" ? "/index.html" : "/health/readiness";
            using ( HttpResponseMessage response = await http.GetAsync( $"http://127.0.0.1:{port}{path}" ) )
            {
                if ( response.StatusCode != HttpStatusCode.OK ) throw new InvalidOperationException( "Actual HTTP readiness failed: " + component );
                if ( component == "nginx" && ( !response.Headers.TryGetValues( "X-Sm-Stand-Run", out IEnumerable<string>? ids ) || !ids.Contains( run.Id.ToString( "N" ) ) ) )
                    throw new InvalidOperationException( "Proxy HTTP generation not confirmed." );
            }
            sample[ "httpVerified" ] = true;
            var reads = new JsonArray(); sample[ "statusMs" ] = reads;
            for ( int n = 0; n < 3; n++ )
            {
                var read = await Command( Scope( "status", component, run.Id ) );
                if ( read.Code != 0 || read.State[ "runId" ]!.GetValue<string>() != run.Id.ToString() || read.State[ "state" ]!.GetValue<string>() != "ready" )
                    throw new InvalidOperationException( "A new client lost the original running instance." );
                reads.Add( read.Milliseconds );
            }
            await Save(); Console.WriteLine( sample.ToJsonString() );
        }
        foreach ( var run in owned.Where( run => run.Round == round ).Reverse() ) await Stop( run );
    }
    var after = await Command( "list", "--worktree", worktree, "--json" );
    if ( after.Code != 0 || after.State[ "activeCount" ]!.GetValue<int>() != 0 || after.State[ "unreachableCount" ]!.GetValue<int>() != 0 ) throw new InvalidOperationException( "Benchmark cleanup not confirmed." );
    result[ "finalRegistry" ] = after.State.DeepClone(); result[ "passed" ] = true;
}
catch ( Exception error ) { result[ "error" ] = error.Message; throw; }
finally
{
    foreach ( var run in owned.AsEnumerable().Reverse().Where( run => !stopped.Contains( run.Id ) ) )
    {
        try { await Stop( run ); }
        catch ( Exception error ) { await Event( new JsonObject { [ "cleanupError" ] = error.Message, [ "runId" ] = run.Id } ); }
    }
    await Save();
}
Console.WriteLine( "Real SM measurement result: " + Path.Combine( output, "result.json" ) );

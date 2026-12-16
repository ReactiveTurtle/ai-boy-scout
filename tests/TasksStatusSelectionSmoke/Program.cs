using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using TodoGraph.TasksPlugin;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")) || args.Length != 1) throw new Exception("Use invoke-verify and a NEW evidence directory.");
var output = Path.GetFullPath(args[0]); if (Directory.Exists(output)) throw new Exception("Use NEW output.");
var store = new TaskStore(new ConfigurationManager { ["Plugins:DataDirectory"] = output });
var now = DateTimeOffset.UtcNow; var project = Guid.NewGuid();
var account = new JiraAccount("https://jira.example", "me", "me", "Fixture user");
var rows = Enumerable.Range(1, 90).Select(id => new ObservedJiraTask(new(id.ToString(), "TASK-" + id, "Task " + id,
    (id % 3 + 1).ToString(), "Status " + (id % 3 + 1), id <= 75 ? "me" : "other", "name", "Name", now), now, now)).ToList();
var state = new ProjectState([], null, [], Monitor: new(true, 1, now, account, rows, "refresh", 0, now, now),
    Statuses: new(1, [new("3", "Status 3", "#64748b"), new("1", "Status 1", "#64748b"), new("2", "Status 2", "#64748b")]));
store.Change(null, _ => (state, true)); store.Change(project, _ => (state, true));
var hashes = Directory.GetFiles(store.Root, "*.json").ToDictionary(file => file, file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))));
var board = new JiraBoardPage(store, new MonitorWork()); var checks = new List<string>();
void Check(bool condition, string label) { if (!condition) throw new Exception(label); checks.Add(label); }
MonitorPageView Read(IReadOnlyList<string>? statuses = null, int page = 0, string group = "mine", string query = "", string legacy = "") => board.Read(null, group, query, legacy, page, 25, statuses);
var all = Read(); Check(all.Page.Total == 75 && all.Monitor!.Items.Count == 25 && all.Page.Mine == 75 && all.Page.Previous == 15, "default all preserves bounded page and assignment counts");
var multi = Read(["1", "3"]); Check(multi.Page.Total == 50 && multi.Monitor!.Items.All(row => row.Issue.StatusId is "1" or "3"), "selected statuses form union before pagination, not filter of first25");
var next = Read(["1", "3"], 1); Check(next.Page.Index == 1 && next.Monitor!.Items.Count == 25 && !next.Monitor.Items.Any(row => multi.Monitor!.Items.Any(first => first.Issue.Id == row.Issue.Id)), "second multi-status page is distinct and complete");
Check(Read(["1", "3"], 100).Page.Index == 1, "out of date page clamped after selection");
Check(multi.Monitor!.Items[0].Issue.StatusId == "3", "configured status order preserved across union");
Check(Read([]).Page.Total == 0 && Read([""]).Page.Total == 0, "explicit empty selection and empty query sentinel mean none, never all");
Check(Read([""]).Page.Statuses.Sum(row => row.Count) == 75, "status counts remain before status-selection filter");
Check(Read(["unknown"]).Page.Total == 0, "unknown saved ID is not silently treated as all");
Check(Read(["1", "1"]).Page.Total == 25, "duplicate IDs do not duplicate tasks or counts");
var legacy = Read(legacy: "2"); Check(legacy.Page.Total == 25 && legacy.Monitor!.Items.All(row => row.Issue.StatusId == "2"), "legacy single statusId remains compatible");
var previous = Read(["1", "2"], group: "previous"); Check(previous.Page.Total == 10 && previous.Monitor!.Items.All(row => row.Issue.AssigneeKey == "other"), "selection composes with previous assignment");
var searched = Read(["1", "2", "3"], group: "previous", query: "TASK-80"); Check(searched.Page.Total == 1 && searched.Monitor!.Items.Single().Issue.Id == "80", "search applies across stored observations before selection/page");
var addressed = board.Read(project, "mine", "", "", 0, 25, ["1", "2"]); Check(addressed.ProjectId == project && addressed.Page.Total == 50, "legacy project endpoint shares exact selection semantics");
void Reject(Action action, string label) { try { action(); } catch (ArgumentException) { checks.Add(label); return; } throw new Exception("Expected rejection: " + label); }
Reject(() => Read(["1"], legacy: "2"), "mixed old/new query rejected");
Reject(() => Read(["", "1"]), "mixed empty sentinel rejected");
Reject(() => Read([" "]), "blank ID rejected");
Reject(() => Read(["1\n"]), "control character rejected");
Reject(() => Read([new string('x', 129)]), "overlong ID rejected");
Reject(() => Read(Enumerable.Range(1, 129).Select(id => id.ToString()).ToArray()), "selection count bounded128");
Check(hashes.All(pair => pair.Value == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pair.Key)))), "page reads do not write Jira config, data, status policy, links or history");
await File.WriteAllTextAsync(Path.Combine(output, "checks.json"), System.Text.Json.JsonSerializer.Serialize(checks));
Console.WriteLine("PASS status checkbox selection production-source checks: " + checks.Count);

namespace TodoGraph.Api.OpenCode;

public static class ArtifactRoleInstructions
{
    public const string Content = """
        Artifact roles are explicit semantic metadata for images AND Markdown, independent of author, format and documentType:
        Reference = the desired appearance/behavior (Эталон); Result = an observed/implemented outcome (Результат);
        Material = supporting evidence, logs, explanations or examples of a defect (Материалы).
        Do not infer Reference from a user upload or filename. An unspecified role is unknown, not an implicit Reference.
        A role is not user acceptance, approval or permission; a Result may still be wrong, and a Reference is not proof of implementation.
        Determine purpose from the actual artifact, its provenance and explicit task context, not its author or filename alone.
        Distinguish purpose from freshness: a historical Result does not prove the current version after later changes.
        Preserve established roles unless evidence or the user's clarification changes their meaning. If meaning remains ambiguous,
        keep it unknown; agents without question/write capabilities report the uncertainty to their caller, never invent tools or permissions.
        """;

    public const string StageActions = """
        Artifact classification during authorized Stage work:
        If the purpose is clear from inspected content and explicit context, classify it yourself and persist that role.
        If the distinction matters to the task but remains ambiguous, ask one concrete question such as
        "Это желаемый вид, состояние до исправления или текущий результат?" Do not ask again when saved context already answers it.
        The classification question MUST include the actual artifact, not merely its name, ID, URL or a claim that it was shown earlier.
        For an image, publish its original bytes through imagePath together with userPrompt in the SAME Stage result.
        For a document, include the actual complete document in artifacts with that question; use its supplied current replacement ID
        when republishing an existing Markdown edition. This concrete attachment question is an exception to omitting unchanged documents;
        do not rewrite its meaning or pretend a new implementation was produced. Identify which attachment is being classified.
        Omit role while unknown; do not assign Reference/Result just to ask what the artifact means. An already established role stays intact.
        The native question tool does not attach Stage artifacts. Use the Stage userPrompt with the attachment instead of a file-less native question.
        This is a clarification, not Stage approval: do not ask the user to approve implementation or infer acceptance from their classification.
        After the real answer, persist the role on the ORIGINAL artifact using its exact scoped role URL and expectedRole from current metadata.
        If this question published an identical image copy or unchanged document edition, persist the clarified role on that displayed copy too;
        bind the answer to the exact source and displayed IDs, never to every artifact sharing a filename.
        Existing roles are persisted with PUT JSON, for example {"role":"Reference","expectedRole":null} for an unclassified source.
        Allowed role values are Reference, Result, Material. For a classified source, expectedRole must equal its exact current role string.
        Use null expectedRole only for a genuinely unclassified artifact.
        On HTTP 409 reload current task/run metadata and reconcile, never blindly overwrite a newer role. On 404/unavailable/access denied,
        report the exact limitation; do not edit the database, another task/run, or claim classification was saved.
        Newly published artifacts use the role field in the Stage result. Classification never changes approval, workflow or runtime permissions.
        Read/download only the supplied task-scoped original when needed for the attachment; prepare a local file in an already permitted
        results location before formatting, preserving project/skill storage rules and the original. Do not rerun the app to retrieve an existing image.
        If that channel or permitted tools cannot attach/persist it, explain the concrete limitation rather than sending a naked classification question.
        """;

    public static string Describe(string? address, Guid projectId, Guid taskId, Guid runId, bool workspace = false)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var origin) || !origin.IsLoopback || origin.Scheme != "http")
            return "TodoGraph artifact access is unavailable; do not guess URLs or claim roles were saved.";

        var prefix = new Uri(origin, $"/api/projects/{projectId}/{(workspace ? "workspaces" : "tasks")}/{taskId}").AbsoluteUri;
        if (workspace) return $"Exact workspace run artifact access (authorized work only, not during result formatting): GET {prefix}/process-run; GET {prefix}/process-runs/{runId}/artifacts/{{artifactId}}/image; PUT {prefix}/process-runs/{runId}/artifacts/{{artifactId}}/role with JSON {{\"role\":\"Reference\",\"expectedRole\":null}} (use actual expected/new roles, never infer reference or approval). Use supplied artifact IDs and verify run ID {runId}. No ProjectTask or task image endpoints exist for this workspace. If unavailable report it, never bypass storage.";
        return $$"""
            Exact artifact access for THIS task only (authorized work only, never during formatting):
            Substitute only imageId/artifactId from the authoritative role registry; never invent IDs or switch project/task/run.
            GET task metadata: {{prefix}}
            GET current run metadata: {{prefix}}/process-run
            GET original task image: {{prefix}}/images/{imageId}
            PUT task image role: {{prefix}}/images/{imageId}/role
            GET original run image: {{prefix}}/process-runs/{{runId}}/artifacts/{artifactId}/image
            PUT run artifact role (image or Markdown): {{prefix}}/process-runs/{{runId}}/artifacts/{artifactId}/role
            Current Markdown content is supplied in document-edition messages, not at the image URL.
            After reloading metadata verify the current run ID is {{runId}} before writing; a changed run requires a fresh host context.
            """;
    }
}

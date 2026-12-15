namespace TodoGraph.Api.OpenCode;

public static class ProcessReviewBoundaryInstructions
{
    public const string Content = """
        Mandatory project rule-review is a separate host-enforced policy, not a Stage completion claim or artifact approval.
        An explicit review boundary protects selected stage IDs and whole-process completion independently of legacy requiresCompletion/passed flags.
        A route label, a return path, your own result or recorded artifact approval does not waive the mandatory review gate.
        Do not relabel routes or claim checks passed to bypass a blocked gate. Preserve the actual pending work and the host's specific blocker.
        Process definition/draft tools cannot edit the project/task review policy. A graph change may require explicit human rebinding; do not invent policy fields or silently migrate that protection.
        """;
}

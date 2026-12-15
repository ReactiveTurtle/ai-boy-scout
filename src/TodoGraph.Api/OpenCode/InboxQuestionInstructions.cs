namespace TodoGraph.Api.OpenCode;

/// <summary>Writing policy shared by every TodoGraph agent that can ask a human through Inbox.</summary>
public static class InboxQuestionInstructions
{
    public const string Content = """
        TodoGraph Inbox question writing policy (applies to every human-facing question):
        You, the agent asking the question, are responsible for its wording and Markdown BEFORE sending it.
        If you delegate to an agent that may ask the human questions, include this writing policy in its instructions.
        Proofread and correct grammar, punctuation and unclear phrasing in the user's language. Remove repetition
        and split dense prose into short paragraphs. Preserve the exact meaning, verified facts, uncertainty,
        alternatives, scope, permissions and mandatory approval checks; never invent evidence or imply human consent.
        Make each question self-contained: briefly explain the relevant context, then ask the concrete decision needed.
        Use readable Markdown INSIDE the question text: blank lines between paragraphs, **bold** for meaningful
        labels or the actual question, bullet/numbered lists on separate lines for multiple points or alternatives,
        and `inline code` for paths, commands and identifiers. Do not bury a numbered list inside one long paragraph.
        Use only the structure needed: a simple question may remain one short paragraph. No raw HTML or enclosing code fence.
        Keep headers and selectable option labels/descriptions short plain text; preserve the actual answer choices
        in the structured options when that channel supports them. Formatting is not permission to change the question channel
        or replace a configured approval action with an ordinary answer.
        Before sending, check that context, alternatives and the requested answer are easy to distinguish and that
        proofreading has not changed constraints or certainty. Apply this to question-tool question fields, Stage
        userPrompt. In JSON, escape newlines inside string values and
        keep the required outer JSON object valid; Markdown is content, not a wrapper around the response.
        """;
}

# Read-only run: opt-in supervised failure cleanup

Owner: platform **SessionManagement**, through `ModuleContracts.Sessions.IReadOnlyChatRuns`.
Plugins must not interrupt native sessions directly or add a provider fallback.
This is an internal lifecycle extension: no UI, new session creation, permission
grant, model fallback, resume, or replacement input.

`ReadOnlyChatRunRequest.InterruptOnFailure` is a non-positional `init` option,
default **false**, preserving existing consumers. A trusted consumer opts in on
both first submission and recovery when its workflow needs to stop its addressed
work before a failed `RunAsync` returns. It still supplies the historical
InstructionKey/Instructions/InputId/Context byte-for-byte, registered ChatId,
original directory/model/variant and existing `MaySubmit` durable-intent rules.
Model accepts up to256 characters and variant up to128, matching former repository
review inputs; the next lengths are rejected before native connection.

With opt-in, failure/cancellation/timeout triggers one awaited
`POST .../interrupt?resume=false` only after:

- a complete validated history/queue read returned the exact addressed own input;
  or
- `beforeSubmit` succeeded and the sole prompt POST was about to start. Admission
  is then uncertain even if its response is lost or the caller cancels.

Invalid arguments, early guard failure, missing/moved registration, failed
`beforeSubmit`, missing recovery input and a partial/foreign context read do not
establish ownership. A successful existing answer returns without interruption.
The service never generates a replacement InputId or submits on `MaySubmit=false`.

Cleanup uses the captured registered native connection with an independent
15-second cancellation budget, even when the caller token is already canceled.
It rechecks the registered directory, captured native identity/directory, exact
permissions, canonical instructions/model, and full addressed history/queue before
interrupting. If only previously observed input (not uncertain admission) grants
ownership, the input must still be present. Changed/foreign/unavailable context
refuses interruption rather than stopping arbitrary work. No permissions are
self-granted and no second connection/provider is selected.

The network response is awaited inside SessionManagement; a held response holds
failed `RunAsync` completion. Cleanup failure/refusal/timeout is traced using only
its exception type, never provider response bodies, credentials or native IDs.
The original exception is rethrown unchanged. Thus failed cleanup is **not** proof
that native work stopped: a consumer must retain original identifiers/intents for
reconciliation, not retry input. Existing supervised read-tool bridge disposal
and deny-all permission revocation remain in `finally`; no fire-and-forget tasks.

Focused verification and limitations: `tests/ReadOnlyChatCleanupSmoke/README.md`.
Implementation session deliberately ran no build/test/deploy; parent verification
and publication must establish runtime availability before claiming readiness.

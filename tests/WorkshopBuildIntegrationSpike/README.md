# Workshop source integration: solution serializer experiment

This is a data-only experiment for the agreed host-managed source integration,
not a usable registration tool or permission to install/activate anything.
The production solution is read but never written. An owned project with a hook
checks that editing solution metadata does not evaluate MSBuild. This does not
make that project safe to compile; a production registrar still needs validation,
exact approval, coordinated writes/CAS, durable recovery and UI/agent integration.

The Microsoft MIT-licensed SolutionPersistence package is also used by the new
internal API proposal builder. No public agent/API contract or automatic write
path has been added by that builder. The internal journal is tested here on owned
copies only; it is not yet wired into workshop source writes or human consent UI.

`PlanChecks.cs` checks exact owner/path/revisions, unchanged neighboring project
configuration, approval fingerprint isolation and unsupported XML/build inputs.
`JournalChecks.cs` checks proposal/replay, denied/stale answers, metadata-before-
source order, partial intent/reopen/read-only reconciliation/separate repair,
lost acknowledgement, between-phase edits and a genuinely held lock handle.
Answers are owned AInbox contract data, not live human requests or Telegram.

`ProcessChecks.cs` builds and starts the fixed trusted CLI as a real dotnet child
on an owned source root. It checks four fresh parent authority permits and
revocation before any metadata/source write. Its constructor-only fixture seam
requires the outer real verification lock plus an owned fake-root lock; it does
not prove the production FIFO/AInbox/UI end-to-end path. No fixture package is
installed or activated. Missing/unknown execution results must not be replayed.

`WriteChecks.cs` exercises the actual `WorkshopFileTools.WriteAsync` interceptor
with the real trusted child and an owned `IInboxTextRequests` double. It covers
source/inventory absence before consent, full plan before publish acknowledgement,
released input gate, concurrent exact replay, cross-turn fences, refusal/deferral/
cancellation, Stop, unavailable/unknown publication and changed source. The new
production callback and inline UI/recovery actions are not connected by this
backend stage; this fixture is not live AInbox/native/browser/installed evidence.

From the repository root:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command 'dotnet run --project tests/WorkshopBuildIntegrationSpike'
```

Evidence is saved under `artifacts/workshop-build-integration/<id>/`.

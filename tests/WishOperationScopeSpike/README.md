# ITR-003: Windows named Job, no kill-on-close — research only

Owner: wish29 parent `ses_d770f2c31ffeOFwQWT6kozET9F`.
Baseline: `7b804f6febad513288a64c24df651ccfc71c724a`.
Child verifier: `wish29-scope-spike-4c9e72`. No production behavior changed.
Requires Windows and PowerShell 7.5+ (including `ConvertFrom-Json -DateKind String`).
Uses framework Add-Type/PInvoke only; no packages, restore, installation, UI or dependencies.

## Correction round 1 — final changed-runner verification

Reviewer `ses_d76e783a3ffeKKeVoOsnlGcyXh` identified that the old delegated
pre-crash check (`leaf -notin pids`) also accepted missing/empty observations.
It now uses a tiny local predicate requiring **state members AND original root PID
present AND leaf PID absent**. The runner also explicitly checks the successful
CIM result's ProcessId against the PID in the own leaf identity file.

One target run of the changed runner completed, receipt
`b29c61742bdc45db8d6310180eacb4b7`, **Completed/0**. Exact command (CWD below):

```powershell
pwsh -NoProfile -File scripts/invoke-verify.ps1 -SessionId wish29-scope-spike-4c9e72 -Command 'pwsh -NoProfile -File tests/WishOperationScopeSpike/Run.ps1 -Evidence artifacts/wish29-scope-spike-4c9e72-correction1' *> artifacts/wish29-scope-spike-4c9e72-correction1-wrapper.log
```

`predicate-tests.json` records five passing predicate tests: members/root-present/
leaf-absent => true; missing and empty (even with a synthetic root PID), members/
root-absent, and members/leaf-present => false. These execute before worker creation.
Actual delegated pre-crash JSON was `state=members`, `pids=[79384]`; original root
PID was 79384. CIM ProcessId and own leaf PID were both 104336, absent from that Job.
Both inherited+nested and delegated scenarios completed; after root crash each
named Job was missing/error 2 while its exact leaf identity still matched.
Leaf release gates completed. The negative recovery conclusion is unchanged.

Final evidence: `artifacts/wish29-scope-spike-4c9e72-correction1/`, including the
predicate tests and all scenario snapshots. Stdout/stderr are in the wrapper log
above; original receipt is in `artifacts/build-test.lock.operations/`.
Test writing finished before this run; only this README and generated review
snapshots changed afterwards. No production changes or future custodian were added.

The tester's previous-revision receipt `6b6bdc5f65db463a8d46980f492fd09e` was read
and confirmed Completed/0 before this new run, not retried. That run and all earlier
receipts/evidence remain intact. Historical results below are retained, not replaced.

## Earlier result (2026-12-18, r4 actual Windows run)

**The initial recovery hypothesis failed.** With no surviving user handle, the fresh
observer could NOT reopen either named Job after root death: `OpenJobObjectW`
returned error **2**, while the exact own leaf PID + UTC start-time still matched.
Do not confuse the documented object lifetime with recoverability of its name.
The experiment establishes the observations below, not the kernel's internal reason.

| Observation | Actual result |
| --- | --- |
| Root creates unique name, second Create while handle is open | ERROR_ALREADY_EXISTS 183 |
| Extended limit flags | 0; no KILL_ON_JOB_CLOSE or breakaway flags |
| Root assigned before bridge/leaf creation | Both outer and nested Job contain root 70088 and leaf 58944 |
| Bridge 101088 exits before crash | Exact identity absent |
| Kill only own root 70088 | Completed; no tree termination |
| Fresh, separate observer after crash, outer and nested Jobs | Both missing/error 2; leaf 58944 still alive by exact identity |
| Leaf release gate | Leaf exits itself; both fresh observers then report missing/error 2 |
| Separate external delegation via Win32_Process.Create | ReturnValue 0; leaf 52160 not a member even before root 27876 dies |
| Delegated leaf after root death | Job missing/error 2, delegated leaf alive by exact identity |
| Delegated leaf release gate | Leaf exits itself; fresh observer reports missing/error 2 |

Root/leaf handles use normal default non-inheritance. Job membership inheritance is
distinct from inheritance of a user Job handle. The observer has only QUERY access,
closes every successfully opened handle, and never creates a missing Job.
The helper uses a bounded 64-PID query and fails on truncation or non-missing errors.
Leaf has a 100-second fallback deadline; normal exit is via its own release file.
Processes are only own inert fixture workers, with bounded waits and identity checks;
cleanup writes release, then uses only own process objects/exact identities if needed.
No foreign process, receipt, registry entry, dispatcher or native session was changed.

The runner's PASS means **the experiment completed and recorded its outcome**;
it does not mean recovery-by-name passed. After r4, the diagnostic assertion label
was clarified; correction round 1 above subsequently strengthened the delegated
pre-crash predicate and verified the changed runner with a new operation.

## Executed commands and original receipts

CWD for all commands: `D:\Projects\boy-scout-wish-000029`.
Each command was executed once, synchronously, with stdout/stderr redirected to its
matching `artifacts/<evidence-name>-wrapper.log`. All prior evidence was retained.

```powershell
pwsh -NoProfile -File scripts/invoke-verify.ps1 -SessionId wish29-scope-spike-4c9e72 -Command 'pwsh -NoProfile -File tests/WishOperationScopeSpike/Run.ps1 -Evidence artifacts/wish29-scope-spike-4c9e72'
pwsh -NoProfile -File scripts/invoke-verify.ps1 -SessionId wish29-scope-spike-4c9e72 -Command 'pwsh -NoProfile -File tests/WishOperationScopeSpike/Run.ps1 -Evidence artifacts/wish29-scope-spike-4c9e72-r2'
pwsh -NoProfile -File scripts/invoke-verify.ps1 -SessionId wish29-scope-spike-4c9e72 -Command 'pwsh -NoProfile -File tests/WishOperationScopeSpike/Run.ps1 -Evidence artifacts/wish29-scope-spike-4c9e72-r3'
pwsh -NoProfile -File scripts/invoke-verify.ps1 -SessionId wish29-scope-spike-4c9e72 -Command 'pwsh -NoProfile -File tests/WishOperationScopeSpike/Run.ps1 -Evidence artifacts/wish29-scope-spike-4c9e72-r4'
```

| Original requestId | Recorded phase/exit | Meaning |
| --- | --- | --- |
| e2a9cb98d77547a3979bcb0085c18699 | Failed/1 | Test helper Flags query used wrong structure size; root failed before descendants, finally closed handles. Error: `Исключение при вызове "Flags" с аргументами "1": "Длина выданной программой команды слишком велика."`; runner timed out waiting for root.json. Fixed exact native size (144 on tested x64; 112 branch untested). |
| 1f0ee42744e94762b21038c62ce3730c | Failed/1 | `ASSERT: own root identity matches before crash`. PowerShell JSON timestamp was DateTime, not string (type independently observed). Cleanup released leaf, killed only own root; leaf later absent. Fixed DateKind String. |
| 526f60be3dff4fbe890311f38db4f4d7 | Failed/1 | `ASSERT: orphan leaf recovered by named Job (not PID ancestry)`. Fresh observer reported missing/error 2. Cleanup released leaf. Replaced assumed hypothesis with evidence collection and added pre-crash membership snapshots. |
| ab5d523730cc4c8da4a78ab709cc2ecc | Completed/0 | Both inherited+nested and external-delegation scenarios completed. Recovery hypothesis negative, not containment success. |

Receipts: `artifacts/build-test.lock.operations/<requestId>.json`.
Their terminal phases/exit codes were read before starting a subsequent wrapper;
no unknown operation was retried, no completed parent checks were repeated.
The receipt's legacy owner Unconfirmed field is not a claim about process containment.

Evidence: `artifacts/wish29-scope-spike-4c9e72-r4/` contains operation.json,
results.json and inherited/delegated directories. Each contains root/leaf identity,
before-crash, after-crash, live-leaf-after-crash and after-release snapshots;
inherited also contains bridge and nested snapshots; delegated contains CIM result.
Earlier failed runs and error files are in the sibling directories without/with r2/r3.
Post-run exact PID checks found final roots/leaves absent; missing-PID Get-Process
produced no objects (that read-only shell command itself returned 1, not a test failure).

For a future intentional run, choose a **new** evidence directory and use invoke-verify
with the caller's own stable SessionId. Reusing an existing evidence directory fails
before spawning workers. Do not retry an uncertain wrapper under a new ID: inspect
the original receipt/status first. A normal completed run leaves no live fixture worker;
on interruption the leaf's deadline bounds its lifetime. Evidence is not deleted.

## Applicability and minimum proposed future boundary (not implemented)

1. A persisted name and PID snapshot alone are **insufficient** for crash recovery.
   A future scoped design would need an explicitly owned, independently surviving
   handle custodian with authenticated identity/generation and controlled lifecycle,
   plus assignment-before-execution handshake. Its own crash must remain Unknown.
   Retaining such a custodian handle across wrapper crash was **not tested here**.
2. Even a queryable empty Job would only describe its contained execution domain.
   Win32_Process.Create is an actual counterexample to arbitrary-command containment.
   Service/build-server delegation and durable queued work need separate owner receipts
   or an explicitly restricted command contract, not claims based on Job emptiness.
3. Keep `job missing`, `query denied/error`, `queryable empty`, `members present`,
   command outcome and permission to release the queue guard separate. Missing is
   not positive evidence of quiescence. Never recreate the named Job to infer history.
4. No production stop semantics, KILL_ON_JOB_CLOSE, public contracts, automatic
   reconciliation or permissions should change based on this spike alone.

Not tested: positive empty-but-open Job state, observer custody after last root handle,
wrapper/server restart, reboot, ACL denial/cross-session access, hostile breakaway,
arbitrary commands, external services/build servers, native WindowsApplicationProcess,
32-bit layout branch, UI, production guard release. No claim of complete scope proof.

References read: Microsoft Learn Job Objects and CreateJobObjectW. CreateJobObjectW
documents that destruction requires last handle closure and associated processes
exiting; this does not establish that OpenJobObject can recover the name in this case.
https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects
https://learn.microsoft.com/en-us/windows/win32/api/jobapi2/nf-jobapi2-createjobobjectw

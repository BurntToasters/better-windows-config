# Contract: Security Policy engine (`Bwc.SecurityPolicy`)

Status: approved design contract, implemented in 0.4.0 and proven by the elevated live-save run
and both x64 gates on commit `8a6b7a3`. The classic `secpol.msc` comparison is still open, so
the provider APIs below remain requirements, not claims of classic parity. The
[failure-mode inventory](../failure-modes/secpol.md) lists the ways each family can fail; add a row
there before a change to the engine or the UI. The [parity inventory](../parity/secpol-inventory.md) is the authority for
which locally reachable classic behaviors are in scope. Until its captures are complete, every
listed behavior remains pending and no tree or row count is assumed.

## Product boundary

0.4.0 adds a standalone `BwcSecpol.exe` application head in `src/Bwc.Secpol.App`, a
`Bwc.Secpol` view project, and a `Bwc.SecurityPolicy` engine. The view uses BWC themes and
Windows-native pickers where classic uses a picker. The engine owns native security-policy
reads, validation, writes and readback. The view owns navigation, presentation, confirmation,
resource strings and translating typed outcomes into dialogs.

The target is the locally reachable behavior of the classic Local Security Policy console
(`secpol.msc`) on the reference machine. Candidate families include account and lockout
policies, basic and advanced audit policy, global access auditing, user rights, security
options, Windows Firewall and connection security, legacy IP security policies, Software
Restriction Policies, AppLocker, Network List Manager Policies, Public Key Policies, and
visible wired or wireless policy extensions. The inventory capture decides which nodes are
actually present and reachable. It may add discovered nodes or mark absent candidates out of
scope. It must not infer unobserved behavior from a similarly named Windows API.

`Bwc.Gpo` remains the only direct writer of Group Policy files. Where the classic oracle
identifies a security extension as GPO-backed, the security-policy engine may delegate its
authoring through the approved `Bwc.Gpo` API for that extension. That path must preserve
unrelated GPO records, comments, versions and extension registrations. The new engine must
not directly write `GroupPolicy`, `GroupPolicyUsers`, `Registry.pol`, `gpt.ini`,
`comment.cmtx`, or template folders, duplicate a GPO writer, or route a Local Security Policy
edit through the Group Policy editor UI. Other family stores remain owned by their documented
native providers.

## Minimal engine surface

The initial public surface is deliberately local-machine scoped. Remote targets are not
introduced unless classic capture proves they are part of this console's reachable behavior.

```csharp
public interface ISecurityPolicyProvider
{
    SecurityPolicyFamily Family { get; }
    Task<SecurityPolicyFamilySnapshot> ReadAsync(
        SecurityPolicyReadRequest request,
        CancellationToken cancellationToken);
    Task<SecurityPolicyApplyResult> ApplyAsync(
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken);
}
```

`SecurityPolicyReadRequest` identifies the local machine and requested family. A provider
rejects unsupported targets before native dispatch. `SecurityPolicyFamilySnapshot` is an
immutable result for one family and includes its stable family ID, the entries it could read,
its observation time, a revision token for stale-edit detection, and typed per-entry read
outcomes. A failure for one family or entry must not erase successful snapshots from another.

Each entry has a stable machine-facing ID, a localized display label supplied by the view's
resource map, the value type and constraints, and distinct configured and effective fields.
The value union is small and typed: Boolean, bounded integer or duration (including an explicit
indefinite duration), string, selected enum value, ordered SID/principal collection, and
family-owned rule or certificate reference. A missing
configured value is distinct from an explicitly configured default, false value, empty
collection, or an effective value that cannot be read. Effective values carry an explicit
availability state (`Available`, `Unknown`, `Denied`, or `NotApplicable`) and never fall back
to configured values silently. Unknown or unsupported native values remain visible as typed
read outcomes and are not coerced into a nearby supported value. Unknown constraints are distinct
from unconstrained values and do not authorize an edit.

`SecurityPolicyChangeSet` contains only explicit user edits, keyed by stable entry ID, with
the snapshot revision from which they were made. It does not serialize a whole machine
snapshot as an implicit replacement. Before the first write, the engine validates the entire
change set against its native constraints and rechecks that the target and revision still
match. A stale or invalid set is refused without a native write. After applying, the provider
reads the affected configured and effective values again and returns those snapshots with the
list of operations that reached Windows.

`SecurityPolicyApplyResult` distinguishes complete success, no-op, validation refusal,
stale revision, cancellation, access denial and partial failure. A partial result names the
family, operation and entries that may already have changed. Providers return
`SecurityPolicyException` for native failures with the family, operation, entry ID when
known, and original Win32, HRESULT or provider code. Error messages and diagnostics must not
contain credential material or unredacted private key data.

## Reads, writes and operating-system authority

Production uses real Windows APIs and the current process token. It does not enable a fake
backend, silently elevate, or retry a failed call under another identity. A required Windows
privilege is either available to the current token or the operation returns the original
access failure. If an implementation must adjust a privilege for one call, it must restore
the prior token state in a `finally` path and report failure to restore it.

Configured state and effective state are separate observations. A setting supplied by a
domain policy, a higher-precedence store or a service runtime is never presented as a local
configured value. The engine reports conflicts, precedence and unavailable effective data
only where the provider can establish them; otherwise it reports `Unknown`. Opening a view,
enumerating a family, cancelling a read, or failing to read an unrelated family never writes
policy.

An operation checks cancellation before native dispatch and at documented safe boundaries
between independent calls. Native writes that Windows has accepted are not described as
rolled back by cancellation. A multi-step operation reports completed steps and possible
remaining changes. Readback failure after a successful write is a partial outcome, not a
success result. No provider may claim atomicity for a native API or sequence that is not
atomic.

## E2E seams and reversible live interop

Fixture providers and fixture selection are compiled only into the E2E flavor. The shipping
build contains no fixture provider, environment switch, fake fallback or public factory that
can select one. A malformed or missing fixture input fails closed: it exposes no seeded
machine state and permits no writes. Fixture journals record complete operations without
secrets; if a journal append fails, that fixture operation does not execute.

Live E2E coverage uses the shipping provider through the existing elevated runner. The runner
must remain opt-in and every live write requires the explicit real-save marker used by the
existing harness. The runner task stays disabled between runs. Marker presence is a harness
prerequisite, not a statement about user authorization.
Before each live family case, capture an independent
snapshot of every object the case can touch, recording both original presence and original
value or bytes. Restore each family independently, then prove restoration by rereading the
native state and comparing it with the saved snapshot, including absence of objects that were
absent at start. A successful restore call without that independent comparison is not restore
proof. A failed case or failed restore keeps its failure artifact and fails the run.

Live cases may touch only the entries they own and can restore. They must not clear a family,
replace an entire policy store, alter an unrelated extension, or use a broad reset command as
cleanup. The machine-state outcome artifact records per-family snapshot, attempted edits,
write outcomes, restore actions, final comparisons, and any differences. Preserve the existing
FlaUI process mutex and per-run outcome-artifact pattern so another test cannot use the same
desktop at once and every assertion has a repeatable result file.

## Shipping behavior and verification

The standalone head uses the standard BWC shell, theme, navigation and resource conventions.
Windows file and certificate pickers are system dialogs and retain their normal Windows
ownership, cancellation and error behavior. The application must not make a pending change
permanent merely because a picker was opened or cancelled. Family-specific parity claims are
made only from the captures linked by the inventory and audit.

Acceptance requires two complete x64 gates on the same clean commit, installer coverage for
old layouts, upgrades and rollback, elevated shipping-provider edits with independent
per-family restoration proof, and a manual walkthrough of the shipping UI. ARM64
cross-publishing is not native ARM64 verification. Native ARM64, Windows 10, and domain-joined
behavior remain separate gaps until run and recorded.

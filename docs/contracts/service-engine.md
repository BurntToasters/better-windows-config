# Service Control Manager contract

The Services console uses one `IServiceManager` per selected computer. The engine in
`Bwc.Scm` targets .NET on Windows. The WinUI view in `Bwc.Services` owns display strings,
selection, and confirmation. It runs synchronous engine calls on a worker thread and
applies the results on its dispatcher. Closing the view or changing computer cancels
pending work. Results belong to the computer and request that produced them.

## Service records and errors

The service name identifies a service within its computer. The display name is for the UI.
Enumeration returns snapshots of Win32 services and excludes kernel and file-system drivers.
Status includes state, accepted controls, checkpoint, wait
hint, and exit codes. Configuration includes the executable path, account, dependencies,
description, start mode, delayed start, and trigger information. Recovery configuration
preserves the ordered actions, reset period, command, reboot message, and failure flag.
Callers request configuration for a selected service independently of enumeration.
An inaccessible service must not prevent browsing the remaining services.

A failed SCM call raises `ScmException` with the original Win32 error code and operation.
The UI formats the message. Start, stop, pause and resume poll for the requested state until it is
reached or 125 seconds have passed (error 1053). The wait hint sets only the poll interval, because
many services give none and never move their checkpoint. A restart is a stop and a start, each with
its own limit. Cancellation ends polling. It cannot recall a control that Windows already accepted.
Microsoft documents the limit for a stop from the classic console; the limit of classic for the other
operations is open (oracle BEH-001). Verify the command enablement matrix against oracle TOOL-001.

A service can end while it should start, pause or resume. `ScmException.Exit` then holds both exit
codes, and `Exit.EndedNormally` tells a service that had nothing to do from a failure. `Exit` is null
for every other error, also for a 1062 that comes from the control itself.

`EnsureStopped` stops a service, waits for one that is already stopping and accepts one that is
stopped. `WaitForStableStatus` waits for the end of a pending state and sends nothing. Both have the
same limit. `GetDependents` lists direct and indirect dependents by display name. That is not a stop
order; the caller derives the order from the dependencies in the configuration.

## Write policy

Every mutation goes through `ServiceManager` and its write policy before native dispatch.
Shipping calls run with the caller's Windows permissions. A denied operation returns its
own error. DenyAll refuses every write. The E2E sandbox accepts only local services owned
by its current run and refuses granting account rights. Only the native writer may issue
SCM mutations. Account passwords must never enter settings, errors, test seeds, or journals.
`CanChangeConfiguration` asks Windows for the access and writes nothing. It is not a write policy: a
page uses it to show a service read-only, and the write itself can still be refused.

An account change distinguishes an unspecified password from an empty password through
`PasswordIsSpecified`. False means that the existing password is unchanged; an explicitly empty
value means no password. Managed and virtual service accounts require a null native password.
Windows also accepts an unspecified password for a new account. It stores an account of the computer
itself as `.\name`, so the engine compares the stored account by name and then by SID. An account that
Windows runs without its own logon right (LocalSystem, LocalService, NetworkService and virtual
accounts) is recognized by `ServiceAccounts.NeedsLogonRight`. A start mode that is written again
leaves the delayed flag alone, which Windows keeps and ignores for a service that is not Automatic.
Native recovery action type 4 is retained as `OwnRestart` when it is read from Windows and is not a
selectable new UI action.

## Verification

The E2E flavor reads a fake service database from `BWC_E2E_SCM_FAKE` and records calls
in the JSON-lines file selected by `BWC_E2E_SCM_JOURNAL`. A malformed seed opens an empty,
deny-all fake. Ship excludes both seams. Section I of
[the failure modes](../failure-modes/scm-engine.md) lists the seed options for services that are slow,
silent, refused or change by themselves. The fake-backed GUI tests record the order of service
operations, including a restart across several dependents. On failure or cancellation, the UI
reports that some services may remain stopped. The elevated test fixture verifies ownership
before cleanup. The live contract tests passed
in an elevated run on Windows 11 x64 on 2026-12-21 (7 of 7). The tests added after it, for a service
without a wait hint, for one that reports late and for `EnsureStopped`, have not run there yet. The
shipping GUI comparison matched all 298
service rows on the x64 development machine and verified unchanged service configuration hashes
after opening General, Log On, Recovery and Dependencies for Windows Event Log and closing
Properties with Cancel. All 799 service configuration hashes matched.
The [parity audit](../parity/services-audit.md) links the checks to the classic console behaviors.

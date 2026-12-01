# Services scaffold failure modes

This scaffold starts the Services tool, shows the local console root and enumerates service names. It does not expose
service controls or configuration editing. The list is populated asynchronously so a slow or unavailable Service Control
Manager cannot block the window from painting.

| Failure | Detection or containment |
| --- | --- |
| The wrong app identity is assigned, or it is set after a window has already been created. | Set `BetterWindowsConfig.Services` before constructing the window. The E2E run checks the process AUMID. |
| The ship manifest asks for elevation unnecessarily, or the E2E manifest allows an elevation prompt. | Ship uses `highestAvailable`; E2E uses `asInvoker`. The E2E process runner also forces `RunAsInvoker`. |
| Service enumeration blocks the UI thread or prevents the window from appearing. | Run enumeration on a worker task, pass a cancellation token, and keep the root visible while loading. |
| A stale asynchronous enumeration updates a closed or superseded view. | Cancel the view's enumeration when it unloads and check cancellation before applying results on the UI thread. |
| The E2E build accidentally reads the host SCM instead of the seeded fake. | E2E launch supplies seed and journal paths. The test asserts the UI names match the seed and that the journal contains only the read-only enumeration call. |
| The fake seed is missing, malformed, or the fake backend refuses enumeration. | The fake manager fails closed with no services and no write policy. The E2E test validates the expected seeded names and journal, so an invalid seed cannot pass as an empty successful fixture. Native enumeration errors are shown in the result pane. |
| An accidental service write occurs during the run. | The scaffold exposes no write actions. `ScmGuard` hashes the service-name set; root values `Type`, `Start`, `ErrorControl`, `ImagePath`, `Group`, `Tag`, `DependOnGroup`, `DependOnService`, `ObjectName`, `DisplayName`, `DelayedAutoStart`, `Description`, `FailureActions`, `FailureActionsOnNonCrashFailures`, `ServiceSidType`, `RequiredPrivileges`, `LaunchProtected`, `PreferredNode`, and `PreshutdownTimeout`; and every value and key in each service's `TriggerInfo` subtree. It reads the 64-bit `HKLM\SYSTEM\CurrentControlSet\Services` view, hashes each value's registry kind and data, and excludes ACL, vendor, and runtime subtrees. A changed field or incomplete covered snapshot fails the `scm.guard` check in the repeatable E2E result artifact. |
| Access to a covered service configuration field is denied or the field changes while it is read. | `ScmGuard` records an incomplete snapshot and fails. The artifact identifies the service and field whose access could not be confirmed, without reporting its data; incomplete reads are never treated as unchanged. |
| Guard diagnostics leak service configuration or credentials. | The guard keeps field hashes in memory and reports service names, field names, counts, and digests only. It does not print registry value data. SCM exception and journal logs omit passwords and configuration values. |
| Window placement is not saved, malformed settings prevent launch, or settings touch the user's normal profile during E2E. | Load malformed or missing settings as defaults, save usable bounds under `BWC_DATA_ROOT`, and verify the saved bounds in the E2E artifact. |
| Service names are replaced with placeholders in the shipping tool. | Ship flavor always uses the native Service Control Manager; only E2E selects the fake from its injected seed. |

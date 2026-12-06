# Legacy IP Security Policies failure modes

Scope: the local Legacy IP Security Policies page and its read-only provider. The reference
capture observed the `Local Store`, then `netsh ipsec static show policy all` reported
`ERR IPsec[05073] : Unable to open Policy Store` with process exit code 0. The ordinary token
could read the IPSec parent registry key but received `0x8013150A` opening its `Policy` and
`Policy\\Local` children. The classic list showed zero accessible rows; its native item count
is unknown. These are access observations, not proof that the store is empty.

## J1–J6

- **J1. A successful process exit is treated as a successful enumeration.** `netsh` can print
  the IPsec 05073 diagnostic and still exit 0. Inspect both output streams, preserve the native
  diagnostic, and report enumeration denied or failed rather than an empty list.
- **J2. The provider reads or reports the wrong store.** Verify the documented static IPsec
  command identifies the Local Store before using its result. A missing, ambiguous, or remote
  store identity is not a local snapshot.
- **J3. Command launch, timeout, or cancellation becomes no policies.** Resolve the inbox
  `netsh.exe` under System32, pass fixed arguments without a shell, bound execution, and retain
  typed launch/timeout/cancellation outcomes. Never retry as another user or elevate.
- **J4. A readable parent key is taken as proof of absent child policy.** The parent key was
  readable while its policy children were denied. Preserve the HRESULT and path for each
  attempt. Denial is neither absence nor an empty configured store.
- **J5. Output shape is guessed or partially parsed.** Unknown text, localization, policy
  fields, assignments, and timestamps remain unsupported or unknown. Do not synthesize rows or
  drop a partially understood policy as if it were absent.
- **J6. A reader grows into an unverified writer.** Keep this provider read-only. Do not infer
  a native or registry editing schema, change IPsec policy, alter services, or refresh policy
  during reads. Properties remain unavailable until elevated native properties capture proves
  the classic behavior and data model.

## E2E acceptance

Under the ordinary token, compare the provider result with a separate invocation of the
documented System32 `netsh ipsec static show store` and `show policy all` commands. Confirm the
Local Store identity and the IPsec 05073 open-store diagnostic despite exit 0. Corroborate an
access-denied classification with the observed HKLM64 child-key HRESULT; otherwise retain a
failed or unknown status. The test must reject an `Available(empty)` result. Exercise the navigation page and its
`Name`, `Description`, `Policy Assigned`, and `Last Modified Time` headers without asserting an
unknown native item count. Preserve a per-run artifact with commands, exit codes, classified
status and machine-guard results; omit policy names, details and raw output. Verify reads do not
write files, change registry state, invoke policy refresh, or start/stop services.

## Implemented reader boundary

The provider runs only `System32\netsh.exe` with the fixed local `ipsec static show store`
and `ipsec static show policy all` arguments. A successful exit code alone is not an
enumeration result. IPsec 05073 is classified as denied only when the read-only HKLM64
`SOFTWARE\Policies\Microsoft\Windows\IPSec\Policy` or `Policy\Local` probe independently
returns an access-denied HRESULT. The output is not parsed into policy records. A different,
localized, or otherwise unrecognized successful output remains `Unknown` or `Unsupported`;
the page marks policy rows unavailable instead of asserting the store is empty.

The visible `Local Store` row is a source-status row, not a legacy policy. Its description says
enumeration is unavailable, while assignment and last-modified fields stay `Unknown`. The
provider exposes no editor or write path. This page does not claim that native policy rows,
assignments, descriptions, or timestamps were read; those details remain pending an authorized
native properties capture.

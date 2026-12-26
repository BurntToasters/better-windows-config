# Network List Manager failure modes

This inventory is written before the provider and page implementation.

1. **Runtime data masquerades as policy.** `INetworkListManager` describes current
   networks, not the local GPO policy rows. Keep those sources separately labeled;
   report the local policy inventory as unknown until a native reader is verified.
2. **An empty accessible list is treated as zero policy rows.** The classic page's
   row count was not established by UI Automation. Do not infer an empty local
   policy list from a failed, inaccessible, or empty runtime enumeration.
3. **A COM failure looks like an empty result.** Preserve the operation and HRESULT
   for manager creation, enumeration, network properties, and property-bag reads.
4. **Native value types are silently coerced.** `IPropertyBag.Read(out object)` can
   convert both `VT_UI4` and `VT_UINT` to `UInt32`, and can collapse `VT_NULL` and
   `VT_EMPTY`. Read the raw VARIANT type before interpretation, accept only the
   documented `VT_UINT` class and `VT_BOOL` flags, retain exact unexpected types,
   and call `VariantClear` on every path.
5. **Category or class values are guessed.** Map only documented category/class
   constants; retain unknown numeric values in the displayed diagnostic.
6. **Enumeration duplicates, omits identity, or truncates networks.** Handle
   `S_FALSE` with zero fetched entries as normal completion, reject malformed
   fetched counts, require a nonempty unique GUID for stable identity, and keep
   that identity separate from the display name.
7. **COM references or initialization leak across refreshes.** Balance successful
   `CoInitializeEx`, release manager/enumerator/network/property-bag references,
   and honor cancellation before and during enumeration.
8. **A read-only page can mutate machine state.** Reject every apply/remove request
   with a typed unsupported-value result; never call `SetCategory`, `SetName`, or
   `SetDescription`.
9. **Column headers appear before the asynchronous provider snapshot.** Wait for a
   terminal runtime count or enumeration error and the explicit local-policy
   inventory status before reading rows or cells in the UI fixture.
10. **A deterministic fixture masks a missing production page route.** Add a
    `ShippingReadOnly` no-fixture GUI case that compares the packaged view's
    runtime count and at least one name/description with an independent Network
    List Manager COM read, while requiring unknown local-policy inventory and
    disabled Properties.

## E2E cases to add before implementation

- A deterministic E2E provider fixture returns a named runtime network, its
  description/category/connectivity/class and all eight false property-bag flags,
  while local policy inventory remains unknown.
- The UI shows the captured two columns, exposes runtime facts under an explicit
  runtime label, and says the local policy row count is unavailable rather than 0.
- An empty runtime fixture and a failed runtime fixture remain distinct from local
  policy inventory; neither causes an empty-policy claim.
- The actual property decoder preserves exact VARTYPE: `VT_UINT` (23) is accepted
  for network class while `VT_UI4` (19) is unsupported; `VT_NULL` (1) remains
  distinct from `VT_EMPTY` (0). A mismatch retains its safe scalar value and
  observed type, and native VARIANT cleanup occurs on success and failure.
- A `ShippingReadOnly` no-fixture GUI run matches the runtime count and at least
  one name/description with an independent Network List Manager COM observation;
  local policy remains unavailable and Properties remains disabled.
- Properties/apply is unavailable and an attempted provider write is refused
  without writing, even for a valid network-row ID.

## Local machine GPO record-source failure cases

- Runtime NLM results and `Machine\Registry.pol` are different sources. Keep their counts, rows, read states, and deterministic identities separate; the configured record count is never described as the classic Network List Manager page row count.
- A local machine policy file can be absent, present and valid with no matching records, malformed, or unreadable/denied. Preserve these as distinct UI states. In particular, do not convert a missing file or a failed parse/open into a legitimate zero-record snapshot.
- `GpoStore.Open()` reads the local machine source and may also report user-side or other GPO file failures. Project only `Machine.Pol` for this family, never merge User policy, and do not call save, refresh, backup, or any write API.
- A string prefix can capture sibling keys such as `...\SignaturesExtra`. Include only the exact `SOFTWARE\Policies\Microsoft\Windows NT\CurrentVersion\NetworkList\Signatures` key and descendants, with a backslash boundary and ordinal case-insensitive comparison.
- Registry.pol contains arbitrary value types and instruction records. Display known scalar text and integer shapes as raw registry values, classify every `**` name as a directive, and keep binary, unknown types, and malformed known-type data opaque with the original type and bytes. Do not map names or values to Network List Manager semantics.
- Truncating escaped text by UTF-16 code-unit index can split an astral character's surrogate pair or cut an escape token. Build display text in complete Unicode scalar/escape tokens, include a truncation marker within the display bound, and never emit an unpaired surrogate.
- `REG_MULTI_SZ` is a sequence of nonempty null-terminated strings followed by an empty string. Accept the documented empty sequence (`\0`) and conventional `\0\0`; reject a nonempty sequence missing its final terminator and reject any data after the first terminating empty string. Malformed instances remain `Opaque` with original registry type and bytes.
- Instructions at an ancestor key, including `**DeleteKeys`, may affect a descendant. A view limited to parsed model records at or below the Signatures subtree cannot claim that no policy applies or no overrides exist. State the exact source subtree and leave ancestor directives and effective policy uninterpreted.
- A canonical parsed snapshot can be stable while file timestamps, runtime network state, or unrelated GPO files change. Derive its identity deterministically from the local Machine source state and source records only; do not include timestamps, user policy, or runtime enumeration.
- `PolDocument` presents the GpoStore's normalized parsed model and coalesces repeated case-insensitive key/value names, keeping the last data. Call the displayed quantity parsed unique local signature entries under the exact subtree; do not claim an on-disk occurrence count.
- A local-policy row identity derived from its type or data changes whenever the configured value changes, which breaks engine identity across snapshots. Derive the entry identity only from length-framed, case-insensitive registry key and value-name components, and keep content in the snapshot revision; verify a data-only change keeps the entry ID while changing the revision.
- A temporary E2E root accidentally pointing at the machine GroupPolicy folder could reveal live configuration or allow writes. Require the supplied root to be inside the run's isolated data directory using the sandbox GPO policy, seed it before launch, and use only the read-only store `Open()` path.
- Seeding the fixture from the application would rewrite the source on navigation and make a post-launch hash check circular. Build each sandbox input in the test fixture before launching the app; the application-side fixture provider must only open that preseeded root. Compare the source fingerprint and sandbox file tree from before launch through page refresh and a second launch, including malformed input bytes.
- The E2E app writes its own diagnostics and settings beneath the shared run data root. Comparing that entire root can attribute ordinary app-owned log creation to the policy reader. Keep the GPO root and backup directory inside a dedicated fixture subtree, snapshot every entry and file hash there before launch, and preserve whether the subtree itself was absent; do not exclude or ignore paths inside the policy/backup subtree.
- An E2E fixture can pass while the shipping view still reports no local source, or may show the same number while records differ. Verify the no-fixture shipping UI against an independent read of the actual installed Machine Registry.pol, while keeping the native classic row count explicitly unknown.

## Additional E2E cases written before provider/page implementation

- Seed a temporary machine Registry.pol with mixed-case keys beneath the exact Signatures root, a duplicate differently cased name whose last value wins, a record at the root itself, readable string/integer values, a binary/unknown type, deletion and other `**` directives, a sibling `SignaturesExtra` key, and an ancestor `**DeleteKeys` record. The UI must show only parsed unique local signature entries in the exact subtree, label source/type/classification, preserve opaque bytes, and state that ancestor directives/effective policy are not interpreted.
- In the isolated provider fixture, read one signature entry, change only its data with the scoped GPO store, and read it again. The same case-insensitive key/value name must keep its entry ID while the source snapshot revision changes.
- Include a `REG_SZ` with 511 BMP characters followed by an astral character, a valid multi-string, an empty multi-string in both accepted shapes, a nonempty multi-string missing its sequence terminator, and a multi-string with content after its terminator. Verify display text is valid Unicode and within the limit, valid shapes stay readable, malformed shapes are opaque, and the source file hash is unchanged.
- Capture the source SHA-256 and the dedicated policy/backup subtree manifest, including every entry and file hash, before app launch. Compare it after open, refresh, and reopen; the reader must not create, replace, or refresh any GPO file.
- Run four separate isolated UI scenarios: missing Machine\Registry.pol, a valid header-only zero-record file, malformed bytes, and an inaccessible file path. The status and snapshot identity must distinguish each; none may be rendered as the same zero-record result.
- Preserve the existing populated/empty/failed runtime UI cases and require their runtime count/error to stay independent of whichever local source fixture was supplied.
- In a no-fixture ShippingReadOnly GUI run, independently parse the installed Machine Registry.pol and compare parsed model records under the exact subtree with the view. Do not claim a byte-level occurrence count or assert any classic item count from this input-source comparison.

## Network List GUI evidence assertion failure modes

- A UI can render a registry type as both its symbolic name and numeric native ID (for example, `REG_SZ (1)`). Compare the exact typed display for both string and DWORD records, and verify the DWORD's numeric payload instead of accepting only its value classification.
- Registry key comparisons must use the Registry.pol case-insensitive identity rule while preserving the path actually rendered by the UI in the evidence. Keep the full child path assertion, exclude the `SignaturesExtra` sibling, and retain the ancestor-directive caveat.
- A refresh test that waits for a brief `Reading local policy` label can miss the transition and fail even when refresh succeeds; accepting an already terminal status is also not evidence of a fresh read. Change only the test-owned sandbox source, click the real refresh toolbar action, and require an exact changed row/status outcome. Snapshot the sandbox after the test-owned change and verify observation leaves that new source and its complete file manifest unchanged.

## Page texts (0.4.2)

- The page said "classic row count is unknown", showed a snapshot hash, and listed raw names such as
  `NA_NameSetByPolicy=False`. These words mean nothing to a user. The rules above stay, and only their wording is plain:
  the networks of this computer and the saved policy values are two lists with their own count, a source that is missing,
  empty, damaged or refused has its own sentence, and nothing says that no policy applies.
- **A caveat gets lost with the wording.** The status still names the source file, and says that instructions for a parent
  registry key are not shown.
- **A flag that was not read looks like "no".** The description names the parts of a network that a policy set and the parts that
  users cannot change. A part whose flag could not be read is named as unknown. With no such part the text says "nothing".
- **An empty description looks like an error.** A network without a description has no text for it. A description that could not be
  read adds one sentence with the error code.
- **A test can no longer see a new read, because the snapshot hash is gone.** The refresh cases compare the changed row and the
  changed error code. The two launches still compare the complete status text.
- Tests: `SecpolNetworkListTests`. Their old wording was the fault, so the expected texts changed with the page.

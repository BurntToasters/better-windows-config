# GPO store failure modes

Scope: piece E3 of release 0.2.0: `src/Bwc.Gpo/Store`, `src/Bwc.Gpo/Comments`, `src/Bwc.Gpo/Refresh`. It covers every
way the store can damage the machine's real local group policy object (GPO) folder, or report a state that is not on
disk. This page was written before the code. The binding spec is `docs/contracts/policy-engine.md` (sections gpt.ini,
comment.cmtx, save sequence, write policy and E2E seams, read-only detection). The Registry.pol codec is
`docs/failure-modes/gpo-pol.md` and is not repeated here. The static guard is `docs/failure-modes/policy-writer.md`:
inside `src/Bwc.Gpo` the only file that may write is `Store/GpoFileWriter.cs`, and the only file that may name
`RefreshPolicyEx` is `Refresh/PolicyRefresh.cs`. Everything else here builds bytes in memory and hands them to the writer.

The captures of the classic editor (groups A to K) settled the choices below. Each one lives in one named place so a
correction touches one spot:

| Choice | Place | Current value |
| --- | --- | --- |
| Where a missing key is inserted into `gpt.ini` | `GptIniRules.InsertionIndex` | After the last non-blank line of the General section, so a new file holds the lines in the order they are first written (capture `A/User_Enabled`, `A/User_Then_Machine`, `A/Machine_Then_User`; settled, D2). Only the saved side's extension line is added. |
| Extension pair add: group order and tool order inside a group | `GptIniRules.AddPair` | A new `[{CSE}{tool}]` group is inserted in ordinal GUID order; a tool GUID joins an existing group in ordinal order. Existing text is never reordered. |
| When a side holds no setting after a save | `GptIni.BlankExtensionPair`, called by `GpoStore` | An existing extension line of that side keeps its key and its value becomes its kept tail plus one space; a missing line is not added (capture `K/KeyTrailingBackslash_Enable` step 2 and `C/GptIni_PairRemoval`, settled, D4; `A/Machine_CommentOnly`, D11; the tail is shown by `E/Decimal_EdgeValues` steps 2 and 4). |
| Version at 16-bit overflow | `GptIniRules.Bump` | The half goes from 65535 to 1 and the other half is left alone (no carry), as in the captures of C4 and C18. |
| Does a comment-only change bump the version | `GpoStore.SaveLocked` | Yes. A comment-only first save writes `comment.cmtx`, the empty 8-byte `Registry.pol` and `gpt.ini` with the version raised (capture `A/Machine_CommentOnly`, `A/User_CommentOnly`, settled, D3, D10). |
| Shape of a comment entry | `CmtxFormat.WriteComment` | `<comment policyRef="ns0:Name" commentText="$(resource.ns0_Name)"></comment>` under `admTemplate`, and `<string id="ns0_Name">text</string>` in `stringTable`. |
| The first-save rewrite of the namespace list | `CmtxDocument.RestrictNamespacesTo` | The store does not call it. `PolicySave.Save` calls it inside its edit when something changed, so the first save writes one `using` line (capture `A/Machine_Enabled`, `A/User_Enabled`, settled, D5). |
| Refresh call and flags | `PolicyRefresh.cs`, `UserenvPolicyRefresher` | `RefreshPolicyEx(machine, RP_FORCE)` after every save that wrote `Registry.pol` (including the first comment-only save that creates the 8-byte empty `Registry.pol`), for the saved side only. Classic omits `RP_FORCE` (settled by group G `*_Disabled` captures); BWC keeps `RP_FORCE` so a version collision never skips applying. |
| Zero-byte `Registry.pol` | `GpoStore` load | A failure for the side, as classic refuses it as malformed (`D/File_Empty`); a bad header is a failure too; neither is overwritten. |
| Home detection | `GpoAccess.IsHomeEdition` | `EditionID` starts with `Core` (Core, CoreN, CoreSingleLanguage, CoreCountrySpecific). |

## Named files

| File | Role |
| --- | --- |
| `Store/GpoFileWriter.cs` | The only writer. Atomic temp-then-replace, attribute carry-over, backup, prune, line append for the recorder. Every public method asks the write policy first. |
| `Store/IGpoStorePolicy.cs`, `SystemGpoStorePolicy.cs`, `SandboxGpoStorePolicy.cs`, `GpoPathChecks.cs` | GPO root, backup root, lock file path, refresher, and the path check every write passes. |
| `Store/GptIni.cs`, `GptIniRules.cs` | gpt.ini model. In-memory only. |
| `Store/GpoStore.cs` and its snapshot, session and result types | Open, and the save sequence under the write lock file. |
| `Store/GpoFilePairStore.cs`, `GpoFilePairTransaction.cs` | The save sequence and the rollback of a store with one setting file plus gpt.ini: `SecurityTemplates/SecurityTemplateStore.cs` and `AuditPolicies/AdvancedAuditPolicyStore.cs`. |
| `Store/GpoAccess.cs` | Read-only detection. Reads a DACL, writes nothing. |
| `Comments/CmtxDocument.cs`, `CmtxFormat.cs` | comment.cmtx model, parser and the classic serializer. In-memory only. |
| `Refresh/PolicyRefresh.cs` | `IPolicyRefresher`, the real one, and the recorder for the sandbox. |

## A. Writing one file

| ID | Case | Intended behavior |
| --- | --- | --- |
| A1 | The process dies or the machine loses power after the temp file is written and before the replace | The target is untouched (old bytes). A temp file named `<target>.bwc-<hex>.tmp` remains. The next write in that folder deletes every `*.bwc-*.tmp` first (it holds the lock, so no live writer owns one). |
| A2 | The temp file cannot be created (disk full, folder not writable) | Typed failure with path, operation `CreateTemp`, Win32 code. Nothing else changes. |
| A3 | The write or flush fails half way | The temp file is deleted (best effort), the target is untouched, typed failure `Io`. |
| A4 | The replace fails because gpsvc, classic MMC, or an antivirus holds the target open (sharing violation 32, lock violation 33, or 1175, "unable to remove the file to be replaced", which leaves both files as they were) | Retry a bounded number of times (default 5, 50 ms apart), then typed failure `InUse` with the path. The temp file is deleted. The target is untouched. |
| A5 | The target has the read-only attribute | Refuse with `ReadOnlyTarget` before the replace. The attribute is never cleared. The temp file is deleted. A failure in step 3 of the save sequence stops the sequence, so `gpt.ini` is not bumped for a `Registry.pol` that was not written. |
| A6 | The target is hidden or system | Those attributes (and not-content-indexed) are copied to the temp file before the replace, so the new file has the same attributes. Archive is set by the replace as usual. |
| A7 | The target has an explicit ACL | `File.Replace` keeps the replaced file's DACL, so the new file gets the old file's ACL, not the folder default. A new file (no target yet) inherits from the folder. |
| A8 | Temp and target on different volumes | Cannot happen: the temp file is created next to the target, in the same folder. Replace is never a cross-volume copy. A reparse point that moves the folder to another volume is refused by C-group checks (G3). |
| A9 | The target does not exist yet | The temp file is moved into place with no overwrite. If a file appeared in between (another process), the move fails and is reported as `Io` with the path; nothing is replaced. |
| A10 | The folder (`Machine`, `User`, or the GPO root itself) does not exist | The writer creates it (through the write policy, inside the root only). A new folder inherits the parent ACL. Opening a store with these folders missing is normal (empty documents). |
| A11 | Empty content | Written as zero bytes if the caller asks, which classic refuses to open (`D/File_Empty`). The store never asks for it: `Registry.pol` always has at least the header. |
| A12 | A path that is a directory, or a file path with an alternate data stream (`:name`) | Refused by the path check (`PolicyDenied`). |
| A13 | The caller cancels | A write already started finishes. The token is checked before the first write of a save and between loads, never between two files of the same save, because the contract wants each file complete or untouched and the sequence to run to the end once started. |
| A14 | Two threads in one process write the same path | The store serializes saves with the write lock file; the writer itself is not thread safe and documents that. The recorder append takes a lock. |

## B. Backup

| ID | Case | Intended behavior |
| --- | --- | --- |
| B1 | First save of a session | Under the lock, before the first write, the store copies every GPO file that exists (`Machine\Registry.pol`, `Machine\comment.cmtx`, `User\Registry.pol`, `User\comment.cmtx`, `gpt.ini`) into a new folder `yyyyMMdd-HHmmss-fff` (UTC) under the backup root. A session can save both sides, so all five files are copied, not only the side being saved. |
| B2 | A file that does not exist yet | An empty marker file `<relative path>.absent` is written in the backup folder, so a restore can tell "absent" from "forgotten". |
| B3 | Later saves in the same session | No new backup. A session is one `GpoStore` instance. A save that wrote nothing does not count as the first write and makes no backup. |
| B4 | Two backups in the same millisecond | The folder name gets `-1`, `-2`... so no folder is reused. |
| B5 | The backup copy fails (disk full, backup root not writable, source locked) | The save stops before any GPO file is written: typed failure `BackupFailed`. A partial backup folder is left (it is named, so it is visible) and counts toward the 10. The session is not marked as backed up, so the next save retries. |
| B6 | More than 10 backup folders | After a successful backup the writer deletes the oldest folders so that 10 remain. Only folders whose name matches the timestamp pattern are considered; foreign folders and files in the backup root are never touched. A folder whose `-n` suffix does not fit a number is foreign too: BWC cannot have made it, and it must not stop the save. |
| B7 | Pruning fails (a file is open, access denied, the backup root cannot be listed) | The save continues. The failure is reported in `GpoSaveResult.PruneFailure` (path and Win32 code) and never thrown. Backups are an aid; a prune failure must not block policy changes. The two exceptions are security refusals and are thrown: a backup folder chain that is no longer protected (K7), and a write policy that refuses the removal (G1). |
| B8 | A backup folder that is a reparse point | Delete only the link (non-recursive), never its target. |
| B9 | Backup root missing | Created by the writer through the write policy. |
| B10 | Backup root inside the GPO root, or the reverse | The sandbox policy refuses a backup root inside the GPO root (the folder must hold only what classic writes). The system policy cannot overlap. |
| B11 | The prune after a save would delete the backup that this save has just made, because the clock went back or the folder name sorts among the oldest (a future-dated folder left by another tool or a clock change) | The writer never prunes the folder it created last in this writer's `BackupFiles`. The current folder counts toward `keep` and older folders are removed around it, so the save's backup always remains. Test: `GpoStoreWriterTests.PruneBackups_NeverRemovesTheBackupJustMade`. |

## C. gpt.ini

| ID | Case | Intended behavior |
| --- | --- | --- |
| C1 | ANSI code page | The file is handled as single bytes (each byte one char, ISO-8859-1 mapping), so every byte of existing content survives whatever code page the machine uses. Everything BWC adds is ASCII (digits, GUIDs, key names), identical in every ANSI code page. |
| C2 | BOM | A UTF-8 BOM at the start is kept as a prefix and written back. A UTF-16 BOM is `GptIniFormatException`: a save is refused rather than writing ANSI into a UTF-16 file. |
| C3 | CRLF, LF, CR, no final terminator | Every existing line keeps its own terminator. A new line uses the file's first terminator (CRLF when the file has none). When the last line has no terminator and a line is appended, that line gets one first. A new file ends with CRLF like the probe file. |
| C4 | Version overflow past 65535 | A half at 65535 goes to 1, not 0, and the other half is unchanged. No carry into the other side. Settled by `C/Version_FromHighMachine` step 2 and `C/Version_FromHighUser` step 2 (rule change from the earlier wrap to 0). |
| C5 | A user save | Bumps the high 16 bits (+65536). A machine save bumps the low 16 bits (+1). The other half never changes. |
| C6 | Version absent or section absent | Read as 0. On save the line is inserted by `GptIniRules.InsertionIndex`; a missing `[General]` is added at the top. |
| C7 | Version not a decimal uint (`Version=abc`, negative, over 4294967295, empty) | `GptIniFormatException` on save: the store never invents a value for a line it cannot read. Open still succeeds and reports the problem in the snapshot. |
| C8 | Two `Version` lines, two `[General]` sections | The first of each wins for reading and editing. The rest are untouched bytes. |
| C9 | Unknown lines and sections (`[Other]`, comments, blank lines, odd spacing) | Kept byte for byte, in place. Only the value text of an edited line changes (spaces around `=` are kept). |
| C10 | Extension pair for one side | The pair `{35378EAC-683F-11D2-A89A-00C04FBBCFA2}{D02B1F72-...}` (machine) or `{...F73-...}` (user) is added to `gPCMachineExtensionNames` or `gPCUserExtensionNames` when absent. Re-adding does nothing, so there are no duplicates. Compared case-insensitively on the GUID text. |
| C11 | The line has other extension groups (`[{AAAA...}{BBBB...}]`) | Kept as written. The registry group is found by its first GUID. A new group goes before the first group whose GUID is greater, else last (`C/GptIni_ForeignExtensions`). A tool GUID joins an existing registry group in ordinal order. When the pair for a side is removed (`C/GptIni_PairRemoval` steps 2 and 4), only the registry pair leaves its group and foreign groups stay; with no group left the value is the kept tail plus one space (`C/GptIni_PairRemoval`: empty tail, value one space). |
| C12 | The extension line is not a list of bracket groups | `GptIniFormatException` on save. The line is never rewritten. |
| C13 | A side holds no setting after a save | The side's extension line stays with its kept tail plus one space as its value (capture `K/KeyTrailingBackslash_Enable` step 2, settled, D4). A missing line is not added when `Registry.pol` holds no record (capture `A/Machine_CommentOnly`, D11). A line that lists more than the registry pair is left alone; no capture settles it (E6c). |
| C14 | Save with no policy change | `gpt.ini` bytes unchanged, so it is not written. The model reports `HasChanges` by byte comparison. |
| C15 | Machine and User halves of a policy of class Both | A Both policy is edited once per root. Each root is its own save, so each bumps its own half and adds its own pair. The store has no "both" save. |
| C16 | `gpt.ini` absent | Read as a new file. The first save creates it, the extension line first and then `Version` (capture `A/Machine_Enabled`, `A/User_Enabled`). |
| C17 | A very large or binary file | A size cap (1 MiB) applies; over it is `GptIniFormatException`. NUL bytes are kept as ordinary bytes. |
| C18 | Version half at 65535 (GPT-1) | `Bump` takes the half from 65535 to 1 and leaves the other half alone. Settled by `C/Version_FromHighMachine` (machine half 65535, one machine save) and `C/Version_FromHighUser` (user half 65535, `Version=4294901760`, one user save). Both goldens replay byte for byte. |
| C19 | Text after the GUID groups of an extension line (the tail, here spaces) | Kept. Adding a pair writes the groups, sorted as in C11, then the existing tail (`E/Decimal_EdgeValues` steps 3 and 5: `[GG] ` and `[GG]  `). Clearing a side with no group left writes the tail plus one space (`E/Decimal_EdgeValues` steps 2 and 4: ` ` then `  `). Clearing with groups left writes the groups plus the tail (`C/GptIni_ForeignExtensions` step 4 has an empty tail, so `[XX]`). |

## D. comment.cmtx

| ID | Case | Intended behavior |
| --- | --- | --- |
| D1 | The probe file shape | Serializing a parsed probe file gives the same bytes: UTF-8 BOM, `<?xml version='1.0' encoding='utf-8'?>`, CRLF, two-space indent, empty elements as open plus close tags, attributes in file order, no final newline (the real files on this machine end at `</policyComments>`). |
| D2 | Foreign content (elements, attributes, comments, processing instructions, other namespaces) | Kept in the tree and written back in the same place. Layout is normalized to the classic shape. |
| D3 | A comment on a policy with a namespace not yet listed | A `using` is added with the next free prefix `nsN` (N one past the highest existing number, so no existing reference changes). A prefix whose number does not fit a 32-bit integer is not counted, and a number that is already taken is skipped. |
| D4 | Comment text | Stored in the string table as `<string id="nsN_Policy">text</string>`, referenced by the `comment` entry. Setting the same text changes nothing. Empty or null text removes the entry and the string. |
| D5 | Text with `<`, `&`, quotes, newlines, `>` | Escaped. `\r` is written raw, not as `&#xD;` (`C/Comment_MultiLine` step 1). An XML reader returns a CR LF pair as a line feed, so `PolicySave` compares a stored and a typed comment with line ends normalised and does not see a change where only the line ends differ. Characters that are not valid in XML 1.0 are refused with `ArgumentException` before the model changes. A lone surrogate (a high surrogate not followed by a low one, or a low one on its own) is such a character (CMTX-1): it used to pass and be replaced silently on encode, so a comment, namespace or policy name that holds one is refused the same way. A valid surrogate pair (an emoji) is kept. `CmtxDocument.CanStoreText` is the same check as a question, so the editor can name the comment as the cause before it saves. |
| D6 | A comment entry whose string is missing from the table | Read as no comment. Kept on disk until the entry is edited. |
| D7 | Two entries for the same policy | The first wins for reading and editing; the rest stay as foreign content. |
| D8 | An entry for a policy whose prefix is not declared | Kept as foreign content and never matched. |
| D9 | The file is not well formed XML, has a DTD, is not `policyComments`, or is over the size cap (4 MiB) | `CmtxFormatException`. DTD processing is prohibited and no resolver is set, so an entity can never read a file. The store treats the file as unreadable: an edit that reads `GpoEditSession.Comments` is refused (`Malformed`), and an edit that does not read it saves and leaves the file as it is. `GpoEditSession.CommentsFailure` tells the edit about it without an exception. The namespace rewrite of D12 needs the file too, so an edit that only changes the state must skip the rewrite when `CommentsFailure` is set. |
| D10 | No BOM, or a UTF-16 file | Parsed by the XML decoder; written back as UTF-8 with BOM (the classic shape). A UTF-16 file is therefore converted on the first write. |
| D11 | Edit that is undone | `HasChanges` compares bytes with the baseline, so no write. |
| D12 | The first-save namespace-list rewrite seen in the probe | See the table above: `RestrictNamespacesTo(uri)` keeps the namespace of the edited policy and any namespace that a comment still uses. Not called by the store. |
| D13 | cmtx absent | Read as the empty classic document. The first comment or namespace change writes it. |
| D14 | A file nested very deep (GPO-3): about 10,000 levels fit in the 4 MiB cap and overflowed the stack in the serializer, which ended the process with no error box | Nesting deeper than 64 levels (`CmtxDocument.MaxDepth`; a real file is about 4 deep: `policyComments`, `comments`, `admTemplate`, `comment`) is `CmtxFormatException` (malformed file), checked with a flat read of the bytes before any tree is built, so no recursive code sees a deep tree. The store reports it as `Malformed` per D9. Nesting at or under the cap parses and round-trips. |
| D15 | A new comment's string id is taken (CMTX-1): the id is `<prefix>_<policyName>`, and the string table already has that id for another policy (a file written by another tool, or a name that collides with another prefix and name) | The new comment takes the next free id (`<id>_2`, `<id>_3`, ...; free means no string with that id and no entry that references it). The other policy's comment and its string text are never changed. An entry that already has its own id keeps it. If two entries share one id and one is edited, the edited entry gets a fresh id and the other keeps the old string and text. |
| D16 | A file whose `resources` element has no `minRequiredRevision` | `EnsureSkeleton` adds `minRequiredRevision="1.0"` on the first save, as classic does (`C/Cmtx_FirstSave_ForeignNamespaces`, `C/Cmtx_FirstSave_ThenUser`). An existing value is kept. |

## E. Store: open and save

| ID | Case | Intended behavior |
| --- | --- | --- |
| E1 | Open reads without the lock | Open never takes or creates the lock file, so a non-elevated viewer cannot fail on it. It returns a snapshot that may mix files during another save; the save re-reads under the lock, so no write ever uses a stale snapshot. |
| E2 | Any of the five files missing | Empty documents. Not an error. |
| E3 | `Registry.pol` with a bad header or truncated | The side's snapshot carries the `PolFormatException` and no document. A save on that side is refused (`Malformed`); the file is never overwritten. |
| E4 | The GPO folder missing, or only `Machine` or `User` missing | Open returns empty documents. Save creates folders. |
| E5 | The folder exists but cannot be read | Open reports the failure per file with path and Win32 code (typed), not a throw, so the caller can show read-only mode. |
| E6 | An outside edit between open and save | Save re-reads all files under the lock and applies the caller's edit to the fresh model, so the outside edit is kept. |
| E7 | An edit that changes nothing, or a net no-op | No backup, no write, no `gpt.ini` bump, no refresh. The result says `Wrote == false`. |
| E8 | The edit callback throws | Nothing is written. The exception propagates unchanged. The lock is released. |
| E9 | Write order | `comment.cmtx` (only when its bytes change), `Registry.pol` (only when its bytes change), `gpt.ini` (only after `Registry.pol` was written, or when a comment-only change is configured to bump), then refresh. |
| E10 | A write fails in the middle | The sequence stops with the typed exception. Files already written stay (as in classic; no rollback). The backup holds the pre-session state. The result is not returned; the exception carries the path and `GpoStoreException.WrittenFiles`, the full paths written before the failure in write order (empty when nothing was written). See E15. |
| E11 | The store is read-only (access said so) | Every save throws `ReadOnlyMode` before the write policy runs and before any file is opened. |
| E12 | A caller edits the model it got from Open and hands it to Save | There is no such API. Save takes only an edit delegate, applied to the model read under the lock. |
| E13 | Save of the user side writes the machine half | Cannot happen: the edit session exposes one side, and the version bump and the pair follow that side only. Tested. |
| E14 | Dispose or reuse | The store holds no handle between calls. Each save opens and closes its own lock file handle. |
| E15 | A save fails after the first file was written (GPO-5): `comment.cmtx` written, then `Registry.pol` fails (in use, a failed replace) | The first failure of the three writes is thrown as the same typed exception (reason, operation, path and Win32 code unchanged) with `WrittenFiles` listing what already reached disk (`comment.cmtx` here), so a caller can tell the user which files changed. A failure of the first write, or before any write (policy, read-only, backup, lock), leaves `WrittenFiles` empty. There is no rollback: the written files stay, as in F4, and the next save re-reads the disk. |

| E16 | A file write fails after comment.cmtx or Registry.pol has reached disk, then the caller retries the same edit | The store remembers incomplete work for that side for the lifetime of this GpoStore. A retry re-reads under the lock and completes the missing Registry.pol (when a first comment-only save had not created it), gpt.ini metadata, and required refresh even when the edit is now a byte-level no-op. Each stage clears only after it succeeds; gpt.ini is not bumped again when its write already succeeded. Recovery is per side, so saving User cannot clear Machine recovery. This state is in memory only and is lost if the process exits before retry; the files stay as written and there is no transaction journal or automatic restart recovery. |
| E17 | A comment-only first save writes comment.cmtx and then Registry.pol fails | The retry still creates the empty Registry.pol, finishes the one gpt.ini bump, and refreshes the side. The same per-stage and process-lifetime rules as E16 apply. |
| E18 | Refresh fails after the files and gpt.ini were written, then the caller retries | The gpt.ini version is not bumped again. The pending refresh is retried; it clears only after the refresher succeeds. |
| E19 | A proposed serialization grows beyond the corresponding reader limit, or an earlier target is replaced before a later oversized file is noticed | All changed outputs are serialized and checked against the `comment.cmtx` (4 MiB), `Registry.pol` (64 MiB stream), and `gpt.ini` (1 MiB) reader limits before the backup or first replacement. `OutputTooLarge` refuses the save with all five policy-file hashes and the version unchanged; normal partial-write retry state is unchanged. |
| E20 | The editor saves a comment that takes a `comment.cmtx` of 4 MiB minus 256 bytes over the reader limit (a new 200-character comment on another policy) | The save is refused in the preflight, before any file is replaced: the dialog shows `DialogSaveError.OutputTooLarge`, stays open with its pending comment (still dirty), and the five policy-file hashes, `gpt.ini` included, are unchanged. Proof: `Gpedit_Integrity_OutputTooLarge` (E2E, check ids `gpedit.integrity.outputTooLarge.*`). |
## F. Locking

The lock is a file, `write.lock`, in the backup root (`IGpoStorePolicy.LockPath`), opened with no sharing
(`FileShare.None`) for the whole save and closed after the last write. It replaces the named mutex (GPO-2): any user can
create a global mutex name first and hold it, so every save of the elevated editor would time out. The backup root is
created and checked by `ProtectedDataRoot` (section K): its owner is trusted and no other trustee can write there, so a
standard user can neither create the lock file first nor open it. The file is never deleted by BWC (a leftover file with no
holder is free), so no process can lose a lock to a delete.

| ID | Case | Intended behavior |
| --- | --- | --- |
| F1 | Another BWC instance is saving | This save retries opening the lock file (sharing violation, every 25 ms) up to the lock timeout (default 15 s). |
| F2 | The lock times out | Typed failure `LockTimeout` (path is the lock file path). Nothing was read or written. |
| F3 | The previous holder died holding the lock | The operating system closes its handle, so the file is free at once: the wait succeeds, the state is re-read from disk and the save goes on. There is no abandoned state. A crash between files is case F4. |
| F4 | Crash between the three files of a save | Files written before the crash stay; the rest are as they were. On the next save the store re-reads whatever is on disk and applies the edit again, so `gpt.ini` ends up bumped by the new save. Documented, as classic. If `Registry.pol` was written and `gpt.ini` was not, gpsvc may not notice the change until the next bump. |
| F5 | Two stores in one thread | The second save waits for the first and times out (the lock is not recursive). Saves never nest, so this is a caller bug, not a normal state; the edit callback must not call the store (documented on `Save`). |
| F6 | The lock file exists and this process may not open it (access denied) | Typed failure `LockUnavailable` (not a hang), path is the lock file. Only an elevated process saves, and the lock file in the protected root is owned by the elevated token. |
| F7 | The sandbox | The lock file is `write.lock` in the sandbox policy's own backup root (inside the run data root), so tests and the E2E flavor never touch the real `%ProgramData%` and sandboxes do not collide. |
| F8 | A standard user holds or squats the lock (GPO-2) | Cannot happen: the lock lives under the protected backup root. If the data root or a folder to the backup root was pre-created by another user or is writable by one, the chain check refuses it (K3, K4) before the lock file is opened, with `PolicyDenied` naming the folder; no lock file is created and the save writes nothing. |
| F9 | The lock path, or a folder on the way to it, is a junction or symlink | Refused with `PolicyDenied` before the open (the write policy checks the chain and the path, K5). The file is opened without write access, and after the open the path is checked again; if it became a link the handle is closed and the save is refused. Nothing is created or written through the link, and the link target stays untouched. The lock path being a folder is refused the same way. |
| F10 | Second holder | While one store holds the lock file, a second store on the same backup root waits, then fails with `LockTimeout` after the timeout. The edit callback of the second save never runs and nothing is written. When the first save ends, the next save takes the lock. |
| F11 | The save is a no-change save | The lock file is still taken (the re-read happens under it), so a no-change save creates the backup root and the lock file, and nothing else: no backup folder, no GPO file, no refresh. |
| F12 | The lock file cannot be created (disk full, folder missing and not creatable) | Typed failure `LockUnavailable` with the Win32 code; nothing else changes. |
| F13 | A deny-all policy (`DenyAllGpoStorePolicy`, E2E flavor, no sandbox root) | A no-change save now fails at the lock with `PolicyDenied` (the write policy refuses the lock file path); before the lock file it returned NoChange. No save path uses the deny-all policy yet, so no caller sees this. |

## G. Write policy and sandbox

| ID | Case | Intended behavior |
| --- | --- | --- |
| G1 | Every write passes the policy first | Every public write method of `GpoFileWriter` calls `EnsureWriteAllowed(path)` before any file operation. A denial is `PolicyDenied` with the path. |
| G2 | Path outside the root and the backup root | `PolicyDenied`. The check works on the full normalized path, so `..`, `.`, doubled separators and a different case cannot leave the root. A path that only shares a prefix (`GroupPolicy2`) is outside. |
| G3 | A reparse point (junction, symlink) at or below the root, or in the chain to the target | The sandbox constructor refuses a root with a reparse point at the root or in any folder between the run data root and the root, and any reparse point found below the root. The write check refuses a target whose existing parent chain or the target itself is a reparse point. The system policy applies the same per-write check. |
| G4 | The sandbox root is the run data root, or outside it | The constructor throws `PolicyDenied`. Inside means strictly below, on a folder boundary. |
| G5 | Sandbox root with a short (8.3) name or a `\\?\` prefix | Compared as given after `GetFullPath`; a spelling that does not match the run data root is refused (safe side). |
| G6 | An environment variable steers the policy | None is read in `Bwc.Gpo`. The tool picks the policy. |
| G7 | The tool passes no policy | There is no default. A writer without a policy cannot be built. |
| G8 | Deny-all (E2E root unset) | Implemented by the tool as an `IGpoStorePolicy` whose `EnsureWriteAllowed` always throws. The writer's first action is that call, so no file operation precedes it. |
| G9 | The system policy points at the wrong folder | `SystemGpoStorePolicy` builds `<SystemDirectory>\GroupPolicy` and `<ProgramData>\BetterWindowsConfig\gpedit\backup` (K10) and the lock file `write.lock` in that backup folder, and nothing else. Tests assert only the shape of the strings; they never write there. |
| G10 | A test touches the real folder | No test writes there. One invariant test reads it (inconclusive when absent): it loads `gpt.ini` and both `comment.cmtx` files and requires byte-identical serialization. Tests never call `UserenvPolicyRefresher`. |

## H. Refresh

| ID | Case | Intended behavior |
| --- | --- | --- |
| H1 | `RefreshPolicyEx` returns false | The save has already succeeded on disk. The result carries `RefreshFailure` (Win32 code, side) and the save is not rolled back. The policy is applied at the next background refresh. |
| H2 | The call blocks | It cannot be cancelled once started. It runs inside the save, after the lock is released, so another BWC instance is not held up. This is also the rule for the refresh after a rollback in the security template and advanced audit stores. |
| H3 | Home edition (no `userenv` policy engine for local GPO) | The tool is read-only there, so no save and no refresh occur. If a refresh were called anyway the failure is H1. |
| H4 | User side refresh from an elevated process | `RefreshPolicyEx(false, ...)` refreshes the calling user's policy. That is the elevated admin's token, which for a split-token admin is the same user. Documented, as classic. |
| H5 | Wrong flag | `RP_FORCE` (1) forces a refresh even if the version did not change. Settled against group G: classic omits `RP_FORCE` (proven by the 2026-11-21 group G capture where `*_Disabled` step 1 wrote `v=1` right after `*_Ok` left `gpsvc` cached at `v=1` and classic skipped applying it); BWC intentionally keeps `RP_FORCE` so a version collision cannot silently skip applying a policy. |
| H6 | Comment-only and no-change saves | Unobservable for classic on comment-only saves (`G/*_CommentOnly` shows the live registry unchanged at 0, 4 and 8 s and `gpt.ini` version raised; with nothing to apply, a refresh leaves no trace). BWC's implementation choice: a first comment-only save creates the 8-byte empty `Registry.pol` and refreshes (`GpoSaveTests.Save_CommentOnly_WritesCmtxAndTheEmptyPol_BumpsTheVersion_Refreshes`); a subsequent comment-only save (when `Registry.pol` already exists and is unchanged) and a no-change save skip refresh. |
| H7 | The recorder | `RecordingPolicyRefresher` appends one line per call (`Machine` or `User`) to a file in the sandbox root through `GpoFileWriter` (policy checked), and calls nothing native. |
| H8 | Refresh named elsewhere | Only `PolicyRefresh.cs` names the API; the guard enforces it. |

## I. Read-only detection

| ID | Case | Intended behavior |
| --- | --- | --- |
| I1 | Not elevated | `NotElevated`. Uses the token's membership in Administrators (UAC filtered tokens report false). |
| I2 | No write access | `NoWriteAccess`: an `AccessCheck` of the process token against the folder's security descriptor for `FILE_ADD_FILE` (and `FILE_ADD_SUBDIRECTORY` on the nearest existing ancestor when the folder is missing). The security descriptor is read; nothing is created, opened for write, or locked. |
| I3 | Home edition | `HomeEdition`. |
| I4 | More than one applies | All reasons are reported, in the fixed order not elevated, no write access, Home. |
| I5 | False positive: the check says no, a write would work | Possible with an unusual DACL or a privilege (backup, restore) the check ignores. Read-only is the safe side; the user can fix the folder ACL. |
| I6 | False negative: the check says yes, the write fails | Possible with a read-only attribute on a file, a file ACL that denies write, or a sharing violation. The write fails with a typed exception (A4, A5); the access check is a prediction, the write is the authority. |
| I7 | The folder is missing | The nearest existing ancestor is checked. |
| I8 | The token cannot be duplicated or the descriptor cannot be read | Treated as no write access, with no exception. |
| I9 | The test process is elevated | The `GpoAccessTests` case that expects `NotElevated` is inconclusive. |
| I10 | This user is denied write on the existing `Machine` or `User` folder, while the GPO root itself allows it | `NoWriteAccess`: the check reads the existing Machine and User folders too, so a deny there is found. Test: `GpoAccessTests.CanWriteFolder_ChecksTheExistingMachineAndUserFolders`, which adds and then removes the deny entry in a `finally`. |

## K. Protected data root (AF5, PD-1 and GPO-1)

`%ProgramData%\BetterWindowsConfig` (the BWC data root) holds the backup root `gpedit\backup` and the template import store
`PolicyDefinitions`. Standard users may create folders in `%ProgramData%`, so a user can pre-create the root and own it.
`Store/ProtectedDataRoot.cs` is the one helper (compiled into `Bwc.Gpo`, used by `Bwc.Policy` through the reference). The
elevated editor creates the root with the protected access list on first use; the installer does not. Every folder from the
root down to the target must have a trusted owner, a protected access list that passes `ProtectedAcl.Inspect`, and must not
be a reparse point (an attribute that cannot be read counts as a link). A folder that fails is refused, never repaired, and
nothing is created through it. The refusal message names the folder (`GpoStoreException`, reason `PolicyDenied`).

| ID | Case | Intended behavior |
| --- | --- | --- |
| K1 | The data root does not exist | Created with `ProtectedAcl.NewSecurity()` (owner, explicit protected list, no inheritance), then inspected. A missing `gpedit` and `backup` below it are created the same way. |
| K2 | The data root is a junction or symlink | Refused with the root named. Nothing is created in it or through it, and the link target stays untouched. |
| K3 | The data root is owned by another user | Refused with the root named (status `OwnerRejected`, kept apart from an access list problem). `GpoStoreException` has no owner reason, so the reason is `PolicyDenied`. Not repaired. |
| K4 | The data root has an allow entry that grants write to another trustee (for example `BUILTIN\Users`) | Refused with the root named. Not repaired. |
| K5 | `gpedit`, `backup` or any folder between the root and the target is a junction | Refused with that folder named. The backup writes nothing through it and the junction target stays untouched. Checked on every backup and every prune, not only the first. |
| K6 | The folder is a file, or its owner or access list cannot be read | Refused with the folder named (the safe side). |
| K7 | A folder fails after an earlier backup succeeded (swapped later) | The next backup or prune refuses. The write policy of the system policy re-checks the chain for every path under the backup root. |
| K8 | The root cannot be created (not elevated, owner not allowed) | A typed `GpoStoreException` with the Win32 code. Nothing is left behind. |
| K9 | The sandbox and E2E policies | They keep their own checks (`SandboxGpoStorePolicy` refuses a link between the run data root and its roots). The lock file of the sandbox policy is in its own backup root, never in the real data root (F7). `ProtectedDataRoot` is used by `SystemGpoStorePolicy` and the template store, with `ProtectedAcl.ForCurrentUser()` in tests. |

| K10 | A user variable `SystemDrive`, `ProgramData` or `ALLUSERSPROFILE` moves the data root of the elevated editor. Windows builds the common application data folder from these variables, and a user variable reaches an elevated process of the same user. The editor would then keep its backups, its lock and the imported templates in a folder that the user chose | The path is built without the environment: the machine value `ProgramData` of the Windows profile list, with `%SystemDrive%` replaced by the drive of the real system folder. A value that is missing, that holds another variable, or that is not a full path on a local drive gives `<system drive>\ProgramData`. The rule is in `SystemFolders` of `Bwc.Update`, which `Bwc.Gpo` compiles too, and `ProtectedDataRoot.DefaultPath` uses it. |

## J. Tests

Everything runs in a temp sandbox under the test's own temp folder, through `SandboxGpoStorePolicy`. No test writes the
real GroupPolicy folder, no test calls the real refresher, and one invariant test reads the real files only. A test file
that holds a policy path literal (the cmtx namespace URL counts) holds no write API, and the sandbox helper that deletes
folders holds no literal, so `scripts/check-policy-writer.js` passes without an allowlist entry.

| Test class | Covers |
| --- | --- |
| `GpoFilePairStoreTests` | H2, and the save order, rollback and refresh cases of the two stores that write one setting file plus `gpt.ini` (security template and advanced audit). |
| `GptIniTests` | Probe file byte for byte; versions; bump halves; wrap; unknown content; pair add and duplicates; BOM; line endings; malformed. |
| `CmtxTests` | Probe file byte for byte; add, edit, remove; namespaces; foreign content; escaping; hostile input. |
| `CmtxSafetyTests` | D14 (10,000 levels refused, the cap boundary parses), D15 (a taken id is never overwritten, shared ids), D5 (lone surrogates refused, pairs kept). |
| `GpoSaveTests` | Write order, no write on no change, re-read under lock, atomic replace and temp sweep, backup once and pruned to 10, user vs machine half, read-only mode, failure paths, partial save names the written files (E15). |
| `GpoWriteLockTests` | F1, F2, F3, F8 to F12: a second store waits and times out while the first holds the lock file, a leftover lock file is free, a lock path or backup root that is a junction or a file symlink is refused and nothing is written through it, the system policy refuses an unprotected chain before any lock file exists. |
| `GpoStoreOpenTests` | Missing files, malformed files, snapshot. |
| `ProtectedDataRootTests` | K10, and K1 to K8 against sandbox roots with the current user rules: missing root created protected, junction root, write entry for another trustee, owner rule through a crafted descriptor, junction on `gpedit` and `backup`, the system policy backup path. |
| `SandboxGpoStorePolicyTests` | Refusals: outside, `..`, prefix sibling, reparse point, backup inside root, run data root itself. |
| `GpoAccessTests` | Reasons, aggregation, the real access check against a temp folder and a system folder. |
| `PolicyRefreshTests` | Recorder lines. |
| `GpoStoreRealFolderTests` | Read-only invariant over the real folder. |

## L. Refused starts of group D (E6c, D9)

Classic refused to open a GPO whose `Machine\Registry.pol` is one of six malformed files (`D/File_BadHeader`,
`D/File_Empty`, `D/File_MissingCloseBracket`, `D/File_OnlyGarbage`, `D/File_TruncatedLastRecord`, `D/File_VersionTwo`: a dialog
and no console tree). The store must refuse them as it refuses any malformed file (E3), and a stray tail
(`D/File_TrailingBytes`) is not one of them: classic opened it. Test class `PolMalformedStartGoldenTests` in
`tests/Bwc.Gpo.Tests/Golden`; the policy-level rows are in policy-save.md, X.

| ID | Case | Intended behavior |
| --- | --- | --- |
| L1 | A zero-byte `Registry.pol` (D9) | `Open` gives no `Pol` and a `PolFailure`; `Save` throws `Malformed` and the file stays zero bytes. |
| L2 | Each of the other five files | The same as L1, with the file byte for byte as it was. |
| L3 | `Save` of the refused side, whatever the edit does | The exception comes from the first read of `session.Pol`; no backup folder, no lock file left, no gpt.ini or comment file, no refresh. |
| L4 | The set of refused starts in the captures changes | The test fails unless group D has exactly these six `startRefused` cases. |
| L5 | `D/File_TrailingBytes` and `D/File_LargeValueName` | Open and edit normally (see gpo-pol.md, 1.7). |

## M. Advanced audit CSV (`audit.csv`)

The file is the MS-GPAC CSV (`AdvancedAuditPolicyDocument`); its values, languages and encodings are in
secpol-advanced-audit-store.md (F3, F5b, F6a). Its first column is the machine name, which is
copied from the file on every row edit.

| ID | Case | Intended behavior |
| --- | --- | --- |
| M1 | The machine name holds a non-ASCII letter (for example `Zoé`) and an advanced-audit row is changed | The name is written as the same UTF-8 text and reads back unchanged. The reader accepts any character of 0x20 or more, so the writer refuses only control characters (`char.IsControl`). Before this, `FormatField` refused every character above 0x7E, which blocked every advanced-audit change. Test: `AdvancedAuditPolicyDocumentTests.SetSystem_KeepsANonAsciiMachineName`. |
| M2 | The machine name starts with `#` or `;`, so an unquoted row would be read as a comment and dropped from the key index | The field is quoted, so the row is read as data and the key stays editable. Test: `AdvancedAuditPolicyDocumentTests.SetSystem_QuotesAMachineNameThatStartsWithACommentCharacter`. |
| M3 | The file is not UTF-8 | UTF-16 (little endian, with a byte order mark) is read and written back as UTF-16, because classic writes it. Every other encoding and malformed text is refused on read (`AdvancedAuditPolicyFormatException`). The writer never converts the encoding. |

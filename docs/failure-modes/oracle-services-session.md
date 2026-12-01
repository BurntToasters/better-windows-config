# Services oracle session

`services capture --list` is read-only. Group L can observe one already-open Services console and
does not launch, close, select in, or otherwise control MMC. Group E requires a protected C5 fixture
adapter and is refused until that binding is implemented. This tool never creates, starts, stops,
pauses, or deletes a live service. `selftest` is sandbox-only.

The sandbox selftest exercises manifest and restore behavior with synthetic service records. This
build does not create a live backup manifest and does not perform live restoration. `services restore`
refuses any live manifest and prints manual recovery guidance; a manifest is not trusted to direct
elevated changes.

| ID | Failure | Risk | Required result |
|---|---|---|---|
| S1 | SCM enumeration or any service configuration query fails | An incomplete baseline cannot detect a change to an unobserved service | Refuse before writing a manifest or making a change. Name the failed query and keep the refusal distinct from a capture result. |
| S2 | The MMC-state backup differs from its source, the source changes during backup, or the atomic manifest write fails | A crash could leave an un-restorable console-state change | Do not start MMC or create a fixture service. Remove only unmanifested scratch backup data. |
| S3 | A prior, malformed, unsupported-version, or wrong-root manifest exists | A new capture could overwrite the only record of an unfinished session | Refuse the new capture without changing the manifest, its backup, services, or MMC state. `status` reports the manifest problem; `restore` keeps an unreadable manifest for manual recovery. |
| S4 | A fixture name exists or the C4 executable is missing, changed, or writable from the checkout | A live service could be adopted, replaced, or launched from mutable user-controlled code | This build refuses all fixture-dependent live work. A future adapter must bind to C5's protected fixture and ownership proof before enabling E. |
| S5 | A service record or manifest claims ownership of a live service | A user-writable manifest could direct elevated service deletion | Live restore is unavailable. Keep the record and provide manual recovery guidance; never pass manifest data to SCM write APIs. |
| S6 | A service configuration snapshot includes command lines, credentials, or unrelated registry data | Evidence could disclose secrets or make unrelated service state look like SCM configuration | The sandbox stores only synthetic fields and hashes. Any future live snapshot must use narrow SCM-owned fields and a hash for binary-path data; do not persist raw commands or recurse through service registry trees. |
| S7 | An automatic service-control or generic process launcher is available to the live path | Elevated work could run an arbitrary service or command from a mutable checkout | The live path contains no service create/start/stop/pause/delete operation and no command launcher. Fixture-dependent cases refuse. |
| S8 | An MMC PID is guessed, reused, or comes from a console the tool did not start | Cleanup could terminate an operator's console or change its state | Never start, close, or terminate a live MMC process. Group L observes one unambiguously identified open Services window by its owning PID and image; ambiguity refuses. |
| S9 | UI Automation or Win32 finds no Services window/list, a window owned by another process, or incomplete controls | A plausible-looking result could measure another MMC console or an inaccessible view | Bind every window and control to the owned MMC PID. Fail the live capture when required list, columns, selection, or enablement values are unavailable; keep diagnostics and the manifest. |
| S10 | `capture --list` or `selftest` is reported as a successful capture | A dry run could be mistaken for observed Windows behavior | `capture --list` prints the L/E case plan only. `selftest` writes a clearly sandboxed self-test artifact. Neither writes a live capture or closes any external MMC process. |
| S11 | No Services window exists or multiple candidate consoles are open | A measurement could claim behavior from the wrong MMC process | Do not launch or close MMC. Read only a single visible Services console whose window and controls belong to one `mmc.exe` PID; refuse when missing or ambiguous. |
| S12 | A capture request includes group E without the protected C5 fixture adapter | Enablement claims could be based on ordinary or misidentified services | Refuse E before touching SCM or UI. `capture --list` marks E blocked; it does not count the case as measured. |
| S13 | `services restore` finds a live manifest created by another version | Elevated restoration could trust mutable ownership data | Refuse automatic restore and explain the fixed MMC state file and backup location for manual review. Do not delete the manifest or change services/processes. |

## Executable acceptance

`services selftest` uses only temporary directories and an in-memory service-session backend. It
proves manifest ordering, refusal of an existing manifest, idempotent sandbox restore, retention of
damaged or foreign records, protection against changed non-owned services, and exact fixture
ownership. It never calls SCM write APIs, starts MMC, or needs administrator rights.

The read-only L observation is not part of the selftest. It reads the existing Services window and
records real UIA list headers/tree and Win32 list/header measurements. Group E and automatic live
restore remain blocked until the protected C5 fixture binding is reviewed and wired. No dry-run or
synthetic output is promoted to a live capture.

# .reg import failure modes

This document lists every way a `.reg` import can fail or diverge from classic `regedit /s`. It
covers `RegFileReader` (lenient mode), `RegFileImporter`, and the write path it drives through
`RegistryStore`. The grammar rules that do not change are in `reg-files.md`. The sections that
describe the strict parser and the stop-at-first-failure importer in `import-export.md` are
superseded by this document.

The oracle is `docs/parity/oracle/import-behavior.json`. It records what classic `regedit /s` did
for 30 seeded files. Each file ran against the base tree in `HKCU\Software\BWC-Oracle`: `Import\A`
(`Keep` = `"1"`), `Import\A\Sub` (`S` = `"x"`), and `Import\B` (`Other` = dword 1). The test
`RegFileOracleImportTests` replays every case against `HKCU\Software\BWC-E2E\<run-id>`, rewriting
the `HKEY_CURRENT_USER\Software\BWC-Oracle` prefix to the sandbox root, and compares the whole
resulting tree with the recorded one.

A second set, `tests/Bwc.Registry.Tests/classic/reg-import.json`, records what `reg.exe import` of
Windows 11 (build 26200) stored for more than 300 small texts: one text for each rule of the format and for each
damaged form below. The capture ran in a key of its own under `HKCU\Software\BWC-E2E` and removed it.
`RegFileClassicImportTests` replays every text through `RegFileImporter` and compares names, types
and bytes. The file is a capture. Never edit it by hand. The texts that both programs were given
(this set, the oracle, and the public Wine tests of `regedit /s`) agree with each other, except for
the UTF-8 byte-order mark (ACCEPT-01).

Three kinds of outcome are distinct and each has its own result:

- **Refused**: the file is not applied at all. Nothing is written. The result carries a refusal
  reason.
- **Line skipped**: one physical or logical line is ignored and the import continues. The result
  lists the line in `Failures` with kind `MalformedLine`.
- **Write failed**: one native write is rejected and the import continues. The result lists the
  line in `Failures` with kind `WriteFailed`, with the key path, value name, and Win32 error.

A line skipped by the reader is the same thing classic regedit does for the oracle files. Classic
never reports a line error through the exit code, so `Failures` is a BWC addition for the UI.

## 1. Whole-file refusals

These cases apply nothing. The oracle records a classic result of "nothing imported, exit 0" for
the first group.

| ID | Trigger | Classic (oracle) | BWC result | Test |
| --- | --- | --- | --- | --- |
| REFUSE-01 | Zero-byte file | imports nothing, exit 0 (`empty-file`) | refused, `NotRegistryFile` | `empty-file` |
| REFUSE-02 | No header; first line is a key section | imports nothing (`no-header`) | refused, `NotRegistryFile` | `no-header` |
| REFUSE-03 | Header reads `Version 5.0` | imports nothing (`header-version-typo`) | refused, `NotRegistryFile` | `header-version-typo` |
| REFUSE-04 | v5 text in UTF-16LE without a BOM | imports nothing (`v5-utf16le-no-bom`) | refused, `NotRegistryFile` | `v5-utf16le-no-bom` |
| REFUSE-05 | UTF-16 big-endian BOM | refuses the file | refused, `NotRegistryFile` | reader test |
| REFUSE-06 | A blank line or a comment before the header | refuses the file | refused, `NotRegistryFile` | `header: nl header`, `header: comment header` |
| REFUSE-07 | A header that starts with `REGEDIT` and is not `REGEDIT4` alone on its line | writes nothing, exit 0 | refused, `NotRegistryFile` | `header: REGEDIT5`, `header: REGEDIT4 ;c` |
| REFUSE-10 | The file cannot be read (missing, locked, access denied) | not captured; classic shows string 129 or 130 | refused, `ReadFailed` | importer test |

The header is compared with case, and blanks (spaces and tabs) before it are ignored. The text after
`Windows Registry Editor Version 5.00` on the same line is read as the next line, as classic does, so
`Version 5.000` is a good header. After `REGEDIT4` only blanks may follow. A UTF-8 byte-order mark is
removed before the check (see section 3).

Refusal happens before any key is created. A refused file produces zero `Failures` entries of kind
`WriteFailed` and changes no key.

A bad key path never refuses the file. Until 0.4.2 it did (`RegFileRefusal.InvalidKeyPath`): one key
named `a]b`, or a path with a backslash at its end, made a whole backup unusable. Classic skips that
section only, so BWC does the same (SKIP-13 to SKIP-15). The reader no longer raises `InvalidKeyPath`.

## 2. Line-level skips

Each of these skips one line and imports the rest of the file. Lines that are not listed are read
as the grammar in `reg-files.md` says.

| ID | Trigger | Classic (oracle) | BWC result | Test |
| --- | --- | --- | --- | --- |
| SKIP-01 | Value line before any key section (`value-before-section`) | the orphan value is dropped; the next section imports | line skipped, `MalformedLine` | `value-before-section` |
| SKIP-02 | A line that is neither a section, a value, a comment, nor blank (`bad-line-middle`) | dropped; the sections after it import | line skipped, `MalformedLine` | `bad-line-middle` |
| SKIP-03 | Key line with no `]` (`header-missing-close-bracket`) | imports nothing for that section; its value lines are not applied, and not to the section before it | section not started; the value lines that follow are orphans and are skipped | `header-missing-close-bracket`, `key: no ] after good` |
| SKIP-05 | Empty key path `[]` or `[-]` | skipped | line skipped | `key: empty []`, `key: empty [-]` |
| SKIP-06 | Value name that is neither `@` nor a quoted string | skipped | value line skipped | reader test, `data: @junk` |
| SKIP-07 | Quoted string with no closing quote on its line | that line is skipped, and the lines inside the open string run | see section 7 | `text: str unterminated` |
| SKIP-08 | Missing `=`, an unknown escape such as `\q`, or anything but `;` after a value (`"x"="y" junk`, `"x"="y" #note`) | skipped | value line skipped | `text: str \q`, `data: string #` |
| SKIP-09 | Hex value with a non-hex digit (`hex-bad-digit`) | the value is dropped; the next line imports | value line skipped | `hex-bad-digit` |
| SKIP-10 | A type number that is empty, not hex, or longer than eight digits, no `:`, a byte with more than two digits, two commas in a row, a comma before the first byte, or two bytes with only a blank between them | skipped | value line skipped | `data: hex()`, `data: three digits`, `data: double comma` |
| SKIP-11 | `dword:` with zero digits, more than eight digits, or other text | skipped | value line skipped | `data: dword 9 digits`, `data: dword neg` |
| SKIP-12 | A backslash with text other than `;` after it on a hex line | skipped, the next line is read normally | value line skipped | `data: hex \ junk` |
| SKIP-13 | Key path that does not start with the full name of a root: an unknown root, a short name (`HKCU`), `Computer\`, a blank or a backslash before the root | that section is skipped, the rest imports, exit 0 | section skipped with one `MalformedLine` | `key: unknown root`, `key: HKCU short`, `key: lead space` |
| SKIP-14 | A key name longer than 256 characters | that section fails, the rest imports | section skipped with one `MalformedLine` | `key: 257` |
| SKIP-15 | A NUL inside a key path | the name is cut at the NUL | section skipped with one `MalformedLine` (section 7) | `key: nul in key` |
| SKIP-16 | A hex line that ends `xx\` with no comma | the value is dropped and the next line is read normally | same | `data: no comma value`, `data: no comma key` |
| SKIP-17 | `hex:01,\` and then a line that is not hex data, with or without blank lines and comments between | the value is dropped, and that line is lost with it. When it is a key line, the values below it go to the section before | same | `data: comma, value`, `data: comma, comment, value`, `data: comma, key` |
| SKIP-18 | `DWORD:`, `HEX:` or `Hex(2):` in another case | skipped | value line skipped | `data: DWORD case`, `data: HEX case` |

Recovery after a skipped value line: the reader skips the rest of the physical line that holds the
error, and goes on with the next one. When that line ended with a backslash, the lines of bytes after it
are dropped with it and are not reported again. A line that starts with a hex digit is never a value, so nothing
is lost by that. A skipped key line never leaves an open section, so the value lines after it are orphans (SKIP-03).

SKIP-17 loses a line that BWC kept before 0.4.2 when a comment or a blank line came between. The lost key
line is a trap of the format: its values land in the section before. It is kept on purpose, because
a file must do the same in both programs.

## 3. Accepted leniencies

The reader accepts these lines. Each one is backed by the oracle, so a change to them is a
regression.

| ID | Input | Classic (oracle) | BWC result | Test |
| --- | --- | --- | --- | --- |
| ACCEPT-01 | UTF-8 byte-order mark before a v5 header | the file imports (`v5-utf8-bom`) | BOM removed; text decoded as UTF-8 | `v5-utf8-bom` |
| ACCEPT-02 | v5 text in UTF-8 without a BOM | decoded with the ANSI code page; `ü` becomes `Ã¼` (`v5-utf8-no-bom`) | same as classic | `v5-utf8-no-bom` |
| ACCEPT-03 | LF line endings and no blank line after the header (`v5-utf16le-bom-lf-no-blank`) | imports | imports | `v5-utf16le-bom-lf-no-blank` |
| ACCEPT-04 | `dword:1` (one hex digit) | stored as a DWORD with value 1 (`dword-short`) | accepted; one to eight digits are read as hex | `dword-short` |
| ACCEPT-05 | `hex:01,02,` (trailing comma at end of line) | stored as `0102` (`hex-trailing-comma`) | accepted; the trailing comma is ignored | `hex-trailing-comma` |
| ACCEPT-06 | `hex:` with no bytes | stored as an empty binary (`hex-empty`) | stored as an empty binary | `hex-empty` |
| ACCEPT-07 | Hex continuation with and without indentation (`hex-continuation-indented`, `hex-continuation-no-indent`) | the bytes join | the bytes join | both cases |
| ACCEPT-08 | REGEDIT4 header with and without a blank line after it (`regedit4-ansi-crlf`, `regedit4-no-blank-line`) | imports as ANSI | imports as ANSI | both cases |
| ACCEPT-09 | Escaped backslash and quote in a string (`escaped-string`) | `a\b"c` | same | `escaped-string` |
| ACCEPT-10 | Whole-line `;` comments and blank lines, also with blanks before the `;` | skipped | skipped | `text: ; line` |
| ACCEPT-11 | `;` and text after a value of every form: `"x"="y" ;note`, `"x"=dword:4 ;note`, `"x"=- ;note`, `"x"=hex:01,02 ;note` | the value is written or deleted, the note is ignored | same. Before 0.4.2 the line was skipped, and the import still said that it was done | `data: string ;c`, `data: dword ;c`, `data: delete ;c`, `data: hex ;c` |
| ACCEPT-12 | Hex data that goes on after `,\` over a note, blank lines, lines of blanks, or comment lines | the bytes join | same | `data: several between`, `data: hex \;note` |
| ACCEPT-13 | `hex:\` or `hex(2):\` with the first byte on the next line | the bytes join | same | `data: hex:\ first` |
| ACCEPT-14 | A file that ends after `hex:01,\` | keeps the bytes read so far | same | `data: end after \` |
| ACCEPT-15 | One hex digit for a byte, `hex:1,2,f`, and blanks around the commas | `01 02 0f` | same | `data: one digit`, `data: spaces around` |
| ACCEPT-16 | Blanks between `dword:` and the digits | written | same | `data: dword blanks` |
| ACCEPT-17 | Backslashes at the end of a key path, and two or more in a row inside it | ignored | same | `key: end \\`, `key: middle \\` |
| ACCEPT-18 | `]` in a key name: the last `]` of the line ends the path. Any text after it is ignored | the key `a]b` is made; `[...\Sub] ;[c]` makes the key `Sub] ;[c` | same | `key: a]b`, `key: ] ;[c]`, `key: ] junk` |
| ACCEPT-19 | Key names `.` and `..` | ordinary key names, not a way up | same | `key: dot`, `key: dotdot` |
| ACCEPT-20 | Spaces or tabs before the header | the file imports | same | `header: sp header` |
| ACCEPT-21 | UTF-16LE with an odd number of bytes | the last byte is ignored | same | reader test |
| ACCEPT-22 | An unpaired surrogate in UTF-16 text | the code unit is stored | same | `text: surrogate`, `key: surrogate key` |
| ACCEPT-23 | A `REGEDIT4` header in a UTF-16 file | text keeps every character; `hex(2)` and `hex(7)` bytes are ANSI | same | `regedit4: utf-16` |
| ACCEPT-24 | `hex(1):` in a REGEDIT4 file | the bytes are stored as they are; only `hex(2)` and `hex(7)` are ANSI | same | `regedit4: ansi hex` |

## 4. Sections and values

| ID | Trigger | Classic (oracle) | BWC result | Test |
| --- | --- | --- | --- | --- |
| SECTION-01 | Section for a key whose parents do not exist (`missing-ancestors`) | creates every missing ancestor | creates each missing ancestor, top down, then the key | `missing-ancestors` |
| SECTION-02 | Section for the BWC-Oracle root itself with a default and a named value (`root-section-only`) | writes the default value and the named value | same | `root-section-only` |
| SECTION-03 | Section for a predefined root, `[HKEY_CURRENT_USER]` | not captured | no `CreateKey` (a predefined root always exists); its values are written if the policy allows | importer test |
| SECTION-04 | Delete section for a predefined root, `[-HKEY_CURRENT_USER]` | not captured | one `WriteFailed` at that line; nothing deleted | importer test |
| SECTION-05 | Delete section for a key (`delete-subkey`) | deletes the key and its subtree | same | `delete-subkey` |
| SECTION-06 | Delete section for a key that does not exist | nothing happens, exit 0 | no failure; `ERROR_FILE_NOT_FOUND` is ignored | existing importer test |
| SECTION-07 | Delete then recreate in one file (`delete-key-then-recreate`) | the new key holds only the new values | same | `delete-key-then-recreate` |
| SECTION-08 | The same key section twice (`duplicate-section`) | values merge; the later value wins | same | `duplicate-section` |
| SECTION-09 | Value lines attached to a delete section | ignored | ignored | importer test |
| VALUE-01 | Delete value `"name"=-` (`delete-value`) | removes the value | same | `delete-value` |
| VALUE-02 | Delete value that does not exist | nothing happens, exit 0 | no failure | existing importer test |
| VALUE-03 | Default value `@=` in a section | writes the default value | same | `root-section-only` |
| VALUE-04 | Value name with a NUL in it | the name is cut at the NUL | `WriteFailed` at the value line (the writer rejects a NUL in the name); the import continues | importer test |
| VALUE-05 | Typed values: dword, qword, binary, `hex(7)` multi-string, string | stored with their types (`v5-utf16le-bom-crlf`) | same | `v5-utf16le-bom-crlf` |

## 5. Write failures and continuation

Classic `regedit /s` keeps going after a line it cannot parse, and the oracle shows it. Classic
also reports a failed write with string 132, "Cannot import %1: Not all data was successfully
written to the registry. Some keys are open by the system or other processes, or you have
insufficient privileges to perform this operation." (the resource text has two spaces after
"registry."). The oracle does not capture a write failure, so the continuation rule for writes is
taken from the task and recorded here as a BWC decision.

| ID | Trigger | BWC result | Test |
| --- | --- | --- | --- |
| WRITE-01 | A section's key cannot be created or opened (for example access denied, or the policy refuses it) | one `WriteFailed` at the section line with the Win32 error; the section's value lines are not attempted | importer test (policy denial) |
| WRITE-02 | A value write is rejected | one `WriteFailed` at the value line; the next lines continue | importer test |
| WRITE-03 | A delete of a key or value is rejected | one `WriteFailed` at the line; the next lines continue | importer test |
| WRITE-04 | The sandbox policy refuses a path outside `HKCU\Software\BWC-E2E\<run-id>` (`refused-other-root`) | `WriteFailed` with Win32 5 at each section line; nothing is written and no native call is made | importer test |
| WRITE-05 | Writes that already succeeded before a failure | stay applied. The import is not transactional, as in classic | importer test |
| WRITE-06 | Failure of a value write under a section whose key was created | the rest of that section still runs | importer test |

The result reports `WriteFailed` entries separately from `MalformedLine` entries so the UI can show
string 132 only when a write failed. Classic shows nothing for skipped lines on the oracle files,
and BWC does not show them either.

## 6. Cancellation and progress

| ID | Trigger | BWC result | Test |
| --- | --- | --- | --- |
| CANCEL-01 | Token cancelled before the import starts | `OperationCanceledException` before any write | existing importer test |
| CANCEL-02 | Token cancelled during the import | checked before each key section. Sections already finished stay applied. The section in progress is finished. Cancellation throws `OperationCanceledException` | importer test |
| PROGRESS-01 | Progress callback | reported once after each key section finishes, with the number of sections done, the total, and the key path | importer test |

Classic stops between complete entries when cancelled (`registry-engine.md`, Threading). BWC does
the same.

## 7. Divergences that are deliberate

- A string with no closing quote on its line (SKIP-07). Classic skips that line and runs the next ones,
  so a line such as `[-HKEY_CURRENT_USER\...]` inside text with line breaks deletes a key. BWC skips up
  to the closing quote (`reg-files.md` section 11). When the skipped text holds a key line and the quote
  that ends the skip is the first character of its line, that quote may just as well open the name of a
  value of that other key. BWC then does not know which section it is in, so it closes the section, and
  the values up to the next key line are reported and not written.
- A NUL inside a key path or a value name. Classic cuts the name there, which names another key or value. BWC skips
  the section or reports the value as a failed write (VALUE-04).
- A header that classic ignores in silence (REFUSE-07) is refused with a message.
- A write failure removes the value lines of a section whose key could not be opened, and does not
  try them one by one. Classic behavior for that shape is not captured.
- The importer reports line numbers for every failure. Classic shows none.
- A predefined root section never reaches `CreateKey`, because the root always exists. A delete of
  a predefined root is attempted and the writer rejects it, which is reported as a write failure
  (SECTION-04).

## 8. What is not captured

These behaviors were never measured, so BWC's choice above is unverified against classic:

- Read failures (REFUSE-10): the oracle has no unreadable-file case.
- Write failures of any kind (WRITE-01 to WRITE-06).
- `regedit.exe` itself for the cases that only `classic/reg-import.json` holds. They were captured with
  `reg.exe import`. The public Wine tests of `regedit /s` cover most of them with the same result.
- A REGEDIT4 file with a UTF-8 byte-order mark (ACCEPT-01 covers only v5).

Each of these needs a new oracle capture before it can be called matched.

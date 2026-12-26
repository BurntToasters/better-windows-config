# Policy state reader and writer failure modes

Scope: piece E4 of release 0.2.0, `src/Bwc.Policy/Model`. `PolicyStateReader` turns a policy definition and a
`PolDocument` into a state (Enabled, Disabled, Not Configured), element values and the records the policy owns.
`PolicyStateWriter` applies a `PolicyEdit` to a `PolDocument`. `PolicyEditValidator` checks element values against the
definition. The writer only calls `PolDocument` APIs and never does file I/O. The contract is
`docs/contracts/policy-engine.md`, section "Ordered model".

Where a rule comes from:

- *probe-confirmed*: seen in classic on 2026-11-18 (policies with a value name and DWORD values only).
- A case name such as `B/Pol_Value_EnabledOnly`: a capture of `docs/parity/oracle/gpedit/goldens` settles it, and the golden
  replays fail when the rule changes.
- *engine*: read from the dialog engine of classic (section 18).
- *no capture*: a decision of this product that no capture shows, with its reason.

Until 0.4.1 each rule was a constant in `PolicyRules.cs` with a branch for the other answer. The captures settled them, so the
code holds the one answer now. `PolicyRules` keeps only what more than one place needs.

Rules for the whole piece:

- Elements are written and read in template document order. The state of a policy comes from its own records, never from
  another policy. A policy never touches a value it does not name.
- The hive is the document the caller passes. Class Both is applied by calling once per document, machine and user; the
  two states are independent.
- An apply that changes nothing leaves `PolDocument.HasChanges` false (*probe-confirmed*). Every step is idempotent: a
  set with identical data, a removal that finds nothing and a delete instruction that exists are no-ops.
- Invalid element values never reach the document: `Apply` validates first and returns the problems, with no write.
- Typed problems carry the element id and a kind. The engine formats no text.

## 1. Policy value (value name, enabled and disabled values)

| Shape | Enabled writes | Disabled writes | Reads |
|---|---|---|---|
| value name, no enabledValue and no disabledValue | value = DWORD 1 (*probe-confirmed*) | remove the value record, append `**del.<name>` (`A/Machine_Disabled`, `A/User_Disabled`; the earlier guess of DWORD 0 was wrong) | the data as a number: not zero is Enabled, zero is Disabled (`D/Mismatch_FlagValue2`, `D/Mismatch_FlagZero`; also with elements or lists, section 18 items 1 to 4); `**del.` only: Disabled (`A/Machine_Disabled`, `A/User_Disabled`) |
| enabledValue and disabledValue | enabledValue | disabledValue (*probe-confirmed* for DWORD) | equal to either |
| enabledValue only | enabledValue | remove the value record, append `**del.<name>` (*probe-confirmed*) | equal to enabledValue: Enabled; a lone `**del.` reads as Not Configured (D7, `B/Pol_Value_EnabledOnly` step 1) |
| disabledValue only | DWORD 1 (default) | disabledValue | equal to disabledValue: Disabled; the DWORD 1 written by Enabled reads as Not Configured (D7, `B/Pol_Value_DisabledOnly` step 1) |
| decimal values | DWORD (QWORD above 32 bits) | same | type and data must equal |
| string values | REG_SZ | REG_SZ | type and data must equal |
| delete literal as enabled or disabled value | remove the record, append `**del.<name>` (*no capture*: the oracle fixture has no such policy; it is the only record that says "delete this value") | same | `**del.` with no record matches |
| no value name | nothing for the policy value | nothing | see section 2 |

The default 1 is `PolicyRules.DefaultEnabledValue`. There is no default disabled value: without one Disabled deletes.

Not Configured removes the value record and writes no instruction (*probe-confirmed*). Over Disabled it also removes the
`**del.<name>` instructions, but not over Not Configured: Not Configured over a lone `**del.` writes nothing and leaves it
(`B/Pol_Value_EnabledOnly` step 3, `B/Pol_Value_EnabledListOnly` step 3). `**soft.<name>` stays through Disabled and Not
Configured (`B/Pol_LongDecimal_RequiredSoftText` steps 3 and 4). Disabled over Disabled saves nothing
(`B/Pol_Value_EnabledOnly`, `B/Pol_Class_Machine`).

### 1.1 Value in the file that does not match

- A policy that declares no enabled and no disabled value reads its data as a number of at most 4 bytes, any type: nonzero is
  Enabled, zero is Disabled (`D/Mismatch_FlagValue2`, `D/Mismatch_FlagZero`, `D/WrongType_FlagAsString`,
  `D/WrongType_FlagAsBinary`, `D/WrongType_FlagShortSize`). Data of more than 4 bytes is not a flag
  (`D/WrongType_FlagAsQword`). Until 0.4.1 this held only for a policy with no elements and no lists (section 18 item 1).
- A policy that declares a value compares the record to its literals; no match is Not Configured (`D/Mismatch_*`). A string
  literal compares ignoring case (`D/Mismatch_StringCase`). Enabling over a record that matches nothing replaces it and moves
  it to the end of its key.
- A duplicate name reads as its last data at its first place (`D/Dup_*`, gpo-pol.md section 1.5). A lone `**del.` of
  the policy value reads Disabled only when the policy declares no enabled and no disabled value (`D/Del_DisabledValuePolicy`).
  With a declared enabled value and a disabled list, the full list reads Disabled together with that `**del.`
  (`B/Pol_Value_BothLists` step 2); the list alone reads Not Configured (`D/BothLists_Disabled`).
- A key under an ancestor spelled in another letter case merges with it under the first spelling (`D/Case_KeyDiffers`,
  `D/Case_KeyTwoSpellings`; only one level is captured, gap GAP-06).

### 1.2 Delete instructions

- A lone `**del.<name>` of the policy value reads as Disabled when the policy declares no value (`B/Pol_Class_Machine`), and as
  Not Configured otherwise (D7, `B/Pol_Value_EnabledOnly`, `D/Del_DisabledValuePolicy`). With no value name, the `**del.` of
  an element reads as Disabled whatever lists the policy declares, and the `**del.` of an enabled list item says nothing
  (`B/Pol_Value_EnabledListOnly`; section 18 item 6). An unchecked boolean box that wrote
  `**del.<name>` reads as Disabled (`B/Pol_Bool_NoFalseValue` step 3); a policy whose only boxes are unchecked reads as
  Disabled (`B/Pol_Bool_TrueFalseValues` step 3).
- A decimal element with `soft="true"` is stored under `**soft.<name>` with the typed data of the number (DWORD, QWORD or
  REG_SZ digits), not under its own name (`B/Pol_LongDecimal_RequiredSoftText` steps 1 and 2). The soft record counts as
  a value, so the policy keeps reading Enabled after Disabled and Not Configured. `B/Pol_Decimal_Soft` was recaptured
  (CAP-4) and shows the same: classic opens it as Enabled 34 after Disabled at op 6, so it settles the soft rule with `B/Pol_LongDecimal_RequiredSoftText`.
  `**delvals.` is written for lists only, see section 7.
- Enabled removes `**del.<name>` for every name it writes.
- An instruction that is not owned by the policy (another policy's name, an unknown `**` name) is never touched.

## 2. Policy with no value name

| Shape | Enabled writes | Disabled writes | State is read as |
|---|---|---|---|
| enabledList only | every item at its key (item key, else list default key, else policy key) | removes every item and writes `**del.<item>` in the item's key (`B/Pol_Value_EnabledListOnly` step 2) | Enabled when every item record matches; else Not Configured, also after Disabled (`B/Pol_Value_EnabledListOnly` step 3) |
| disabledList only | nothing | every item | Disabled when every item matches; else Not Configured |
| both lists | enabledList items; disabledList items are removed (*no capture*) | disabledList items; `**del.<item>` for each enabledList item that the disabled list does not write | the enabled list in full: Enabled; the disabled list in full: Disabled |
| elements only | each element's value | each element's value removed and `**del.<valueName>` written (`B/Pol_Amp_LabelSingle` step 4, `B/Pol_Enum_DecimalItems` step 6); a check box writes its false side (section 18 item 8) | Enabled when any element has a value that is not an unchecked box (`D/Partial_OnlyTextOfTwo`, `D/Partial_OnlyNumberOfTwo`); else Disabled when a box is unchecked or a `**del.` for an element name exists |
| lists and elements | the enabledList items, then the elements | the disabledList items, then the elements | the enabled list, the disabled list, then the elements (section 18 items 5 and 6) |
| nothing at all | nothing | nothing | Not Configured |

- With a value name, the elements are written after the value and the state comes from the value only
  (`D/Partial_GateWithoutElements`, `D/Partial_ElementsWithoutGate`). Without one, the state comes from the lists and the
  elements.
- An item with no value in the template is skipped (*no capture*: the ADMX schema asks for a value).
- Items that name another key (item key, default key, element key) are read and written in that key. Disabling a policy
  with a two-key list removes values from both keys.
- A policy with no value name whose Enabled edit writes no record (a disabledList-only policy) reads back as Not Configured,
  because nothing in the file says Enabled. Apply
  reports `Changed` false for it (`B/Pol_Value_DisabledListOnly` step 1: classic writes nothing and shows Not Configured).
- Enabled removes the values of the disabledList that it does not write, without a delete instruction (*no capture*: none
  enables a policy that holds its disabled items; left in the file, they would keep the disabled setting in force).
- The enabledList items stay in the file, after Disabled and after Not Configured, only when the policy has both a value name and
  a disabledList (`B/Pol_Value_BothLists` steps 2 and 3). In every other shape Disabled writes `**del.` for them and Not
  Configured removes them (`B/Pol_Value_EnabledListOnly`, section 18 item 11). The disabledList items always leave with Not
  Configured.

## 3. Element kinds

For every element: an absent value (not in the edit) is "empty". A required element that is empty is a `Required`
problem. An optional empty text writes an empty REG_SZ and an optional empty multi text writes one NUL (`B/Pol_Amp_LabelDouble`
step 1, `B/Pol_MultiText_Basic` step 1); an optional empty element of another kind removes its value and writes no
instruction (*no capture*: the boxes of classic always have a value to save, `E/Decimal_Empty`). An enum with no item
and a list with no row are refused as `Required` whether the element is required or not (D8, `B/Pol_Enum_DecimalItems`,
`B/Pol_List_Plain` step 7, `C/SharedList_EmptyList`). On read, no record means no value in the snapshot (a
partial set of element values is normal). An element only reads and writes when the policy is Enabled. Disabled and Not
Configured ignore the edit's element values.

### 3.1 boolean

| Shape | Check on | Check off | Reads |
|---|---|---|---|
| trueValue and falseValue | trueValue | falseValue | true or false by equality; no match: absent |
| trueValue, no falseValue | trueValue | remove the value and write `**del.<name>` in its place (`B/Pol_Bool_NoFalseValue` step 3, `B/Pol_Amp_LabelSingle` step 3) | equal: true; no record: false |
| trueList and falseList | DWORD 1 at the value name, then every true item | `**del.<name>` in place of the value, then every false item; the true items stay (`B/Pol_Bool_TrueFalseLists` steps 2 and 3) | all true items match: true; all false items match: false |
| trueList only | true items | `**del.<item>` for each true item (*engine*) | match: true; else false |
| no values at all and a value name | DWORD 1 | `**del.<name>` in place of the value, no DWORD 0 (`B/Pol_Amp_LabelSingle` step 3) | equal to 1: true; no record: false |
| no value name | nothing | nothing | absent |
| string values | REG_SZ | REG_SZ | exact |

Items of a list can sit in different keys. The unchecked delete instruction takes the place of the value, so the record
keeps its position (`C/Booleans_ReverseOrder` step 2 keeps Zeta before Alpha). The true list stays when the box is unchecked and
has a false list. Disabled writes the unchecked side of every box (section 18 item 8).

A boolean with a value name whose `trueValue` or `falseValue` is a `longDecimal` writes REG_QWORD (8 bytes) and reads its
record as a number of up to 8 bytes (L3, test `Boolean_LongDecimalValues_ReadBackFromTheEightByteRecord`). Without a
`longDecimal` literal the record is read up to 4 bytes, as before.

### 3.2 decimal (DWORD) and longDecimal (QWORD)

- Writes DWORD, or QWORD for longDecimal. With `storeAsText` both write REG_SZ holding the invariant decimal digits
  (`B/Pol_Decimal_StoreAsText`).
- Range: `minValue` default 0, `maxValue` default 4294967295 for decimal and 18446744073709551615 for longDecimal. Below the
  minimum is `BelowMinimum`, above the maximum is `AboveMaximum`; both carry the limit. `soft` does not change the
  range check (`E/Decimal_Soft_OutOfRange`: classic holds a soft number inside its limits too).
- Reads: data of at most 4 bytes (decimal) or 8 bytes (longDecimal), whatever the type (`D/WrongType_LongAsDword`,
  `D/WrongType_DecimalAsString`); with `storeAsText` the data is read as text and digits that do not parse give 0
  (`D/WrongType_StoreAsTextAsDword`). Longer data: absent.
- A value above the 32-bit range in a template literal is written as QWORD (an edge the schema allows).

### 3.3 text

- REG_SZ; REG_EXPAND_SZ when `expandable`. The string is stored with one terminator.
- Empty text is empty (see above). A NUL character is `InvalidCharacter`.
- No length rule in the validator: classic saves a set text longer than `maxLength` (`E/Text_TooLong_SetText`) and the box
  cuts typed text at `maxLength`, 1023 when none is declared (`E/Text_TooLong_Typed`).
- Reads: REG_SZ and REG_EXPAND_SZ both give the text, up to the first NUL, whatever `expandable` says
  (`D/WrongType_ExpandableAsPlain`).

### 3.4 multiText (REG_MULTI_SZ)

- Data is each line followed by NUL, then one more NUL. Empty lines are dropped: an empty line in the
  data would end the value for a program that reads it. Classic refuses the text with a message instead (*engine*), a
  declared difference. No lines left is empty.
- `maxStrings` counts non-empty lines (`TooManyLines`). `maxLength` is the limit of one line (`TooLong`), as the ADMX schema
  documents it. Until 0.4.1 it was compared with the whole text, so two entries of 30 characters under a limit of 50 were
  refused as "characters per line", and a policy such as "Use enhanced Boot Configuration Data validation profile" could not
  hold more than one or two entries. Classic saves two lines of 15 under a limit of 20 with no message (capture of 0.4.2) and
  refuses one line of 25 (`E/MultiText_Limits` step 2). A line of exactly the limit is accepted. The tests
  `MultiText_TooManyLines_AndTooLong` and `Sec03_4_MultiText_Limits` held the old rule and were changed.
- Reads: lines split on NUL, the final terminator dropped, for REG_MULTI_SZ only; any other type reads as an empty box
  (`D/WrongType_MultiAsString`).

### 3.5 enum

- The edit holds an item index. An index outside the items is `InvalidChoice`.
- Writes the item's value at the element's value name (decimal as DWORD, string as REG_SZ), then the item's value list.
  Values of the other items' value lists stay: choosing another item keeps the earlier lists
  (`B/Pol_Enum_ItemValueList` steps 3 and 4).
- Reads the first item whose value equals the record and whose value list is complete. When the value matches an item and
  no item has its list complete, the first item shows (`D/EnumValueList_ItemC`, `D/EnumValueList_ItemAPartial`). No
  record, or no match (a foreign value): absent (`D/Mismatch_EnumUnknownItem`, `D/EnumValueList_ValuesWithoutChoice`).
- An item with no value writes only its value list. An element with no value name writes only the value list.

### 3.6 list

- The list owns its whole key. Entries are string values (REG_SZ; REG_EXPAND_SZ when `expandable`).
- Names (OQ-06, `PolicyRules.ListEntryName`; `B/Pol_List_*`):
  - `explicitValue`: the entry's name and value as given; a missing name is `EntryNameMissing`.
  - `valuePrefix` present, even empty: `Prefix1`, `Prefix2` and so on, one-based, in entry order. An empty prefix gives
    `1`, `2` (`B/Pol_List_EmptyPrefix` step 2).
  - no attribute: the name is the data (value name = data).
- Empty entry data is `EntryEmpty`. Two entries with the same name (case-insensitive) are `DuplicateEntry`. A name that
  starts with `**` or holds NUL is `InvalidCharacter`.
- Non-additive (default): the key holds `**delvals.` and then exactly the new entries, in order, after the write
  (`B/Pol_List_Plain`, `C/SharedList_OneThenTwo`; section 7). When the existing values already equal
  the new entries (name, type, data, order) they are not rewritten.
- Additive: the key keeps the values the policy does not own and gets the entries; section 7
  (*no capture* has a foreign value there, gap GAP-03).
- An empty list is refused as `Required` and writes nothing, required or not (D8: `B/Pol_List_Plain` step 7,
  `C/SharedList_EmptyList`). The Show Contents box refuses an empty list, so the list a dialog shows keeps its stored rows.
- Reads: every non-instruction record of the key, in model order, as (name, data). A plain list takes only records whose
  name equals the data (`D/List_PlainValues`, `D/List_PlainOtherNames`, `D/List_AdditiveValues`); prefix, explicit and
  policy-value-name lists take any name. A list-only policy is Enabled when the key has an entry.
- Disabled removes every value of the list key and writes `**delvals.` (`B/Pol_List_Plain` step 5, `B/Pol_List_Additive` step 5; section 7).
  A `**delvals.` record in the list key reads as Disabled when no entry is there
  (`B/Pol_List_Plain` step 5, `D/List_WithDelvals`).
- Two policies that share a list key read the same entries. Not Configured on one removes every value of the key and
  its `**delvals.` (`C/SharedList_DisableAndShrink` step 6).

## 4. Order of records

Inside one apply: stale removals first, then the policy value, the enabledList or disabledList, then the elements in
template order (an enum writes its value before its value list, a boolean its true or false side), then delete
instructions. The policy value and the list items: a value set to different data moves to the end of its key (*probe-confirmed*) and a
value with identical data stays. An element keeps its place (`C/Elements_ReverseOrder`, `C/Booleans_ReverseOrder`). Two writes
to one name are one record with the last data (section 18 item 12).

## 5. Other documents and foreign data

- Shared key (several policies with a value name in one key): each policy touches only its own names.
  *Probe-confirmed* order: enabling Zeta then Alpha, then disabling Zeta, gives Alpha then Zeta.
- Foreign values in the key (names no template names) stay byte for byte and are not in `OwnedRecords`.
- `OwnedRecords` lists, per policy: every existing value record at a name the policy writes, every `**del.` and
  `**soft.` record for those names, and every record of a list key. The result list and "Extra Registry Settings" use it.
- Class Both: the policy reads and writes each document on its own; an Enabled machine side says nothing about the user
  side.
- A value name starting with `**` that `PolDocument` refuses throws `ArgumentException` from the document call. This is a
  template fault the loader should have refused; the apply may then be partial. It is not a user error. A key with a
  leading backslash is not refused: the save succeeds and writes no record for it (section 12, capture
  `K/KeyLeadingBackslash_Enable`).
- A document that changes between `Read` and `Apply` is fine: `Apply` reads the document it is given, and the save
  sequence rereads the files under the lock (contract, "Save sequence").
- `Apply` with a policy that has no value name, no list and no elements (Enabled) writes nothing and reports no change.

## 6. What the tests assert

- The probe replay on `Pol_Shared_Zeta` and `Pol_Shared_Alpha`, and on `Pol_Value_Decimal` and `Pol_Value_EnabledOnly`:
  bytes after every step, `HasChanges` after a no-change apply.
- Each element kind written and read back, and Disabled and Not Configured for every shape in the table above.
- Validation: out of range, too long, required empty, wrong kind, unknown element, invalid choice, list problems.
- Foreign values and instructions that stay, wrong types, class Both on two documents, a shared list key.

## 7. List instructions: `**delvals.` and additive lists (piece E1b/E4b)

ADMX meaning (Microsoft ADMX schema): `additive="false"` (the default) replaces the values of the list key; Group Policy
expresses that as a `**delvals.` record in the key, in front of the entries. `additive="true"` adds to the values that
exist and leaves the values the policy does not own alone. The record is REG_SZ, size 4, data `20 00 00 00`
(`PolDocument.AddDeleteValuesInstruction`, failure modes in `docs/failure-modes/gpo-pol.md` 2.5a). The rules come
from the lists of capture group B, the shared lists of group C and group D for reading; what no capture shows is marked.

### 7.1 Writing

| Edit | Non-additive list | Additive list |
|---|---|---|
| Enabled with entries | clear the values of the key, `**delvals.` at the front, then the entries in order. When the values already equal the entries only `**delvals.` is ensured | set the entries; values that are not entries stay; remove the entries in `ListValue.Removed` that still hold the data; remove a `**delvals.` of the key (*no capture* of either: gaps GAP-03 and GAP-04) |
| Enabled with no entries | refused as `Required`; nothing is written (section 3.6, D8) | the same: refused as `Required`, nothing is written, `Removed` entries included (section 3.6, D8) |
| Disabled | remove every value of the key, write `**delvals.` | the same: the policy cannot tell its own values from foreign ones, so it clears the key like the non-additive list |
| Not Configured | remove every value and the `**delvals.` of the key | the same |

Failure modes and the chosen behavior:

1. **`**delvals.` position.** First record of the key, before the entries and before any other instruction (gpo-pol 2.5a
   item 1). A later entry change keeps `**delvals.` where it is and re-appends the changed entries behind it.
2. **Repeated apply.** `**delvals.` never stacks (one record per key); an apply that finds the key already in the
   written shape changes nothing (`Changed` false, `HasChanges` false).
3. **`**delvals.` plus a later value move.** Changing one entry moves only that entry to the end of the key, behind the
   other entries. `**delvals.` stays first.
4. **Soft record on a key that already holds the value.** Lists never write `**soft.`. A `**soft.` record that exists in
   a list key is kept by Enabled and Disabled, and ignored by the reader (it is an instruction). The exception is the
   existing per-value rule: writing an entry named `a` removes `**del.a` and `**soft.a` first, like any value write. Not
   Configured keeps the record too: it removes the values and `**delvals.` only. `OwnedRecords` still lists it.
5. **Case.** `**DELVALS.` in a loaded file is the policy's `**delvals.`: the reader finds it, and a write keeps its
   spelling when it is first and canonical, otherwise replaces it.
6. **A key whose only record is `**delvals.`.** A list-only policy reads Disabled with no element values
   (`B/Pol_List_Plain` step 5); a policy with a value name takes its state from its own value only.
7. **Not Configured removes the `**delvals.`.** After Not Configured, a list key that held only the policy's records is
   gone and the document can be empty. Instructions that are not `**delvals.` stay.
8. **Two policies share a list key (one additive, one not).** Each read sees the same entries and the same `**delvals.`.
   Enabling the non-additive one replaces the key, so the additive one's entries are gone and it reads the
   replacement; enabling the additive one afterwards removes the `**delvals.` and keeps the non-additive one's entries
   (it cannot know which values are whose). Not Configured on either removes the whole key. This is the cost of the
   shared key: a policy can only be sure of values it wrote itself, and it learns that from `ListValue.Removed`, which the
   dialog fills with the entries the user deleted.
9. **Additive removal is conservative.** An entry in `Removed` is removed only when the key holds a string value of that
   name (the entry's stored name, or its data when it has none) with the same data, and the name is not also an entry of the
   new list (compared ordinally, item 15). A value whose data differs (someone else changed it) stays. For an implicit list with `valuePrefix` present,
   including an empty prefix, the UI reports an old row as kept only when its old name and data still match a final row's
   generated name and data (`PolicyRules.ListEntryName`). Deleting or reordering a row can shift later generated names; if
   removal only compared data, a shifted row could leave its old value name behind. Duplicate data is evaluated per generated
   name. `explicitValue` lists compare names case-insensitively; lists with no prefix preserve the existing data comparison.
   `Removed` of a non-additive list is ignored because the replace removes everything.
10. **Unknown `**` instructions in a list key** are never touched by any state: not removed, not moved. They are
    owned records (`OwnedRecords`) but not entries.
11. **Reader.** `**delvals.` is an instruction: never an entry, always an owned record of the list policy of its key
    (every record of a list key is owned). A `**delvals.` behind the entries (a file not written by this engine) still
    reads Enabled with the entries.
12. **A prefixed additive list shrinks or reorders.** For old rows `alpha`, `bravo`, `charlie` stored as `Item1`, `Item2`,
    `Item3`, deleting `bravo` leaves `alpha` at `Item1` and writes `charlie` at `Item2`. The removed set must include old
    `Item2=bravo` and `Item3=charlie`, or stale `Item3=charlie` survives because the writer protects desired names. Deleting
    the first row and reordering have the same risk. The writer's conditional data check still preserves a concurrently
    changed old value. Reapplying the final list after a successful apply must be stable.
13. **An edited row of a prefixed additive list keeps its place (L1).** In `Item1`, `Item2`, `Item3`, changing the data of
    `Item2` writes the new data at `Item2`. The rows before and after it keep their records and their order, and the
    record order after a `Registry.pol` round trip is the same as before the edit. Moving the row to the end of the key
    would renumber the rows behind it. The writer passes `inPlace` for the rows of an additive list. Test:
    `AdditiveValuePrefix_EditingTheMiddleRow_KeepsTheRowOrderAfterRegistryPolRoundtrip`.
14. **Removing a middle row of an unprefixed additive list (L1).** The name of a row is its data, so removing `bravo` from
    `alpha`, `bravo`, `charlie` leaves `alpha` and `charlie` in that order, also after a round trip. A changed row has a
    new name, so it is appended, and the rows before it keep their order. Test:
    `Additive_RemovingTheMiddleRow_KeepsTheOtherRowsInOrderAfterRegistryPolRoundtrip`.
15. **A case-only change of an additive entry (L2).** The name is the data, so changing `Alpha` to `alpha` must remove the
    record `Alpha` and append `alpha`. Names of removed entries are compared ordinally with the names of the new entries,
    so the removed `Alpha` is not kept for the new `alpha`. Removals run before the writes in one apply, so the old
    spelling is gone before the new one is appended and only the new record remains. A record whose name differs from its
    data is not an entry of a plain list, so a leftover `Alpha` would read the policy as Not Configured. Test:
    `Additive_CaseOnlyEditOfAnEntry_ReplacesTheOldSpelling`.

### 7.2 Changed expectations

Tests that asserted the previous, non-ADMX behavior were updated, not removed:

- `List_Plain_NameIsTheData_AndAReplaceRewritesTheKey` now expects `**delvals.` first in the key.
- `List_Additive_FollowsTheAdditiveRule` expects the foreign value to stay.
- `List_UnderAPolicyValueName_WritesTheSwitchAndTheList` and `PolicyStateFlowTests`: Disabled on a list writes `**delvals.`
  and a list-only policy reads Disabled instead of Not Configured.

## Blind review additions

Added by the blind test-first pass (tests in `tests/Bwc.Policy.Tests/Blind/StateBlindTests.cs`). Each item is a way the
reader, writer or validator could fail that the sections above do not state.

### 8. Arguments and purity

- `Read`, `Apply` and `Validate` throw `ArgumentNullException` for a null policy, document or edit.
- `Read` never changes the document: the bytes and `HasChanges` are the same before and after.
- Element ids of an edit are matched ignoring case (the edit's dictionary is case-insensitive) and the snapshot answers
  the same. A problem carries the id as the caller gave it for an unknown element.

### 9. Idempotence and round trips

- Applying the same edit twice gives `Changed` false the second time and `HasChanges` false on a document that was parsed
  from the bytes of the first apply. This holds for Enabled, Disabled and Not Configured, for every shape in section 1 to 3.
- Not Configured on a document that holds only this policy's records leaves an empty document (`IsEmpty`). Not Configured
  on a document that holds nothing for the policy reports `Changed` false.
- Enabled with values then read gives back the same element values (round trip), for every element kind, including text
  with characters outside the basic plane and with leading or trailing blanks.

### 10. Several problems in one edit

`Validate` and `Apply` list every problem of the edit, in the document order of the elements of the policy (where an
unknown element id sits in that order is not specified), not only the first. When there is at least one, the document bytes are unchanged, whatever
the other elements held.

### 11. Number edges

A longDecimal accepts `ulong.MaxValue` without `maxValue`. A decimal without `maxValue` rejects 4294967296 as
`AboveMaximum` with the limit 4294967295. A decimal at `minValue` and at `maxValue` is valid. The limit in a problem is the
limit that was broken.

### 12. Names compare ignoring case

A record is found whatever the case of its key and value name in the file (`PolDocument` semantics), so a file written
with other spelling of the key still reads the same state. Writes keep the spelling the document already has.

Backslashes at the ends of a key (captures group K):

- A key that ends in a backslash in the file reads as the trimmed key (`K/KeyTrailingBackslash_ReadAsWritten`):
  `PolicyStateReader.Read` reads from a copy with the trailing backslashes removed (`PolKeySpelling`).
- A save that changes something rewrites those keys without the trailing backslash (`PolDocument.TrimTrailingKeyBackslashes`,
  `K/KeyTrailingBackslash_Enable`); a save that changes nothing leaves the file alone. A key with a trailing backslash
  in the template is written trimmed.
- A `Registry.pol` that holds a key starting with a backslash is refused when the store opens it
  (`PolFormatReason.KeyLeadingBackslash`, `GpoStoreFailure.Malformed`, `K/KeyLeadingBackslash_ReadAsWritten`). Only that
  one shape is refused; the general strictness of the reader (D9) belongs to E6c.
- A policy whose template key starts with a backslash is saved and no record is written for it (`PolicyStateWriter`,
  `K/KeyLeadingBackslash_Enable`); `Changed` is false and `PolicySave.Save` still writes, because the state shown changed.

### 13. Order of elements in the output

Elements are written in template document order, not in name order, even when they share a key
(`Pol_Shared_ElementsReverseOrder` writes `Gate`, then `ZetaElement`, then `AlphaElement`). Two checks of one policy in
reverse name order (`Pol_Bool_TwoChecksReverseOrder`) are written `ZetaCheck` then `AlphaCheck`.

### 14. Foreign instructions

A `**del.<name>` of a value that this policy does not name, in a key this policy uses, is never touched by Enabled,
Disabled or Not Configured of this policy, and is not in `OwnedRecords`.

### 15. A template fault reaches the document call

A policy whose value name starts with `**` makes the document refuse the call (section 5). The exception is
`ArgumentException`. A policy whose key has a leading backslash writes nothing and does not throw (section 12). The loader may accept such a template (it only limits length), so the
engine must not turn it into a silent write of a wrong record.

### 16. Saving

The one save that applies an edit and its comment to the files, and the replay of the captures against it, are in
`docs/failure-modes/policy-save.md`.

### 17. Crafted files (group D, E6c)

The 113 cases of group D put one crafted `Registry.pol` (two files for the class Both and the user cases) in front of
classic, read the state its dialog shows for the affected policies, then saved one unrelated policy and cleared it. The
dialog states are `before.state` of each `editPolicy` operation. `PolicyStateMatrixTests` compares the engine's reader with
them and `PolicyGoldenReplayDETests` compares the files after the saves (policy-save.md, M and X). The families and the
ways the reader can fail each:

| Family | Cases | Way it fails | Expected |
|---|---|---|---|
| Duplicates | `D/Dup_Identical`, `D/Dup_DifferentFirstWins`, `D/Dup_DifferentLastWins`, `D/Dup_NonAdjacent`, `D/Dup_Key_TwoBlocks`, `D/Dup_DelBetween`, `D/Dup_DelBetweenDifferent`, `D/Dup_DelvalsBetween` | The first record wins where classic read the last (or the other way round), the state follows a delete record that sits between two values, or the unrelated save keeps both records. | The state of the dialog; the save drops the earlier record (one record per key and name afterwards). |
| Delete and soft records | `D/Del_Only`, `D/Del_OtherName`, `D/Del_ThenValue`, `D/Del_DisabledValuePolicy`, `D/Value_ThenDel`, `D/Soft_Only`, `D/Soft_WithValue` | A lone `**del.` reads as Disabled for every policy, a delete record before or after the value is ignored, a soft record counts as the value. | D7 of the plan: a policy with an enabled value only reads a lone delete record as Not Configured; with a value name and both values it reads Disabled. The order of delete record and value decides which one is the state. |
| `**delvals.` and key instructions | `D/Delvals`, `D/Delvals_After`, `D/Instruction_KeyLevel`, `D/Instruction_Unknown`, `D/Instruction_UnknownAlone` | A `**delvals.` record changes the state, a key-level instruction is turned into a policy record, an unknown instruction alone in an unknown key is dropped. | The states of the dialog; unknown instructions stay in the file. |
| Value mismatch | `D/Mismatch_*` | A value that is not the enabled or the disabled value reads as Enabled or as Disabled, a decimal outside the range shows the stored number, a string compared with another letter case matches. | The states of the dialog; the dialog shows a decimal held inside its range; the string comparison follows the capture of `D/Mismatch_StringCase`. |
| Wrong types | `D/WrongType_*` | A flag stored as a string, binary, a qword, eight bytes or a short size reads as the policy value; a list entry or a text of the wrong type shows. | Each case the state of the dialog. |
| Partial values | `D/Partial_*` | A policy with a value name and elements reads Enabled from the gate alone, or elements with no gate read Enabled; a check box with no value shows the wrong state. | The state of the dialog for each shape of OQ-03. |
| Lists | `D/List_*`, `D/EnabledList_*`, `D/DisabledList_*`, `D/BothLists_*`, `D/EnumValueList_*` | A list key with a `**delvals.` record, gap names, word names or entries of the wrong type is read as another state. | The state of the dialog (OQ-06). |
| Case | `D/Case_*` | A key or value name in other letter case is not matched. | Matched ignoring case; the state of the dialog. |
| Order | `D/Order_*` | The unrelated save reorders keys or values that classic left in place. | The byte compare of the replay. |
| Foreign | `D/Foreign_*` | See policy-save.md, F. | Kept. |
| User and both | `D/User_*`, `D/Both_*` | The user flag is read from the machine file, a class Both flag from the other side. | policy-save.md, M2. |

### 18. The policy value and the elements at one value name (0.4.2)

Classic was asked again for release 0.4.2. Two real policies were saved in its dialog, the file was kept, and the list
and the reopened dialog were read: "Specify the time of day to run a scheduled scan" (Enabled, 120) and "Windows Defender
Firewall: Allow logging" (Disabled). The rules behind them were then read from the dialog engine of classic
(`Microsoft.GroupPolicy.AdmTmplEditor.dll`, its state and save methods). Rows marked *capture* have a file and a dialog,
rows marked *engine* only the engine. Tests: `PolicyClassicStateRuleTests`.

How the reader can fail:

1. **An element stores its value at the value name of the policy.** More than 70 Windows policies do that (the scan time above has
   one value name for the policy and for its number). A reader that compares the value with 1 shows Not Configured for 120, for
   the third item of a drop-down list and for the lines of a multi-line box. Expected: the policy declares no value, so
   its value is read as a number of at most four bytes, whatever the elements and lists of the policy are: not zero is
   Enabled, zero is Disabled (*capture* for 120 and the third item, `D/Mismatch_Flag*` for a policy with no elements).
2. **A saved zero.** The same policy with the number 0 or an item whose value is 0 reads Disabled, although it was saved as
   Enabled. Classic does the same (*engine*, and `D/Mismatch_FlagZero`). Reading Enabled would be a guess about a file that
   holds the bytes of a Disabled policy.
3. **Declared values.** A policy that declares an enabled or a disabled value keeps the comparison with those values, also
   when an element uses the same value name (three policies of `DataCollection.admx`): 1 is Enabled, 0 is Disabled and 2 is
   Not Configured. The number rule must not reach them.
4. **Data longer than four bytes at that name** is no number, so classic reads the policy as Not Configured (*engine*,
   `D/WrongType_FlagEightBytes`). One Windows policy saves such data itself: the lines of "Virtual Component Process Allow
   List" (App-V) use the value name of their policy. Classic then hides lines that are in force. This product reads the policy
   as Enabled when the element at that name holds a value, and shows its lines. This is a wanted difference. Data that no
   element of the policy reads stays Not Configured.
5. **The disabled list is asked after the elements.** A Disabled policy whose elements leave a value (an unchecked box with
   a declared false value) reads Enabled. Expected for a policy with no value name, in this order: the enabled list in full is
   Enabled, the disabled list in full is Disabled, then the elements (*capture* for the firewall policy, *engine*).
6. **A lone delete instruction next to a list.** A policy with elements and an enabled or disabled list, whose elements hold
   only `**del.` records, reads Not Configured, so a policy that was just disabled looks untouched. Expected: with no value name, any
   element that holds a value other than an unchecked box is Enabled; else any unchecked box or any `**del.` of an element is
   Disabled, whatever lists the policy declares (*capture* for the firewall policy). Only the value name of an element
   counts: the `**del.` of an enabled list item says nothing (`B/Pol_Value_EnabledListOnly`).
7. **An enum item whose value is the delete element.** Its save leaves `**del.<name>`, and Disabled leaves the same record. A
   reader that takes the item over the instruction as a value shows Enabled for a policy that was disabled ("Configure which
   channel of Microsoft Edge to use for opening redirected sites"). Expected: the instruction alone is Disabled (*capture*).
   When another element says Enabled, the box still shows that item, so a second save does not ask for a choice again.

How the writer can fail:

8. **Disabled and a check box with a declared false value.** 110 Windows policies have one. Classic clears the box and saves
   it, so the file holds the false value, not `**del.<name>` (*capture*: DWORD 0 for both boxes of the firewall policy). A
   false list is written the same way; a box that has only a true list writes `**del.` for its items (*engine*).
   A box with no false value still writes `**del.` (`B/Pol_Amp_LabelSingle` step 4).
9. **A list item and an element name one value.** The disabled list of the firewall policy asks for the string `0` where the
   boxes save DWORD 0. The elements are saved after the lists, so the element has the last word: DWORD 0 stays
   (*capture*), and the drop-down of "Set time limit for disconnected sessions" leaves `**del.MaxDisconnectionTime` in place of
   the string `0` of the list (*engine*).
10. **A declared disabled value and an element name one value.** The three `DataCollection.admx` policies again. The engine
    of classic would delete the disabled value it has just written and then show Not Configured. This product keeps the
    declared value: the file then holds what the template asks for and the state stays readable. This is a wanted
    difference. It is about that one value name and not about the element. An element there can have more values: the value
    list of an item, the lists of a check box. A writer that leaves the whole element out keeps them in force under a policy
    that shows Disabled (the value list of the first item stayed). Expected: the rest of the element is treated as in every
    other policy. The values of the first item get `**del.` (`B/Pol_Enum_ItemValueList` step 5), the false list of a check box
    is written, and a true list with no false list gets `**del.` (item 8). The declared value also stays when a list of an
    element with another value name names it. No template of Windows has such a list: a scan of its 3568 policies finds the
    three above, and none of them has a list (2026-12-25).
11. **The enabled list of a policy with a value name and no disabled list** ("Text size" of Internet Explorer). Disabled left
    the items as they were, and so did Not Configured, so the values stayed in force. Expected: Disabled writes `**del.` for each
    item, Not Configured removes them (*engine*). A policy that declares a disabled list keeps its enabled items
    (`B/Pol_Value_BothLists`).
12. **One name written twice in one save.** The value of the policy (DWORD 1) and then the number of its element. A writer that
    sets both one after the other moves an unchanged value to the end of its key, so OK without a change writes the file.
    Expected: one write with the last data, and a repeated save changes nothing. The same holds for a value and a delete
    instruction at one name: the last one is the only one that is planned. The instruction of an Enabled policy (an item
    whose value is the delete element) keeps its place, as an unchecked box does, or the same OK would move it each time.

What reads back in another state than it was saved, after these rules: a policy whose only elements are unchecked boxes
(`B/Pol_Bool_TrueFalseValues`), a zero as in item 2 or a declared disabled value as in item 3, a policy whose every choice is
a delete item as in item 7, and a policy with an enabled value or list and no disabled one after Disabled
(`B/Pol_Value_EnabledOnly`, `B/Pol_Value_EnabledListOnly`; its `**del.` records also stay after Not Configured). Classic does
the same in each. One policy keeps its state and loses a choice: the item "Custom" of the BITS transfer policy for
costed networks has the value 255 and a value list that deletes that same value, so the file holds only `**del.<name>` and
the box opens with no choice of its own (*engine*).

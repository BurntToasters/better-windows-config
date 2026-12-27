# Task Scheduler engine failure modes

This inventory covers `Bwc.TaskScheduler`: reading folders, tasks and running instances, the task
model, saving, commands, the write policy and the static write guard. It was written before the
engine. The evidence is the interface probe,
`docs/parity/oracle/taskschd/api-behavior.json`; names in capitals are its case ids.

The engine works on the XML text of a task. It parses the text that Windows stores, changes only the
edited parts and hands the text back. The probe shows that this is exact: an unchanged text comes back
identical (UPDATE-text-unchanged), and one edit changes one field (UPDATE-text-one-field).

## A. Connection and reads

- **A1. A read failure looks like an empty scheduler.** A stopped service, a refused connection or a
  missing folder must raise `TaskSchedulerException` with the operation and the original code. An empty
  list means that the folder is empty.
- **A2. One unreadable task hides the others.** A task can vanish between the listing and the read, or
  refuse the read. The listing keeps a record for it with the error and goes on. A task whose name could not
  be read, either, gets a path of its own that no real task can have, so two of them do not become one.
- **A3. One unreadable folder hides its siblings.** The same rule for folders: the folder is shown with
  its error.
- **A4. Hidden tasks are lost without a notice.** Windows lists hidden tasks only on request
  (SETTING-hidden). The engine always requests them and marks them. The view decides what to show.
- **A5. This computer is addressed by its name.** With normal rights Windows refuses a connection by
  "localhost", an address or the own name (CONNECT-*). The engine turns every spelling of this computer
  into a connection without a name.
- **A6. A wrong computer name blocks the window.** A connection to an unknown name can take long. All
  calls run off the UI thread, and the view can drop the wait. A late result is discarded.
- **A7. A result reaches the wrong computer.** Every manager is bound to one computer. A result belongs
  to the manager that made it.
- **A8. COM objects are used after the end of their service.** A restart of the service makes old
  objects fail with an RPC error. The engine keeps no task or folder object between two calls. It keeps
  only the connection and makes a new one once when Windows says that the old one is dead. A write is
  never sent again after such an error, because it may have worked.
- **A9. COM objects leak.** A refresh makes hundreds of objects. The engine releases each one when it
  has read it and does not wait for the garbage collector.
- **A10. "No time" is shown as a date.** A task that never ran reports 1999-11-30, one without a next
  run reports 1899-12-30 (RUN-times). The engine reports both as no value.
- **A11. Times are shifted.** The interface reports local times (RUN-times-local). The engine marks them
  as local and does not convert them again.
- **A12. An unknown state is shown as Ready.** Unknown numbers for state, logon type, rule or level stay
  what they are and are shown as unknown.
- **A13. The number of missed runs, the last result or the state is read for a different moment than
  the definition.** They are a snapshot. A command reads the task again and does not trust the list.
- **A14. A cancelled read goes on.** The token is checked before each folder and task. A cancelled read
  returns nothing.
- **A15. The list of running tasks needs rights for other users.** The engine returns what Windows
  returns and does not claim that the list is complete.

## B. Task model

- **B1. A part that the model does not know is lost.** The model is a view of the XML text. Unknown
  elements, attributes and namespaces stay in the text at their place. A task that is opened and saved
  without an edit is not written at all.
- **B2. An unknown trigger or action is edited or reordered.** A trigger or action of an unknown kind
  has its own model type without setters. It can be deleted or, for an action, moved as a whole.
- **B3. The order of elements is wrong after an edit.** Windows accepts another order inside a trigger
  (TEXT-order), but this is not proven for every element. The model writes a new element at the place
  that the schema names.
- **B4. A default value is written as if the user had set it.** An element that is missing has the
  default of Windows. Reading a default must not add the element. Setting a field to the value it
  already has changes nothing.
- **B5. The defaults of the model are not those of Windows.** Examples: time limit 72 hours, "stop on
  battery" on, "start when available" off, priority 7 (DEFAULT-new). The table of defaults comes from the
  probe and is checked against it by the contract test.
- **B6. A duration is read wrongly.** Windows accepts days, hours, minutes, seconds and weeks and refuses
  months, years, fractions and negative values (DURATION-*). The model reads exactly the accepted forms.
  A text that it cannot read is shown as it is and stays unchanged. `PT0S` means "no limit" for the time
  limit and must not become "zero minutes".
- **B7. A duration that no list offers is changed by opening the dialog.** The model keeps the exact
  value. The view shows it as an additional entry.
- **B8. A start time changes its meaning.** Three forms exist: without an offset (local time), with "Z"
  and with an offset (one moment for all time zones). Windows rewrites the last two to the offset of this
  computer (TRIGGER-time-utc). The model keeps the form when only the time is edited.
- **B9. The offset is taken from today instead of from the date.** A start time in July has another
  offset than one in December. The conversion uses the offset that is valid at the date itself.
- **B10. A local time does not exist or exists twice.** On the day when the clock changes, Windows
  accepts the missing hour as text (START-spring-gap). The model keeps the text and does not normalize it.
- **B11. Numbers and dates use the culture of the user.** The XML text always uses the invariant culture
  and the Gregorian calendar.
- **B12. A text is changed.** Windows removes white space at both ends and turns CR LF into LF (TEXT-*).
  The model sends LF. The check after the save applies exactly these two rules to the texts that Windows
  treats this way, and no other rule.
- **B13. A character that XML does not allow is typed.** The model refuses it with the name of the field
  before the save.
- **B14. Several principals or an action context.** Windows uses one principal. The model edits the one
  that the actions name and leaves others alone.
- **B15. The account is a name, a SID or missing.** The model keeps the form that it finds. A SID that
  cannot be resolved is shown as the SID.
- **B16. An external entity or a very large file.** An imported file is read without a DTD, without
  external sources and with a size limit. A task that Windows stores is read with the same settings.
- **B17. The declaration of an imported file does not match.** Windows refuses a text with a UTF-8
  declaration (TEXT-declaration-utf8). The engine reads the file by its byte order mark or declaration and
  hands Windows a text without a wrong declaration.
- **B18. The version of the definition is too low for a new part.** Each setting has a lowest level. The
  model reports the conflict with the name of the setting and does not raise the level by itself.
- **B19. Lowering the level loses parts.** Windows refuses it (UPDATE-lower-version). The engine passes
  the refusal on and removes nothing.
- **B20. A text is a reference to a resource.** Most tasks of Windows store author, description and source
  as `$(@file,-number)` (API-022). Shown as it is, nobody can read it. The engine gives the stored text and
  the resolved text. A reference that cannot be resolved is shown as it is, like classic does.
- **B21. Opening and saving such a task replaces the reference.** The reference stays in the document until
  the user types another text. The resolved text is never written by itself.
- **B22. A reference names a file on the network or a device.** Resolving it would send the sign-in data of
  the user to another computer. Only a full path on a drive of this computer is resolved, and the file is
  opened for its resources only.
- **B23. A custom event query is shown as the basic form.** The basic form has one log, one source and one
  event number. A query that holds anything else would lose it on the next save. Only a query that the
  basic form gives back exactly is read as one. Every other query is custom.
- **B24. A log or source name breaks the basic query.** Names can hold an apostrophe or an ampersand. The
  text is escaped for XML, and a source with both kinds of quotes is refused.

## C. Saving

- **C1. A change of another program is overwritten.** Before a save the engine reads the task again and
  compares its text with the text that was opened. A difference raises a conflict. Nothing is written.
- **C2. The task was deleted meanwhile.** A save of an opened task uses the update flag alone, so a
  deleted task is not made again by accident. The result is "not found" (UPDATE-update-only).
- **C3. A new task replaces an existing one.** A new task uses the create flag alone. A name that exists
  is refused (UPDATE-create-only). Replacing happens only after a separate confirmed request.
- **C4. A name that differs only in case.** Windows treats it as the same task (NAME-case). The check for
  an existing name ignores case, too.
- **C5. The save worked but Windows stored something else.** After a save the task is read again and
  compared with the text that was sent, under the rules of B12, B8 and the duration forms. Other
  differences are returned to the caller, which shows them.
- **C6. The comparison reports a difference that is none.** Windows adds the path to the registration
  information, can order elements, leaves out an element that has its default value, and stores the SID
  for an account that was sent by name. The comparison knows these cases by name. It does not ignore whole
  sections. The state of a trigger belongs to them: Windows drops `<Enabled>true</Enabled>`, which many
  files and every trigger that was turned on again have. The setting `UseUnifiedSchedulingEngine` belongs to
  them, too: from version 1.3 on Windows always stores it as on, whatever was sent.
- **C7. The error names no field.** Windows reports a line, a column, the element and its value. The
  engine parses this and returns the element name and the value. An unparsed text is returned as it is.
- **C8. A save without the password fails for a task with a stored password.** Windows refuses a new task
  of this kind without a password (PRINCIPAL-password-without-password, 0x8007052E). Whether it also
  refuses every later save is not proven: no test stores a password. The engine therefore treats every
  save of such a task as one that needs the password. It asks for it through the request and never
  guesses. An empty password and a missing password are different. The type "token or password" needs the
  password, too: without it Windows refuses the save with the same code.
- **C9. A save removes the stored password.** Changing such a task to another logon type removes the
  password from Windows. That is the decision of the user; the engine does not do it as a way around C8.
- **C10. The permissions of the task are lost.** The engine passes no permissions on a save. Windows
  keeps them (UPDATE-text-security).
- **C11. A save starts the task.** An enabled task with the trigger "At task creation or modification"
  runs after each save (UPDATE-registration-fires). This is the meaning of the trigger. The engine does
  not hide it, and enable and disable go through their own call and not through a save.
- **C12. A half-made change stays.** Creating a task is one call. The engine makes no folder on the way,
  although Windows would do it. A missing folder is an error.
- **C13. Two saves of one manager overlap.** Writes of one manager run one after the other.
- **C14. A cancelled save is reported as "not saved".** After the call was sent, cancellation no longer
  matters: the engine finishes, reads back and reports the real result.
- **C15. A save that worked is reported as failed.** A task that is expired and has "delete immediately" is
  gone before the read-back (0x80070002). The result then has the code of the read, and the caller says
  that the task was saved but could not be read again. Windows keeps a hidden rest of it, which blocks the
  deletion of its folder. The engine does not remove this rest, because by then the name could belong to a
  task of another program.
- **C16. Windows saves the task with a warning.** Two codes mean success with a limit: 0x0004131B, not all
  triggers will start the task, and 0x0004131C, the account may not sign in as a batch job. The interface
  of .NET hides them, so the engine asks for the raw code and returns it with the result.

## D. Commands

- **D1. Run reports success but nothing runs.** With "do not start a new instance" Windows accepts the
  call and starts nothing (RUN-again). The engine returns whether a new instance appeared. A quick task can
  be over before anyone can look, so a missing instance is not enough: the last result of the task must
  also be "request refused" (0x800710E0). Both were measured on 2026-12-26.
- **D2. Run of a disabled task or one without "on demand".** Both have their own code (RUN-disabled,
  RUN-not-on-demand). The engine keeps the codes apart.
- **D3. End returns before the task ended.** The engine waits for the end with a limit and reports a task
  that still runs. It never ends a process by itself.
- **D4. End of one instance ends all.** The running list ends one instance by its id. The task command
  ends all of the task.
- **D5. Delete removes the wrong task.** Every command takes the full path. The engine does not use the
  position in a list.
- **D6. Delete of a running task.** Windows allows it (RUN-delete-running); the program can go on, and
  nobody can end it through the Task Scheduler any more: its instance is gone from the list at once. The
  engine reports that the task was running.
- **D7. Delete of a folder with content.** Windows refuses it (FOLDER-4, FOLDER-7). The engine does not
  delete the content on its own.
- **D8. Delete of the root folder.** Refused before the call.
- **D9. A name is not valid.** Empty, only dots, a separator, a forbidden character, or too long
  (NAME-*). Names are checked before the call; what Windows refuses beyond this is passed on. White space
  at the end is kept by Windows (NAME-space-end) and is not trimmed in silence.
- **D10. Several selected tasks, one fails.** The caller runs the command per task and gets one result
  per task. The first failure does not stop the others and does not hide them.
- **D11. Export writes something else than Windows stores.** The file holds the stored text. The encoding
  matches its declaration. An existing file is replaced only as a whole.
- **D13. An imported file has another encoding than it says.** Many scripts write the text of a task, with
  its UTF-16 declaration, as UTF-8. The byte order mark decides, then the bytes themselves, and only then
  the declaration. Bytes that are no text raise an error and never become other characters.
- **D12. Export or import reaches a file that Windows redirects or a device.** The path comes from the
  file dialog. The engine opens regular files only.

## E. Write policy and credentials

- **E1. A change skips the policy.** Every change goes through `TaskManager`, which asks the policy
  first. Only it can make the ticket that the writer needs.
- **E2. A change reaches another computer.** The policy of the shipping build refuses every change when
  the manager is bound to another computer, before Windows is called.
- **E3. The E2E build changes a real task.** Its policy allows only this computer and only paths below
  `\BwcE2E-<run id>`. The run id and the path are matched as a whole. `..`, a second separator, another
  run id and a name that only starts the same are refused.
- **E4. The E2E policy allows an account.** It refuses every request with a password, so no test in the
  run can store one. The elevated run uses the same policy (`taskschd-elevated.md`).
- **E5. The E2E policy is part of the shipping build.** It is compiled only with `BWC_E2E`.
- **E6. A password stays in memory or gets out.** The request holds it as characters that are cleared
  after the call, and the native copy is cleared, too. It is never part of a record, an exception, a log,
  `ToString` or the settings.
- **E7. The engine tries to get more rights.** It uses the rights of the user, never raises them and
  never repeats a call under another account.
- **E8. A refusal is shown as "not found" or as success.** Access denied keeps its code. The reasons that
  need administrator rights are known (inventory API-002), so the view can name them.

## F. Write guard

`scripts/check-task-writer.js` allows changes only in `src/Bwc.TaskScheduler/Native/TaskWriter.cs` and in
named test files with a counted number of calls.

- **F1. A call of the interface outside the writer.** Register, delete, create folder, run, stop, enable
  and set permissions are reported in every other file.
- **F2. A command line tool.** `schtasks`, `at.exe` and the PowerShell commands for scheduled tasks are
  reported in production code. In tests and scripts only the known uses are allowed, by file and count.
- **F3. A direct change of the store.** Writes to the folder of the task files or to the `TaskCache`
  registry key are reported.
- **F4. The guard is wrong or too strict.** Its self-test has one violation per rule, and allowed text
  such as comments and messages.
- **F5. An exception grows.** Each exception names one file, the reason and the number of calls.

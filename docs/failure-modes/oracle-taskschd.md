# Task Scheduler oracle failure modes

The oracle records how classic `taskschd.msc` and the Task Scheduler service of Windows behave, so that BWC can be
compared with facts. It has three parts: a static dump, an interface probe without a window, and captures of the
classic console. This list was written before the tools.

## 1. Static dump (`--tool taskschd --only resources`)

The classic console is a managed snap-in. `TaskScheduler.dll` holds the console part, and `MIGUIControls.dll` holds the
dialogs, the property pages, the wizard and the start page. Both are in the global assembly cache, each with an English
satellite. No Microsoft code is run: the files are read as data.

| ID | Failure | Required result |
| --- | --- | --- |
| TS-1 | An assembly, a satellite or `taskschd.msc` is missing | Name every missing input and write nothing. An older index stays as it is. |
| TS-2 | Windows moves the dialogs to another assembly | The run fails when one of the forms that the inventory needs is missing (`EditTaskDialog`, `TriggerSwitchDialog`, `ActionSwitchDialog`, `CreateTaskWizard`, `TaskHomeMainControl`). An empty dump can not pass. |
| TS-3 | `MIGUIControls.dll` also holds the Event Viewer dialogs | The dump and the index hold only the Task Scheduler forms and the controls that they share. The others are listed as skipped, with the reason. |
| TS-4 | Microsoft text becomes tracked | Only `taskschd-resource-index.json` is tracked. It holds resource names, entry names and types, never a value. The dumps are ignored by Git. |
| TS-5 | The dump of another tool changes | Each tool has its own output folder and run record. |

## 2. Interface probe (`Bwc.Oracle.Capture taskschd probe`)

The probe creates real tasks on this computer, with the rights of the caller. It answers what the engine contract needs:
what works without administrator rights, what Windows changes in a definition, and what a save loses.

| ID | Failure | Required result |
| --- | --- | --- |
| TP-1 | The probe changes or deletes a task that it did not make | Every write takes a path below `\BwcOracle-<run id>`, checked in one place before the call. The run id is made by the probe. There is no option for a path, a name, an account or a program. |
| TP-2 | A probe task runs and does something | The triggers of the probe lie in the past or in the year 2099, and tasks are registered as disabled unless the case is about running. The only program is `%SystemRoot%\System32\cmd.exe /c exit <number>`. |
| TP-3 | A stopped probe leaves tasks behind | The folder is deleted in a `finally` block. Each run first deletes folders that match the exact name pattern and are at least one hour old, and names them in the output. |
| TP-4 | The folder can not be deleted because a task still runs | End the task, wait at most ten seconds, and try again. A folder that stays fails the run and is named. |
| TP-5 | Two probes run at the same time | The run id has a random part. The cleanup leaves folders younger than one hour alone. |
| TP-6 | The result holds the account name, the computer name or a SID | They are replaced by `<user>`, `<computer>` and `<sid>` before the file is written. A last check fails the run when the text still holds one of them. |
| TP-7 | A refused call is reported as "not supported" | The record keeps the HRESULT of every refused call, and whether the process had administrator rights. A case that did not run is "not run", never "pass". |
| TP-8 | A result depends on the time zone or on the date | Times in the cases are fixed. The record names the time zone offset. |
| TP-9 | The probe asks for a password or stores one | No case takes a password. What needs one is recorded with the refusal of Windows for a call without a password. |
| TP-10 | A definition is compared as text | Windows adds defaults and changes the order when it loads a definition. Compare two definitions only after both went through the same load, and record the raw text too. |

## 3. Captures of the classic console (`taskschd capture`)

| ID | Failure | Required result |
| --- | --- | --- |
| TC-1 | The capture attaches to a console that the user opened | It starts its own `mmc.exe` with `taskschd.msc` and works only with windows of that process id. It closes only that process. |
| TC-2 | Windows asks for administrator rights | The console is started with `RunAsInvoker`, so it has the rights of the caller. The capture never elevates. What classic hides without administrator rights is recorded as such. |
| TC-3 | Two GUI jobs run at once | Take the shared GUI lock for the whole capture. |
| TC-4 | Input goes to another window | Before each input the console or its dialog must be in the foreground. If it is not, the case stops and is recorded as unmeasured. |
| TC-5 | A golden is made in the wrong folder | The driver selects `\BwcOracle-<run id>` in the tree and reads the selection back before Create Task. After OK, the task must exist at exactly that path, or the case fails. |
| TC-6 | A golden task runs | Same rules as TP-2. |
| TC-7 | A dialog of an earlier case is still open | Each case starts with a check that the console has no dialog. A dialog that stays is closed with Cancel, and the case before it is marked. |
| TC-8 | The golden holds private data | TP-6 applies. The author, the user id and the dates that Windows writes are replaced by fixed marks. |
| TC-9 | Screenshots or Microsoft texts become tracked | They go to `artifacts/oracle/taskschd/`. Tracked files hold numbers, control names of the forms, and the XML of our own tasks. |
| TC-10 | The console settings of the user change | Classic writes its view settings to the profile of the user at exit. The capture saves that file before the start and restores it after the process has ended. |
| TC-11 | The run is stopped in the middle | The next run finds the saved settings file and the old task folder, restores the first and deletes the second. |
| TC-12 | A reference task is only partly made, because a control was not found | Each control that a reference needs must be found and set, or its step fails and the tracked file keeps its old entry. |

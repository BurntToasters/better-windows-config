# Task Scheduler contract

The Task Scheduler console uses one `ITaskManager` per selected computer. The engine is
`Bwc.TaskScheduler` for .NET on Windows. The WinUI view in `Bwc.Taskschd` owns texts, selection and
questions. It runs the synchronous engine calls on a worker thread. The
[failure modes](../failure-modes/taskschd-engine.md) and the
[parity inventory](../parity/taskschd-inventory.md) hold the reasons and the evidence.

## Parts

| Part | Content |
| --- | --- |
| `ITaskManager`, `TaskManager` | The only public way to read and change. Asks the write policy before every change |
| `ITaskBackend`, `Native/NativeTaskBackend` | Reads through the COM interface of Windows. Keeps no COM object between two calls except the connection |
| `Native/TaskWriter` | The only file that changes anything. Needs a ticket that only `TaskManager` can make |
| `TaskDocument` | The model of one task over its XML text |
| `ITaskWritePolicy` | Shipping, deny all, and the sandbox of the E2E build |
| `History/*` | Reads the event log of the Task Scheduler |

There is no fake scheduler. Normal rights are enough to create, change, run and delete tasks in an own
folder, so the E2E build works on the real Task Scheduler below `\BwcE2E-<run id>`.

## Reading

- `GetFolders()` returns the tree, `GetTasks(folder)` the tasks of one folder, hidden ones included and
  marked. A folder or task that cannot be read is a record with an error code.
- `TaskRecord` is a snapshot: path, name, state, enabled, hidden, last run, next run, last result, missed
  runs, and the XML text. "Never" is a missing value.
- `GetTask(path)` returns one record. `GetRunningTasks()` returns the running instances that Windows shows
  to this user.
- All times are local times of this computer, as Windows reports them.
- A failed call raises `TaskSchedulerException` with the operation, the code and, for a refused
  definition, the element and value that Windows named.

## The task model

`TaskDocument.Parse(xml)` reads a definition, `TaskDocument.CreateNew()` makes one with the defaults of
Windows. A document with no edit gives back the identical text. Each property reads the text and falls
back to the default of Windows. Setting a property changes only its element. Setting the value that is
already there changes nothing. `Clone()` gives an independent copy for a dialog.

Triggers and actions are lists of typed views. A kind that the model does not know is an
`UnknownTrigger` or `UnknownAction` with its name and no setters. Custom triggers of Windows, COM
handlers, e-mail and message actions are shown and kept, and cannot be edited.

Start times keep their form: local, or fixed to one moment for all time zones. Durations keep their exact
value.

## Changing

| Operation | Rule |
| --- | --- |
| `Create(folder, name, document, credential)` | Fails when the name exists, ignoring case. Never makes a folder |
| `Replace(path, document, credential)` | For a confirmed import over an existing task |
| `Save(path, original, document, credential)` | Reads the task first. Raises `TaskConflictException` when its text differs from `original`. Fails when the task is gone. Writes nothing when the document has no edit |
| `Validate(document)` | Lets Windows check a definition. Writes nothing |
| `SetEnabled`, `Run`, `Stop`, `StopInstance`, `Delete` | By full path or instance id |
| `CreateFolder`, `DeleteFolder` | Only an empty folder can be deleted. Never the root |
| `SetHistoryEnabled` | Changes the event log setting. Needs administrator rights |

After `Create`, `Replace` and `Save` the task is read again. The result holds the new record and the list
of differences between the sent and the stored text. These are no differences: the path that Windows adds,
white space at the ends of a text, CR LF against LF, another notation of the same duration, the same
moment in another offset, the SID of an account that was sent by name, another order of elements outside
the lists of triggers and actions, a missing element whose default value was sent, and the setting
`UseUnifiedSchedulingEngine`, which Windows sets itself. The result also has a warning code when Windows saved the
task but not every trigger will start it, or the account may not sign in as a batch job. When only the read after the
save fails, the record has the error code and no definition: the task was saved.

`Run` returns whether a new instance appeared. `Stop` waits up to 10 seconds and returns whether the task
ended.

## Write policy and passwords

The shipping policy uses the rights of the user and refuses every change on another computer. The sandbox
policy of the E2E build accepts only this computer, only paths below the folder of its run, and no
password. A refusal happens before Windows is called.

A `TaskCredential` holds an account and a password as characters. The caller clears it. The engine clears
its native copy after the call. A password is never part of a record, a message, a log or a setting.

## Verification

1. Contract tests in `tests/Bwc.TaskScheduler.Tests` run against the real Task Scheduler in an own folder.
   They cover every trigger and action kind, unknown parts, conflicts, commands and the policy.
2. A read-only check parses every task of the computer. Each document without an edit must give back the
   identical text.
3. The comparison with the classic console uses exports of tasks that classic made.
4. The elevated run covers what needs administrator rights (inventory API-002).

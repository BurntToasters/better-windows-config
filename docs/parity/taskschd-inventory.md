# Task Scheduler parity inventory

The reference console is `taskschd.msc` on Windows 11 build 26200. The snap-in is managed code: the
assemblies `TaskScheduler` and `MIGUIControls` in the global assembly cache.

Status values:

- **open**: planned for 0.5.0, not verified yet.
- **pass**: verified by a repeatable test.
- **declared-difference**: Better Windows Config does something else on purpose. The row says what and why.
- **out**: not in 0.5.0. The changelog names it.

Evidence names:

- **forms**: `node scripts/oracle.js --tool taskschd --only resources`. The names are tracked in
  `docs/parity/oracle/taskschd/taskschd-resource-index.json`. The texts stay in ignored local files.
- **probe**: `node scripts/oracle.js --tool taskschd --only probe`, result in
  `docs/parity/oracle/taskschd/api-behavior.json`. Names in capitals are case ids of that file.
- **live**: a capture of the running console. None exists yet. A row that needs one says so.

Short labels are quoted where the feature needs a name. Longer Microsoft texts are named by their
resource key and never copied.

## 1. Menus

| ID | Behavior | Evidence | Status |
| --- | --- | --- | --- |
| MENU-001 | Action menu at the root: Connect to Another Computer, Create Basic Task, Create Task, Import Task, Display All Running Tasks, Enable or Disable All Tasks History, AT Service Account Configuration, Refresh, Help | forms; order needs live | open |
| MENU-002 | Action menu at a folder: Create Basic Task, Create Task, Import Task, Display All Running Tasks, history on or off, New Folder, Delete Folder, Refresh, Help. The library node has no Delete Folder | forms; order needs live | open |
| MENU-003 | Commands of a selected task: Run, End, Disable or Enable, Export, Properties, Delete | forms (`MenuRunTask`, `MenuEndTask`, `MenuDisableTask`, `MenuEnableTask`, `MenuExportTask`, `MenuDeleteTask`) | open |
| MENU-004 | View menu: Show Preview Pane, Show Hidden Tasks, Add/Remove Columns, Customize | forms; order needs live | open |
| MENU-005 | AT Service Account Configuration | forms (`AT_ServiceAccountConfiguration`) | out |
| CTX-001 | Context menu of a task, a folder, the library and the empty list | needs live | open |
| CTX-002 | Commands with several selected tasks: Run, End, Enable, Disable and Delete work on all. Export and Properties need exactly one | forms (`UserQuestionDeleteMultipleTasks`, `UserQuestionEndTasks`); enablement needs live | open |

## 2. Tree, list and preview

| ID | Behavior | Evidence | Status |
| --- | --- | --- | --- |
| TREE-001 | Task Scheduler (start page), below it Task Scheduler Library, below it the folders | forms (`DisplayNameSched*`) | open |
| TREE-002 | The root name shows the computer: local or its name | needs live | open |
| VIEW-001 | List columns: Name, Status, Triggers, Next Run Time, Last Run Time, Last Run Result, Author, Created | forms (`ColumnTaskScheduler*`) | open |
| VIEW-002 | Status values: Ready, Running, Disabled, Queued, Unknown | forms (`Status*`) | open |
| VIEW-003 | More than one trigger shows one fixed text and not a list | forms (`MultipleTriggersDefined`) | pass |
| VIEW-004 | The last result shows the message and the hexadecimal code, or only the code without a message | forms (`LastRunResultMessageFormat`, `LastRunResultNumberFormat`) | open |
| VIEW-005 | A task that never ran has the time 1999-11-30 and one without a next run has 1899-12-30. Both are "no time" and not dates | probe RUN-times | open |
| VIEW-006 | Preview pane below the list: General, Triggers, Actions, Conditions, Settings, History, all read-only | forms (`TaskDetailControl`, `*Preview`) | open |
| VIEW-007 | The preview pane is empty without a selected task | forms (`panelNoItemSelected`) | pass |
| VIEW-008 | Hidden tasks show only with Show Hidden Tasks | forms; probe SETTING-hidden | pass |
| HOME-001 | Start page with Overview, Task Status, Active Tasks, last refresh time and Refresh | forms (`TaskHomeMainControl`) | open |
| HOME-002 | Task Status: periods last hour, 24 hours, 7 days, 30 days; totals of running, succeeded, stopped and failed; rows group the runs of one task. BWC shows one row per run, newest first, and every column sorts | forms (`PastTaskActivitySummaryControl`); the classic query reads the events 100, 101, 102, 103 and 111 | open |
| HOME-003 | Task Status needs the history log. Without it the page says so and shows no zero totals | probe on this PC: the log is off | open |
| HOME-004 | Active Tasks: enabled tasks that have not expired, with Task Name, Next Run Time, Triggers, Location. A double click selects the task in the library | forms (`ActiveTasksSummaryControl`); double click needs live | open |

## 3. Property sheet

| ID | Behavior | Evidence | Status |
| --- | --- | --- | --- |
| DLG-001 | Sheet with six pages, 630 by 448 pixels at 100 %, OK and Cancel, no Apply. Create Task has five pages: no History | forms (`EditTaskDialog`); page count of Create Task needs live | open |
| DLG-002 | General: name (editable only for a new task), location, author, description, account, Change User or Group, logged on or not, do not store password, highest privileges, hidden, Configure for | forms (`ControlTaskGeneralInfo`) | open |
| DLG-003 | Triggers: list with Trigger, Details, Status; New, Edit, Delete | forms (`ControlTriggerList`) | open |
| DLG-004 | Actions: list with Action, Details; New, Edit, Delete, move up, move down | forms (`ControlActionList`) | open |
| DLG-005 | Conditions: idle, power, network | forms (`ControlTaskConditions`) | open |
| DLG-006 | Settings: on demand, start when available, restart after failure, time limit, force stop, delete when expired, rule for a running instance | forms (`ControlTaskSettings`) | open |
| DLG-007 | Settings: Permissions button | forms (`buttonPermission`); visibility needs live | open |
| DLG-008 | History: events of the task, details of the selected event; the page title shows "disabled" while the log is off. BWC shows the newest 1000 events and says so | forms (`HistoryTabDisableText`); the classic query selects by the field TaskName | open |
| DLG-009 | "Configure for" lists the compatibility levels. Levels 2 to 6 can be saved, 0, 1 and 7 can not | forms (`ComboEntryVersion*`); probe COMPATIBILITY-* | open |
| DLG-010 | Levels 0 and 1 (AT service, Windows XP) can not be saved by this Windows. An existing one is shown, not offered for new tasks | probe COMPATIBILITY-0, COMPATIBILITY-1 | declared-difference |

## 4. Triggers

| ID | Behavior | Evidence | Status |
| --- | --- | --- | --- |
| TRG-001 | One time, with start time and "Synchronize across time zones" | forms; probe TRIGGER-time, TRIGGER-time-utc | open |
| TRG-002 | Daily, every n days | forms; probe TRIGGER-daily | open |
| TRG-003 | Weekly, every n weeks on chosen days; at least one day | forms; probe TRIGGER-weekly, TRIGGER-weekly-no-day | open |
| TRG-004 | Monthly by day numbers and "Last" | forms; probe TRIGGER-monthly, TRIGGER-monthly-february-30 | open |
| TRG-005 | Monthly by week and weekday | forms; probe TRIGGER-monthly-dow | open |
| TRG-006 | At log on, any user or one user | forms; probe TRIGGER-logon-me; any user needs administrator rights (TRIGGER-logon-any) | open |
| TRG-007 | At startup; needs administrator rights | probe TRIGGER-boot | open |
| TRG-008 | On idle; no settings of its own | forms; probe TRIGGER-idle | open |
| TRG-009 | On an event, basic: log, source, event ID | forms (`ControlOnEventSimpleTrigger`); probe TRIGGER-event | open |
| TRG-010 | On an event, custom: an XML query. Classic opens a large filter dialog. Better Windows Config shows the query text | forms (`ControlOnEventCustomTrigger`) | declared-difference |
| TRG-011 | At task creation or modification | probe TRIGGER-registration | open |
| TRG-012 | Connection to and disconnect from a user session, local or remote, any user or one user | forms (`ControlUserTrigger`); probe TRIGGER-session-* | open |
| TRG-013 | Workstation lock and unlock, any user or one user | probe TRIGGER-session-SessionLock-me, TRIGGER-session-SessionUnlock-me | open |
| TRG-014 | Custom trigger: internal to Windows, shown, kept, not editable | forms (`MessageNoModifyInternalTriggers`); probe TRIGGER-custom-1.4 | open |
| TRG-015 | Advanced settings: delay or random delay, repetition with duration and stop, time limit, activate, expire, enabled | forms (`ControlAdvancedTriggerSettings`); probe ADVANCED-* | open |
| TRG-016 | Limit of 48 triggers | probe TRIGGER-count-48, TRIGGER-count-49 | open |

## 5. Actions

| ID | Behavior | Evidence | Status |
| --- | --- | --- | --- |
| ACT-001 | Start a program: program, arguments, start folder, Browse | forms (`ControlExecutableAction`); probe ACTION-exec | open |
| ACT-002 | Custom handler (COM): shown, kept, not editable | probe ACTION-com-handler | open |
| ACT-003 | E-mail and message actions: existing ones are shown and kept. Windows refuses to save a task that holds one, so the user is told before the save | probe ACTION-send-email, ACTION-show-message (0x80041330) | open |
| ACT-004 | Create a new e-mail or message action | forms (`ComboEntrySendMessageAction`) | out |
| ACT-005 | Limit of 32 actions, at least one | probe ACTION-count-32, ACTION-count-33, ACTION-none | open |

## 6. Commands and dialogs

| ID | Behavior | Evidence | Status |
| --- | --- | --- | --- |
| CMD-001 | Run. A disabled task and a task without "on demand" are refused with a text that names the way out | probe RUN-disabled, RUN-not-on-demand | open |
| CMD-002 | End, after a question; ends all instances | forms (`UserQuestionEndTask`); probe RUN-stop | open |
| CMD-003 | Enable and Disable without a question | probe UPDATE-enabled | pass |
| CMD-004 | Delete, after a question. Classic refuses to delete a hidden task | forms (`MessageNoDeleteHiddenTasks`) | pass |
| CMD-005 | Export to a file as the XML of Windows | forms (`TaskFileFiltersForImportExport`); bytes need live | open |
| CMD-006 | Import opens Create Task, filled from the file | forms; needs live | open |
| CMD-007 | New Folder: one name field; OK only with a name | forms (`FolderNameDlg`); probe FOLDER-* | pass |
| CMD-008 | Delete Folder, after a question; a folder with content is refused | forms (`MessageFolderNotEmpty`); probe FOLDER-4 | pass |
| CMD-009 | All Running Tasks: Task Name, Started, Run Duration, Current Action, Task Folder; Refresh, End Task, Close | forms (`TaskInstancesDialog`); probe RUNNING-list | pass |
| CMD-010 | History on or off for all tasks; needs administrator rights | plan: only administrators can change the log | open |
| WIZ-001 | Create Basic Task: name and description, trigger, trigger details, action, action details, finish with "Open the Properties dialog" | forms (`CreateTaskWizard`, `Wizard*`) | open |
| CONN-001 | Connect to Another Computer: this computer or a name, Browse | forms (`ControlComputerChooser`) | open |
| CONN-002 | Connect as another user | forms (`checkBoxAnotherUser`) | out |
| CONN-003 | Another computer is read-only | decision of 2026-12-26 | declared-difference |

## 7. Behavior of Windows that the engine depends on

| ID | Behavior | Evidence |
| --- | --- | --- |
| API-001 | Normal rights are enough to create folders and to create, change, run, end and delete tasks that run as the user while logged on | probe |
| API-002 | These need administrator rights: startup trigger; log on and session triggers for any user; highest privileges; "do not store password"; group accounts; SYSTEM and LocalService; priority 0 | probe, error 0x80070005 |
| API-003 | A save through the definition changes only the edited field. All other parts come back equal after the same load | probe UPDATE-one-field, UPDATE-canonical-stable |
| API-004 | The stored text is never equal to the text of a definition. Compare only texts that went through the same load | probe UPDATE-stored-equals-loaded |
| API-005 | Permissions of a task survive a save without a security descriptor | probe UPDATE-security |
| API-006 | A disabled task stays disabled after a save | probe UPDATE-enabled |
| API-007 | Texts lose white space at both ends, and CR LF becomes LF | probe TEXT-special, TEXT-special-property |
| API-008 | Comments in the XML are lost | probe TEXT-comment |
| API-009 | A start time with "Z" or another offset comes back in the offset of this computer. A time without an offset stays as it is | probe TRIGGER-time-utc, TRIGGER-time-offset |
| API-010 | Durations are rewritten: `PT90M` becomes `PT1H30M`, `P2W` becomes `P14D`. Months, years, fractions and negative values are refused | probe DURATION-* |
| API-011 | A date without a time and years before the first valid one are refused | probe START-date-only, START-year-1600 |
| API-012 | Internal triggers of Windows need definition version 1.4 or later. Lowering the level of such a task is refused and nothing is lost | probe TRIGGER-custom-*, UPDATE-lower-version |
| API-013 | Folder and task names share one name space and ignore case | probe FOLDER-2, FOLDER-3, FOLDER-8, NAME-case |
| API-014 | With normal rights, a connection to this computer by any name is refused. Only a connection without a name works | probe CONNECT-* |
| API-015 | XML with a UTF-8 declaration is refused when it is passed as text. An import removes the declaration first | probe TEXT-declaration-utf8 |
| API-016 | A task can be deleted while it runs | probe RUN-delete-running |
| API-017 | Running a task again under the rule "do not start a new instance" reports success and starts nothing | probe RUN-again |
| API-018 | A save of the stored XML text without a change gives the same text back. A save with one edited field changes only that field | probe UPDATE-text-unchanged, UPDATE-text-one-field |
| API-019 | Permissions, last run time and last result survive a save of the XML text. The text holds no permissions of the task | probe UPDATE-text-security, UPDATE-text-last-run |
| API-020 | A definition can be checked without a save. The errors are the same | probe UPDATE-validate-good, UPDATE-validate-bad |
| API-021 | A save runs an enabled task that has the trigger "At task creation or modification" | probe UPDATE-registration-fires |
| API-022 | Author, description and source can be references to a resource, `$(@file,-number)`. The XML text holds the reference, and the definition object gives the resolved text. A reference that cannot be resolved comes back as it is | read of all tasks of this PC (2026-12-26): 120 of 185 tasks |

## 8. Open questions for the live capture

1. Order, access keys and enablement of the menus (MENU-001, MENU-002, MENU-004, CTX-001, CTX-002).
2. Pages of Create Task and the state of the Permissions button (DLG-001, DLG-007).
3. Values offered by the time span boxes and by "Configure for" on this build (DLG-009, TRG-015).
4. Bytes of an exported file: encoding, byte order mark, line ends (CMD-005).
5. What Import does with a name that exists (CMD-006).
6. When classic asks for the password again after a change (DLG-002).

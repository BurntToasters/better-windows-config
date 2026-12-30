# Task Scheduler view failure modes

This covers `Bwc.Taskschd`: tree, list, preview pane, start page, running tasks, commands and the
connection to another computer. The property sheet and the wizard are in
[taskschd-editor.md](taskschd-editor.md).

## A. Loading and refresh

- **A1. The window freezes.** Every engine call runs on a worker thread. The window shows that it loads.
  The name of a security identifier can take long, when its domain does not answer. The editor gets the names
  before it opens.
- **A2. An old answer replaces a new one.** Each load has a number. An answer with an older number is
  dropped. This covers a fast change of the folder, a refresh and a change of the computer.
- **A3. A refresh loses the place.** Selected folder, selected tasks, open branches, scroll position and
  the page of the preview stay when they still exist. When the selected task is gone, the selection is
  empty and does not move to a neighbor.
- **A4. A folder that was deleted meanwhile stays selected.** The view goes to the nearest parent that
  exists and says so.
- **A5. A read error clears the list.** The old rows stay, marked as old, with the error above them. After
  a first load that failed, the list says why it is empty.
- **A6. The state in the list is old.** Classic refreshes after its own commands and on F5. The view does
  the same, and it updates the row of a running task until it ends.
- **A7. The window closes during a call.** The answer is dropped, and nothing touches the closed window.

## B. Tree, list and preview

- **B1. A folder without tasks looks like an error, or an error like an empty folder.** Two texts.
- **B1a. A folder whose subfolders could not be read looks complete.** Its name in the tree says it.
- **B2. Hidden tasks are not shown and nothing tells it.** The status line counts the hidden tasks of the
  folder while they are not shown.
- **B3. Sorting is by text.** Times and results sort by their value, "never" sorts first, and equal values
  keep the order of the names.
- **B4. The last result has no text.** The code is always shown. A text is added when Windows has one. A
  program that ended with a number of its own must not get the text of an unrelated Windows error:
  only task codes and zero get a text.
- **B5. Long descriptions, right-to-left names and line breaks break a row.** A row shows one line, the
  preview shows all.
- **B6. The preview can be edited.** All its fields are read-only and can be reached and read by a screen
  reader.
- **B7. The preview shows the task that was selected before.** The rule of A2 applies.
- **B8. The preview changes a task.** It uses the read side only.
- **B9. Text descriptions of triggers do not match classic.** The wording is checked per trigger type
  against the live capture. Dates and times use the format of the user.
- **B10. Row actions work on another row after a sort or a refresh.** Commands take the path of the task
  and not the row number.

## C. Commands

- **C1. A command is enabled that cannot work, or disabled without a reason.** The enablement has one
  function for menu, context menu, toolbar and keyboard. A remote computer disables every change and the
  status line says that it is read-only.
- **C2. A question has the dangerous button as its default.** Delete, End and Delete Folder ask first.
  The default button is No, and Escape means No.
- **C3. A question does not say what it is about.** It names the task or the folder, or the number of
  tasks.
- **C4. One of several tasks fails.** One message lists each failed task with its reason.
- **C5. "Access denied" without help.** When the action is on the list that needs administrator rights,
  the message says so. The app never restarts itself with more rights.
- **C6. Run gives no answer.** The status line says that the task was started, or that a running instance
  was kept.
- **C7. The user clicks twice.** A command that runs disables itself for the same task.
- **C8. Delete of a hidden task.** Classic refuses it and tells the way out. The view does the same.
- **C8a. Delete of a running task leaves its program without an owner.** It can no longer be ended here. The
  status line says that the program goes on.
- **C9. Export proposes a name that is not valid for a file.** Task names can hold characters that file
  names cannot. They are replaced in the proposal.
- **C10. Import of a wrong file.** The message names the file and the reason. No window opens with half of
  the data.
- **C11. Import hides what the file does.** It opens the Create Task window, so the user sees account and
  program before anything is saved.
- **C12. A deleted task is still open in a property sheet.** OK gives the message for a deleted task and
  keeps the window open, so that nothing that was typed is lost.
- **C13. Turning history on fails in silence.** The state is read again after the call.
- **C14. The Action menu shows commands for something else than the user looks at.** It shows the commands
  of the selected tasks when the list was used last, and the commands of the folder when the tree was used
  last. A separator never stands alone.
- **C15. A command for several tasks touches some that it does not fit.** Enable leaves out enabled tasks,
  Run leaves out disabled ones, and so on. The status line counts only the tasks that were meant. End is
  offered for each enabled task, as in classic, because the state in the list can be old. For a task that does
  not run it does nothing.

## D. Start page and running tasks

- **D1. The start page is slow and blocks the tree.** It loads by itself. The tree can be used meanwhile.
- **D1a. A list with missing folders looks complete.** A folder that the user may not read is left out, and
  the status line has the number of these. Every other error, for example a lost connection, is an error of
  the whole list.
- **D2. It shows zeros while history is off.** It says that history is off, with the command to turn it
  on.
- **D3. "Active Tasks" lists disabled or expired tasks.** Active means enabled and with a trigger that can
  still fire.
- **D4. The window with running tasks shows ended ones.** It refreshes on Refresh and after End Task. A row
  that ended meanwhile gives no error when it is ended.

## E. Another computer

- **E1. A change goes to the remote computer.** Three independent layers: disabled commands, the write
  policy of the engine, and property sheets without OK for changes.
- **E2. The app starts with the last remote computer.** The target is not stored.
- **E3. The connection fails and the view stays half switched.** The old target stays until the new one
  has answered.
- **E4. The name reaches a wrong place.** The name is checked as in Services. This computer by any name
  means the local connection (engine A5).
- **E5. The history of the remote computer cannot be read.** Tasks and history fail separately.
- **E6. The connection takes long.** A window with Cancel shows meanwhile. After Cancel or after the end of the
  main window, a late answer is dropped.
- **E7. Rows of the old computer stay.** Both computers can have the same folder and task names. A change of
  the computer clears the tree, the list, the preview and the start page before anything new shows.
- **E8. An account of the other computer has no name here.** The security identifier is shown as it is.

## F. Window

- **F1. Settings of the view get lost or break the start.** Window place, columns, preview, hidden tasks
  and the splitter are stored per user. A broken file gives the defaults.
- **F2. Text size, High Contrast, 150 % scale and keyboard use.** The same rules as in the other consoles,
  from `Bwc.UI`. Every command can be reached with the keyboard.
- **F3. The view shows private data in the logs.** Task names, paths, accounts and arguments are not
  written to any log.

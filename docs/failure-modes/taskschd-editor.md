# Task Scheduler editor failure modes

This covers the property sheet, Create Task, the trigger and action dialogs, the account and password
prompts and the Create Basic Task wizard. Saving itself is in [taskschd-engine.md](taskschd-engine.md).

## A. Opening and closing

- **A1. Opening the sheet changes the task.** All pages can be opened and OK pressed without a change.
  The engine then writes nothing.
- **A2. A page that was never opened loses its values.** The sheet edits one model. A page writes only
  the fields that the user changed.
- **A3. A control cannot show the value and replaces it.** Examples: a duration outside the list, a
  second in a start time, an unknown network, a level that is not offered. The value is shown as it is and
  kept until the user picks another.
- **A4. Cancel keeps a part of the changes.** The sheet and each dialog work on a copy.
- **A5. Changes are lost without a question.** Classic closes on Cancel without a question. Kept, because
  Cancel says it. The close button and Escape do the same.
- **A6. A save error closes the sheet.** The sheet stays open with all input. The page with the wrong field
  opens and the field gets the focus.
- **A7. The task was changed by another program.** The user is asked: keep the sheet open, or load the
  current version and lose the input. Overwriting is not offered.
- **A8. The same task is open twice.** The second request brings the first sheet to the front.

## B. General

- **B1. The name is empty, exists or is not valid.** The check runs on OK and names the reason. The name
  of an existing task cannot be changed.
- **B2. Changing the account keeps the old logon type.** A group, a system account and a user need
  different logon types. The model sets the type that fits and shows it.
- **B3. Options contradict each other.** "Do not store password" exists only with "whether user is logged
  on or not". Options for a group or a system account are disabled as in classic.
- **B4. An existing task without administrator rights.** Options that need them (inventory API-002) are
  not hidden. The save tells which option was refused.
- **B5. The password prompt appears at the wrong time.** It appears on OK, once, only for a logon type
  that needs it, and names the account. Cancel returns to the sheet.
- **B6. A wrong password.** The sheet stays open and the prompt can be repeated.
- **B7. The password is kept for the next save.** It is dropped after each save.
- **B8. "Configure for" conflicts with a setting.** The message names the setting that Windows refused.

## C. Triggers

- **C1. The dialog shows the wrong kind.** Every kind that exists on a real computer has a test: the ones
  that can be edited, custom triggers and unknown ones.
- **C2. Editing one field resets the others.** Editing keeps the id, unknown parts and the settings that
  the dialog does not show, for example a time limit in an unusual form.
- **C3. Changing the kind of a trigger.** The common settings stay, and the parts of the old kind go.
- **C4. The start time gets another time zone.** The box "Synchronize across time zones" is the only thing
  that changes the form. Ticking it keeps the shown local time.
- **C5. Dates depend on the language.** Calendar, order and clock follow the user. The stored text does
  not.
- **C6. Weekly without a day, monthly without a month, day or week.** Refused with the name of the field.
- **C7. A day that no chosen month has.** February 30 is refused by Windows; the dialog says it before.
- **C8. Repetition longer than its duration, a duration of zero, an interval below one minute.** Refused
  before the save, with the limits of Windows (ADVANCED-*).
- **C9. End before start.** Refused before the save.
- **C10. Event trigger: basic form for a query that it cannot show.** A query that the basic form did not
  make opens as custom. Changing to basic warns that the query will be replaced.
- **C11. Event trigger: a log or source with special characters.** The query is built with escaping and
  checked by Windows before the dialog closes.
- **C12. The list of logs or sources is long or cannot be read.** It loads in the background, and a name
  can be typed.
- **C13. More than 48 triggers.** New is refused with a message.
- **C14. A disabled trigger looks active.** The list shows its state.

## D. Actions

- **D1. Program without quotes, or with arguments inside the program field.** Classic asks whether to
  split them. The rule is taken from the live capture. Until then the text is stored as typed.
- **D2. Environment variables are replaced.** They stay as text.
- **D3. The start folder is in quotes.** Windows does not remove them and the program does not start. The
  dialog refuses quotes there.
- **D4. The order changes.** Move up and move down work on one action, at the ends they are disabled.
- **D5. A COM handler, e-mail or message action is edited.** It can be deleted and moved, not edited. A
  task with an e-mail or message action cannot be saved by Windows (ACTION-send-email). The sheet says this
  when it opens and not only at the end.
- **D6. The last action is deleted.** Allowed in the list, refused on OK.
- **D7. More than 32 actions.** New is refused with a message.

## E. Conditions and Settings

- **E1. A dependent option stays on while its parent is off.** The control is disabled and the stored
  value stays, as in classic.
- **E2. "Delete when expired" without a trigger that ends.** Windows refuses it
  (SETTING-delete-expired-without-end). The message says which trigger setting is missing.
- **E3. A network that this computer does not know.** It is shown with its stored name and kept.
- **E4. The restart count or interval is out of range.** Refused with the limits.
- **E5. The rule for running instances is unknown.** Shown as unknown and kept.

## F. Create Basic Task

- **F1. Going back loses input.** All pages work on one model.
- **F2. Next is possible with missing input.** Next is disabled or tells the reason, as in classic.
- **F3. The summary differs from what is saved.** The summary is made from the model that is saved.
- **F4. "Open the Properties dialog" after a failed save.** The dialog opens only after a success.
- **F5. The result differs from classic.** For each kind of trigger the saved task equals one made by the
  classic wizard, apart from name, time and author.
- **F6. Triggers that need administrator rights.** "When the computer starts" is offered. Without the
  rights the save is refused and the wizard stays open with all input.

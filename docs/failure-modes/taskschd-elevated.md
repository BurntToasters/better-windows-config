# Task Scheduler elevated run failure modes

Some parts of the editor need administrator rights (inventory API-002). The tests of
`tests/Bwc.E2E/Taskschd/TaskschdElevatedTests.cs` run only through the elevated runner (`docs/elevated-runner.md`).
This list was written before them.

## A. What the run could leave behind

- **A1. The history log stays on or off.** It is a setting of the whole computer. The test reads the state
  first, changes it, and always sets it back. The state after the test is read from Windows without the
  engine and must be the one from before.
- **A2. A test task starts at the next startup or sign-in.** Every task of the run names a program that does
  not exist, so nothing starts, also when the cleanup did not run.
- **A3. A task of another account stays, and a run with normal rights cannot delete it.** The elevated run
  deletes its folder at its end. When it was stopped, a later normal run finds an old folder that Windows
  protects. That run leaves the folder alone and goes on. The next elevated run deletes it.
- **A4. A password is stored.** No test stores one. A task with a stored password is checked by hand.

## B. What the run could fail to prove

- **B1. The run has normal rights and passes.** The test stops as not run when the process is not elevated.
- **B2. The app has fewer rights than the test.** A startup trigger, highest privileges and "Do not store
  password" are each refused with normal rights, so a created task proves the rights of the app.
- **B3. The task differs from what was chosen.** Windows saves the expected definition without the app, and
  the triggers, the account and the actions of both tasks must have the same text.
- **B4. A sign-in trigger for any user gets a user.** The definition must have no user.
- **B5. An edit of a task of SYSTEM changes its account or asks for a password.** Only the description is
  changed. Everything else must be the same text as before, and no password window opens.
- **B6. The history switch changes nothing, but the test sees what it wanted.** The state is read through
  the engine and from Windows, after each of the two changes.
- **B7. The test policy allows more than the history switch.** The policy of that test refuses every other
  operation. The app itself keeps the policy of the test folder, which refuses the switch.

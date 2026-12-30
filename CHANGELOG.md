# ⬇️ Downloads

| <img height="20" src="https://raw.githubusercontent.com/BurntToasters/bcls/main/media/windows.png" /> Windows | <img height="20" src="https://raw.githubusercontent.com/BurntToasters/bcls/main/media/mac.png" /> macOS | <img height="20" src="https://raw.githubusercontent.com/BurntToasters/bcls/main/media/linux.png" /> Linux |
| :--- | :--- | :--- |
| **Setup EXE:** [x64](https://github.com/BurntToasters/better-windows-config/releases/download/v0.5.0/BetterWindowsConfig-0.5.0-win-x64-setup.exe) / [arm64](https://github.com/BurntToasters/better-windows-config/releases/download/v0.5.0/BetterWindowsConfig-0.5.0-win-arm64-setup.exe) | | |

> Better Windows Config is Windows only. It needs Windows 10 version 2004 (build 19041) or later, or Windows 11.

> [!IMPORTANT]
> The `.sig` and `.minisig` files in this repo are NOT normal GPG signatures. They are for Better Windows Config's built-in updater to verify the integrity of updates before downloading and installing them.
>
> The `.asc` files are my normal GPG signatures which you can verify using my GPG Public Key: https://tuxedo.rosie.run/GPG/BurntToasters_0xF2FBC20F_public.asc
>
> ⚠️ This app is currently unstable. Bugs, issues, and rough edges are expected. Keep a backup (`File` > `Export`) before you change registry keys you care about.

### ℹ️ Enjoying Better Windows Config? Consider [❤️ Supporting Me! ❤️](https://rosie.run/support)

Better Windows Config! Faithful, modern re-implementations of the classic Windows tools, starting with the Registry Editor.

## Changes in `v0.5.0:`

- **Task Scheduler:** A new tool, opened from the Hub, that re-implements classic `taskschd.msc`. It shows the task folders, the list of tasks with a preview pane, and a start page with the active tasks. You can run, end, enable, disable, delete, export and import tasks, make and delete folders, show hidden tasks, and see all running tasks.
- **Task Scheduler, editing:** Create Basic Task is the classic wizard. Create Task and Properties have the General, Triggers, Actions, Conditions, Settings and History pages, with every kind of trigger of the classic tool. An event trigger can have a log, a source and an event ID, or an XML query of your own. A task that runs when nobody is logged on asks for the Windows password.
- **Task Scheduler, safety:** An edit changes only what you edited. Triggers, actions and settings that the tool cannot show stay in the task. When another program changed the task meanwhile, you are told and nothing is overwritten. After a save, the task is read back and compared.
- **Task Scheduler, other computers:** Connect to Another Computer browses the tasks and the history of another computer read-only, with the account you are logged on with.
- **Task Scheduler limits:** New "Send an e-mail" and "Display a message" actions cannot be made, because Windows refuses to save a task that has one. Existing ones are shown. The AT service account setting and the large event filter window are not included.
- **Hub and installer:** The Hub and the installer include Task Scheduler. An upgrade adds its Start menu shortcut.
- **Registry Editor:** In the windows for resource lists, a double click on the empty area below the rows no longer opens the selected row.

## Changes in `v0.4.2:`

This version fixes the defects found by a [second full audit](docs/audits/0.4.2.md), this time with side-by-side runs against the classic tools.

- **Security:** AppLocker and Public Key Policies start their elevated helper processes with the module folder of Windows only, so a program without administrator rights can no longer plant a module that they load. The setup, the uninstaller and the elevated updater no longer take the all-users folders from variables that a user can change. The web links of the elevated tools open the browser without administrator rights.
- **Registry Editor, .reg files:** Lines with a `;comment` after the value are imported, as in classic. So are hex data with comments or blank lines inside, key lines that end with a backslash, and key names that contain `]`. Before, such lines were skipped and the import still reported success. An export or a printout says when some keys could not be read.
- **Registry Editor, permissions:** A permission change for "This key and subkeys" now reaches the subkeys that already exist. Before, access that you removed from a parent key stayed on them. A long change shows its progress and can be cancelled, and subkeys that refuse the change are named. Below `HKEY_CLASSES_ROOT`, a change stays with the classes that the selected key belongs to: those of the user or those of the computer.
- **Registry Editor, editing:** OK in a value editor without an edit no longer changes the stored data, and text with line breaks stays as it is. Deleting a symbolic link key removes the link and not the key it points to, and such a key can no longer be renamed. A rename can no longer overwrite a value whose name differs only in a letter that Windows keeps apart. The address bar, Favorites and Find reach a key that another program has just created. Favorites and the last key of the classic Registry Editor work on a Windows in another language. Printed lines with Chinese, Japanese or Korean text are no longer cut at the edge of the paper. Connecting to another computer can be cancelled, and disconnecting one keeps your selected key and the open branches. Closing the window during an import waits for its result.
- **Hex editor:** Typing or pasting over a selection replaces it, and you can select bytes with a mouse drag. A click on a byte puts the caret there. Backspace after one digit no longer leaves a `00` byte. A screen reader reads the offset and the byte.
- **Services:** Start, Stop, Pause, Resume and Restart work with services that give no wait hint, such as every .NET service. Before, they ended with error 1053 or 1061, and a Restart could leave the service stopped. Recovery says when a service has more than three stored actions, and Take No Action turns all of them off. Stop and Restart go on when a dependent service has already stopped by itself. Messages name the service and the action, and list the services that are not running after a failed Restart. The startup type of a manual service with the delayed start setting can be changed. A password that was typed but not saved is no longer dropped without a message. Connecting to another computer can be cancelled. The list shows "(Trigger Start)" and the account names of the classic console.
- **Local Group Policy Editor:** Settings such as "Specify the time of day to run a scheduled scan" are shown as Enabled after they are saved, and "Windows Defender Firewall: Allow logging" is shown as Disabled after it was disabled. An empty box for a required number is refused instead of saved as another number. The length limit of a multi-line option applies to each line. A damaged comment file is named in the window and no longer blocks other changes. An imported template also brings its English text.
- **Local Security Policy, accounts and options:** Adding an account to a user right keeps the accounts that have the right now. Before, all of them lost it. "Remove local override" stays removed when you close the sheet with OK. A user right can be defined for nobody. Password ages are shown and typed in days, lockout times in minutes. A refused value names the setting it conflicts with. The DCOM, SAM, Netlogon and computer account permission editors accept changes and name the rights.
- **Local Security Policy, audit:** "No auditing" is written in the form that Windows and the classic console use. "No auditing" that version 0.4.1 or older saved is shown as Not configured, as in the classic console. Set it again if you need it. Rows that the classic console wrote in another language are read.
- **Local Security Policy, rules:** Firewall changes are followed by a policy refresh. Firewall rules can have a name that exists already, an address with a prefix, a program together with a service, a program path with a variable, and a description with line breaks. After a refused save, the firewall, AppLocker and Software Restriction sheets keep only the fields that you edited, so they no longer write old values over the change of another administrator. A warning comes before the first AppLocker rule of a collection. AppLocker rules can change from one kind of condition to another. Software Restriction rules show if they allow or block.
- **Menus and dialogs:** One press of Enter on a button runs it once. The access keys work on every button, and Alt no longer changes the text of labels. Dialog text and list rows are drawn in the font of the classic dialogs. The right-click menu of a text box no longer ends a rename. After a command is run from a menu, the keyboard goes back to the list or tree at once. Menus grow with the Windows text size, and a menu taller than the screen can be scrolled. A list or tree at 125, 150 or 175 percent display scale scrolls to the right row.
- **Accessibility:** Screen readers are told about the selected row in the value, policy and service lists, about toolbar buttons that stay pressed, and about the progress and the result in the Hub.
- **Hub:** About closes with Escape. Starting the Hub again brings the open window to the front. The window opens tall enough for all four tools, also with a larger text size. Update messages say what failed, and an update that did not install is reported in the window that is open.
- **Updater and installer:** An update that was cut off in the middle, for example by a power loss, is repaired by running any newer setup again. When a setup refuses to run during an in-app update, the installed version starts again. A failed or stopped download leaves no files behind, and a setup that cannot write its files leaves no `.new` folder. The third-party notices list three more components.
- **All tools:** The window place and the view settings are also saved when you sign out of Windows.
- **Internal:** The test gate also runs the security policy check scripts and fails on checks that prove nothing. The release scripts tie the installers of a release to the commit they were built from. Unused code, strings and packages are gone.

## Changes in `v0.4.1:`

This version fixes the defects found by a [full audit of 0.4.0](docs/audits/0.4.1.md).

- **Dialogs:** Escape on a Yes or No question no longer answers Yes, so Escape on a delete confirmation deletes nothing. A held Enter key no longer accepts the editor it just opened. Messages that are not errors no longer show the error icon.
- **Menus:** Alt+Tab no longer leaves the menu bar armed, where the next two letters could run a command. Letters now run items of the menu that is open, Tab and F6 leave the bar, AltGr characters no longer open menus, and minimizing a window always leaves the menu bar.
- **Registry Editor:** A `.reg` file that holds a string with no closing quote no longer runs the lines inside that string. Modify leaves a string with an embedded NUL unchanged when you change nothing. The tree refreshes after every change, also when you navigate meanwhile. Focus stays where you put it after a rename. `regedit /s` imports a file whose name starts with a dash, such as `-x.reg`. An export never writes a changed name for a key or value whose name holds a broken Unicode character. The message for a hive name that is taken no longer names `HKEY_LOCAL_MACHINE` for a hive under `HKEY_USERS`.
- **Hex editor:** Typing after you delete the last byte appends instead of overwriting the byte before it. Cut keeps the bytes when the copy fails. A paste with an odd number of digits is refused instead of losing a digit. Large pastes in insert mode are fast.
- **Services:** The Recovery page writes all three actions it shows. Changing only the reset period works on a service with no actions. Dependencies lists indirect dependents under the service they belong to. Messages name the change that failed, and say when part of it was saved.
- **Local Security Policy, rules:** OK and Enter on the AppLocker and Software Restriction rule sheets save the edits. Adding an AppLocker exception no longer overwrites the main condition. Enter on Cancel in the firewall rule wizard closes it. A firewall rule for any program is no longer reported as failed after Windows created it. A cancelled Software Restriction save and a refused AppLocker rollback now report that the policy was changed.
- **Local Security Policy, settings:** "Password never expires" and "lock out until an administrator unlocks" are written in the form Windows accepts. A security option with an unknown value shows no invented value, and a setting can be defined at the value it already has.
- **Local Security Policy, icon:** The tool has its own icon in the window, the taskbar, the Start menu, and the Hub. It used the Hub icon before.
- **Local Group Policy Editor:** Applying only a comment no longer hides a change that another editor made. Editing one row of a policy list keeps the order of the rows.
- **Hub and all tools:** File > Exit saves the window size and position. A window closed while maximized or minimized opens at its earlier normal size. A settings file that cannot be read is no longer replaced by defaults. Tool icons in the Hub are sharp on displays scaled above 100 percent.
- **Updater and installer:** The elevated installer uses the system paths of Windows instead of those of the user. A failed upgrade always restores the previous version.
- **Internal:** A stable release made from the quick release gate needs the GUI E2E proof of a full gate run for the same commit. The test gate fails on a skipped test that is not on a reviewed list, and on an app that crashes when it closes. The developer capture tool closes only windows it started.

## Changes in `v0.4.0:`

- **Local Security Policy:** A new tool, opened from the Hub, that re-implements classic `secpol.msc`. It shows Local Group Policy overrides (configured values) and effective Windows values in separate views, never merged. Run as an administrator, it can edit Account Policies (password, lockout, and Kerberos), Audit Policy, User Rights Assignment, Security Options, Advanced Audit Policy Configuration (including Global Object Access Auditing), Windows Defender Firewall with Advanced Security rules, AppLocker rules, Encrypting File System recovery agents, and existing Software Restriction Policies rules. Account, audit, rights, options, and advanced audit edits are saved to the local Group Policy object. Firewall and AppLocker edits go to their local stores.
- **Local Security Policy limits:** Network List Manager Policies, IP Security Policies, certificate auto-enrollment, the Data Protection and BitLocker rows under Public Key Policies, and creating new Software Restriction Policies are read-only in this release. Ordinary-account GUI E2E runs against disposable policy data pass. Live administrator save and restore on a real machine, and the side-by-side comparison with classic `secpol.msc`, are still open. See the [0.4.0 audit](docs/audits/0.4.0.md).
- **Hub and installer:** The Hub and installer include Local Security Policy.

## Changes in `v0.3.0:`

- **Services** adds a sortable local service list, Extended and Standard views, and Start, Stop, Pause, Resume, and Restart commands. Before stopping or restarting a service with active dependents, the console asks for confirmation. A restart brings those dependents back in dependency order. The console saves its window placement, selected view, column widths, and sort order. See the [parity audit](docs/parity/services-audit.md) for verification details.
- The Hub and installer include Services. The upgrade from 0.2.x keeps saved settings and adds the Services shortcut.
- Services can browse another computer's service list. The title and root node show the connected computer. A failed connection keeps the previous service list available.
- Service Properties has General, Log On, Recovery, and Dependencies tabs. On a local service you can change the startup type, enter parameters for a manual start, set the logon account, or edit failure actions. The Dependencies tab shows what a service needs and which services depend on it. All four pages support read-only inspection on a remote computer.
- Browse on the Log On tab opens the Windows user picker. If Windows cannot open it or identify the selected account unambiguously, you can enter the account manually. Cancel keeps the current account. Apply saves the edit.
- The test runner reports when all selected tests were skipped. Release verification also checks the source commit and working tree at the start and end of the gate.

### Known differences from the classic console

Remote Services connections are read-only, including explicit connections to loopback. Local mode supports service commands through the current user's Windows permissions. Services uses font glyphs for toolbar commands and native controls for the Extended pane. Taskpads, Favorites, the action pane, and New Window from Here are outside the 0.3.0 scope.

The Dependencies tree displays load-order groups by their Windows `+group` identifier. It expands individual services. The Recovery Browse button accepts a typed program path.

## Changes in `v0.2.3:`

- **Dark theme:** Title bars of the main windows, dialogs, message boxes, and the Hub now follow the dark palette.
- **Accessibility:** Rows, headers, menu and status bars, tabs, and classic dialogs grow with the Windows Text size setting instead of clipping text. The Registry Editor menu bar, address suggestions, and the Import and Remote computer lists now have screen reader names.
- **Hub:** Update and About text wraps at a readable width instead of stretching the dialog across the screen.
- **Release:** `release-draft.js --discard-draft --apply` removes an unpublished draft and its local inventory, so a stable release whose files changed can be drafted again.
- **Internal:** One list of tools drives the build scripts and is checked against the catalog, installer, and test harness; the tool heads share startup, window placement, the About box, and the string loader. The permissions propagation tests now prove that a DACL change continues past a child key that refuses it.

## Changes in `v0.2.2:`

- **Local Group Policy Editor:** Refuse incomplete policy files and serialized writes that exceed the reader limits; preserve changes to fields another editor changed while a dialog was open.
- **Registry Editor:** Keep the exact selected registry path through branch export and Favorites; protect another writer's data during remote rename failures.
- **Release:** Reuse build output only when every file matches its recorded size and SHA-256. Sign a verified staging copy and freeze the complete public asset inventory, including detached signatures, before draft upload and promotion.
- **Oracle recovery:** Validate the complete GPEDIT backup before changing live files, then restore each file from a verified temporary copy with an atomic replacement.

## Changes in `v0.2.1:`

- **Local Group Policy Editor:** The status-bar template notice counts actionable failures. Tolerated unresolved references in loaded system templates remain in the complete Problems list without raising the default notice; the same problems in imported templates, and file or store errors, still raise it.
- **Local Group Policy Editor:** Tree expansion keeps row order, focus, selection, and neighboring subtrees stable during repeated and overlapping large expansions.
- **Local Group Policy Editor:** A 4,000-row value-prefix list opens in Show Contents with virtualized cells, supports edit/delete and Apply, and reopens with all 3,999 remaining rows; list removal stays within the measured allocation bound.
- **Local Group Policy Editor:** Categories with the same caption keep distinct navigation and per-category sort state across refresh, filtering, history, and restart. Ambiguous legacy caption sorts are ignored.
- **Local Group Policy Editor:** Failed or canceled template imports roll back files written by the current import, remove new language files, and restore any pre-existing orphan language file.
- **Local Group Policy Editor:** Template removal reports paths deleted before a partial failure and can retry cleanup of matching orphan ADML files without touching other templates.
- **Build:** Ship and E2E apphosts keep their expected embedded manifests through four alternating x64 publishes (E2E, ship, E2E, ship).

## Changes in `v0.2.0:`

- **Local Group Policy Editor:** New tool, a faithful clone of the classic Local Group Policy Editor.
  - Browse the Administrative Templates of Computer Configuration and User Configuration.
  - The policy setting dialog shows the policy's options and comment, with Previous and Next to move through the policies in order.
  - Saving writes the local policy files (`Registry.pol`, `gpt.ini`, and `comment.cmtx`) through one locked writer. Before the first write of a session, BWC keeps a backup of the three files, the last 10. After a save, the policy is refreshed.
  - Without administrator rights, on Windows Home, or without write access to the policy folder, the editor opens read-only and shows a notice.
  - Filter Options, Filter On, and Re-Apply filter the tree. All Settings lists every policy with a Path column.
  - Columns can be sorted, and the sort is kept for each node.
  - Add/Remove Templates imports ADMX templates and removes them. Classic `.adm` files are not accepted.
  - Templates that fail to load are listed in a load-error list. One bad template does not hide the rest.
  - View > Add/Remove Columns, Customize View, and Export List.
  - File > Options, and the Help menu with the web site entry, About, and the snap-in About.
  - Refresh (Action menu, context menus, toolbar, and F5) reloads the templates and the policy files.
- **Hub and installer:** The Hub and the installer now list three tools. An update from 0.1.x adds the Local Group Policy Editor.
- **Hardening:** DLL loading searches System32 only, the Hub opens release notes links only when they are plain https addresses, and app manifests carry the product version.
- **Known differences from the classic editor:**
  - Template load errors are shown in a list and a status bar notice, not in a start-up message box. Each problem has a sentence of its own.
  - BWC uses its own icons.
  - There is no Favorites menu, no Extra Registry Settings node, and no action pane.
  - The editor opens read-only when it is not elevated or on Windows Home, instead of refusing to open.
  - Saving keeps changes made outside BWC by reading and changing the files under a lock, instead of rewriting them from an older copy.
  - The Extended view pane is native, not an HTML page.
  - Ctrl+P, Ctrl+F10, Ctrl+F5, and Ctrl+Alt+Shift+F7 are not bound.
- Writing policies on Windows Home and on non-English Windows was simulated only. It has not been verified on real machines.

### Fixes included in 0.2.0

- **Updater:** Refusals relaunch the Hub from the helper's own folder at the shell's integrity level; an elevated helper never starts an elevated Hub.
- **Core:** Elevated file access, enumeration, and child creation use the held resolved path even if an ancestor junction is retargeted.
- **Local Group Policy Editor:** Read-only controls and collapsed menu commands do not respond to keyboard access keys.
- **Local Group Policy Editor:** Null settings maps use defaults, and the Add/Remove Templates dialog cannot close while an add or remove is running.
- **Local Group Policy Editor:** Additive prefixed lists remove stale values after entries are deleted or reordered.
- **Local Group Policy Editor:** Partial saves refresh the model, and save controls stay locked while a write is running.
- **Local Group Policy Editor:** Enter and Escape on an untouched trailing Show Contents row accept or cancel; committing a cleared two-column row keeps focus at the following row's first column.
- **Local Group Policy Editor:** Retrying a partial save completes version metadata and refresh, with dirty comparisons rebased to the partial disk state.
- **Local Group Policy Editor:** Show Contents accepts named explicit-list rows with empty data.
- **Local Group Policy Editor:** Long-decimal spin buttons step unsigned values without signed overflow.
- **Core:** Singleton identity uses the normalized effective data root.
- **Local Group Policy Editor:** Modal dialogs share one reservation, and queued Refresh runs after the last dialog closes.
- **Hub:** Startup update dialogs wait behind an existing modal without re-enabling the Hub early.
- **Local Group Policy Editor:** Refresh updates cached policy write access without creating another session backup.
- **Hub:** Closing the Hub cancels startup update checks and ignores late UI results.
- **Console export:** CSV fields containing line breaks are quoted.

## Changes in `v0.1.5:`

- **Update:** This update is purely to test the new BWC updater.

## Changes in `v0.1.4:`

- **Updater:** No more console window during an update.
  - The update helper that installs the update now runs hidden, so a blank command prompt window no longer appears after you accept the Windows permission prompt.
  - Reopening Better Windows Config after the update no longer flashes a console window.
  - When an update starts, Windows shows a notification: "Better Windows Config is updating and will restart automatically...". The app closes, installs the update, and reopens by itself.

## Changes in `v0.1.3:`

- **Update:** This update is purely to test the BWC updater.

## Changes in `v0.1.2:`

> [!IMPORTANT]
> **Coming from 0.1.1?** Download the 0.1.2 setup EXE above and run it. 0.1.2 installs for all users in Program Files and asks for administrator permission.
> 0.1.2 does not remove a 0.1.1 install, so uninstall 0.1.1 from Settings (Apps > Installed apps) first. Your settings are kept.
> 0.1.1 won't offer this update in the app.
> From 0.1.2 on, in-app updates ask Windows for permission once per update.

- **Installer and updater:** Installs for all users in Program Files, with Start menu shortcuts for everyone.
  - Updates are checked and verified before Windows asks for administrator permission, then install from a protected copy.
  - After an update, the Hub reopens at normal rights, not as administrator.
  - Installing and updating need administrator rights. If Better Windows Config is running in another Windows session, the update stops and says so.
  - The update dialog says when Windows will ask for permission.
  - The update helper is a native program that starts no .NET host, so .NET profiler, trace, and startup hook settings in the user's environment can't reach the administrator step.
- **Registry Editor:**
  - Remote registry editing: Connect Network Registry opens the Select Computer picker, and every command works on a connected computer.
  - Permissions: owner, auditing, and effective access. Apply keeps inherited entries.
  - Print shows progress with a Cancel button. Text export matches classic regedit byte for byte.
  - Resource values open in the classic viewers: resource lists, full resource descriptors, and requirements lists.
  - Keyboard and menus match classic: F4 for the address bar, Alt+Up for the parent key, Shift+F10 for the context menu, and a slow second click to rename. Add to Favorites and the Export branch box match the classic dialogs.
  - Screen readers announce list cells, hex bytes, and dialog controls by their classic labels. Dialogs follow high contrast themes.
  - A number too large for a DWORD or QWORD asks the classic truncation question instead of refusing.
  - Sibling keys sort in classic order.
- **Fixes:**
  - Delete, Modify, and rename act on the key the list shows, so they can't hit a value of the same name in another key.
  - A value named `(Default)` is shown separately from the key's default value.
  - A failed key delete refreshes the tree, so subkeys that were already removed no longer stay listed.
  - Keys named `.` or `..` show and work in the tree, Find, Permissions, and export.

## Changes in `v0.1.1:`

> [!IMPORTANT]
> **Coming from 0.1.0?** Download the 0.1.1 setup EXE above and run it. 0.1.0 can't update itself, and the 0.1.0 installers refuse to run on most current Windows builds. Your settings are kept. From 0.1.1 on, updates install from inside the app.

- **Updater:** Fixed checking for and downloading updates from GitHub, which always failed in 0.1.0.
  - The Hub now checks for updates at startup, quietly, and only speaks up when an update is available. Turn it off in update settings.
  - After an update installs, the Hub reopens by itself. If the install fails, the Hub reopens and says so.
  - Clearer update messages, and the download window shows its progress.
  - Beta is hidden until a beta channel exists.
- **Installer:** Fixed the installers refusing to run on Windows builds newer than 19041, and the ARM64 installer refusing ARM64 PCs.
  - Fixed installing over an existing copy, which always stopped with an error.
  - A failed or interrupted upgrade no longer blocks the next one, and the installer refuses drive roots and folders that belong to something else.
- **Registry Editor:** Fixes from the first audit.
  - A `.reg` file opened while the Registry Editor is already running now waits for an open dialog instead of being dropped, and relative paths open the right file.
  - Closing the window now waits for a running import, Load Hive, or Unload Hive.
  - A key whose values can't be read shows the classic "Cannot open" error instead of an empty list. Load Hive says up front when the privilege is missing.
  - `View` > `Font` now remembers the face and style, not just the size.
  - Find skips a match it can't show instead of stopping, and searches again after you move the selection.
  - `/e` of the whole registry writes to a temp file and only replaces the target when the export finishes.
  - Export no longer fails on a key named `.` or `..`.
  - Binary editor: typing into an empty value and past the last byte works, Backspace deletes the byte before the caret, and paste in overwrite mode overwrites.
  - Editing a Multi-String value no longer drops an odd trailing byte.
  - Favorites: a stray default value under the Favorites key no longer breaks the menu.
  - Renaming a value commits when you click away, as the tree does.
- **Hub:** Remembers the monitor and maximized state of the window. Pressing and holding Enter no longer launches a tool repeatedly. Canceling the UAC prompt for a tool is no longer shown as an error.
- **Misc:** Crash reports are always written to the log first, and log folders are capped.

### Known issues

- **UI:** Remote registry browsing is read-only, and Modify is unavailable for remote values.
- **UI:** A value literally named `(Default)` is hard to tell apart from the key's default value.
- **Misc:** Not every classic regedit behavior has been audited yet. If you notice a difference, please open an issue :)

## ℹ️ Release Info

- **GPG Signed:** Release assets come with my `.asc` GPG signatures to ensure authenticity.
- **GPG Key:** You can get my public GPG key here: https://tuxedo.rosie.run/GPG/BurntToasters_0xF2FBC20F_public.asc
- **Code Signing:** Windows binaries and installers are Authenticode-signed with Azure Artifact Signing.
- **Updates:** The built-in updater only installs an update when its manifest and installer signatures match the key built into the app.

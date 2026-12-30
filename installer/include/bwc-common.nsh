; Shared identity, host checks, and reusable macros for installer/bwc.nsi.
;
; Names here are part of the contract. The updater looks for BetterWindowsConfig.exe and
; BwcUpdate.exe by name, the Hub reads THIRD-PARTY-NOTICES.txt from its own folder, and the
; E2E harness looks for the uninstall key and shortcuts by these exact names.
; Do not rename anything here without updating docs/installer.md and the E2E harness.
;
; Every "StrCmp" and "IfErrors" below passes its fall-through label explicitly as 0, so the
; reader never has to remember which NSIS version accepts a short form.

!define BWC_PRODUCT "Better Windows Config"
!define BWC_PUBLISHER "Better Windows Config"
!define BWC_HUB_EXE "BetterWindowsConfig.exe"
!define BWC_REGEDIT_EXE "BwcRegedit.exe"
!define BWC_GPEDIT_EXE "BwcGpedit.exe"
!define BWC_SERVICES_EXE "BwcServices.exe"
!define BWC_SECPOL_EXE "BwcSecpol.exe"
!define BWC_TASKSCHD_EXE "BwcTaskschd.exe"
!define BWC_UPDATER_EXE "BwcUpdate.exe"
!define BWC_HUB_SHORTCUT "Better Windows Config.lnk"
!define BWC_REGEDIT_SHORTCUT "Registry Editor (BWC).lnk"
!define BWC_GPEDIT_SHORTCUT "Local Group Policy Editor (BWC).lnk"
!define BWC_SERVICES_SHORTCUT "Services (BWC).lnk"
!define BWC_SECPOL_SHORTCUT "Local Security Policy (BWC).lnk"
!define BWC_TASKSCHD_SHORTCUT "Task Scheduler (BWC).lnk"
; Must match Bwc.Core AppIdentity and ShortcutAumidRules.
!define BWC_HUB_AUMID "BetterWindowsConfig.Hub"
!define BWC_REGEDIT_AUMID "BetterWindowsConfig.Regedit"
!define BWC_GPEDIT_AUMID "BetterWindowsConfig.Gpedit"
!define BWC_SERVICES_AUMID "BetterWindowsConfig.Services"
!define BWC_SECPOL_AUMID "BetterWindowsConfig.Secpol"
!define BWC_TASKSCHD_AUMID "BetterWindowsConfig.Taskschd"
; Uninstall key of ship builds (HKLM, 64-bit view). E2E builds use a key under BWC-E2E\<RUNID>, in HKCU for the
; per-user sandbox and in HKLM for the E2E-only /MACHINE mode. Registry code uses SHCTX, so SetShellVarContext
; picks the hive.
!define BWC_UNINSTALL_SUBKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\BetterWindowsConfig"
!define BWC_E2E_ROOT "Software\BWC-E2E"
; E2E /MACHINE mode: the folder under Program Files and the prefix of the all-users Start menu folder.
!define BWC_E2E_FOLDER "BWC-E2E"
!define BWC_E2E_START_PREFIX "BWC-E2E-"
; The elevated updater copies the verified installer into <install folder>.upd\<32 hex>\ (docs/contracts/update-cli.md).
!define BWC_PROTECTED_SUFFIX ".upd"
!define BWC_HEX "0123456789abcdef"
!define BWC_MANIFEST "installed-files.txt"
!define BWC_UNINSTALLER "Uninstall.exe"
; Upgrade staging and backup folders sit next to the install folder. They hold the only copy of
; the previous version until an upgrade succeeds, so they are never removed while they may be needed.
!define BWC_STAGE_SUFFIX ".new"
!define BWC_BACKUP_SUFFIX ".old"
; Written in the install folder before the backup is removed. Both present at the next run means the
; upgrade finished, so the backup is removed. The uninstaller deletes it. Not in the payload.
!define BWC_CLEANUP_MARKER "upgrade-cleanup-pending"
; The folder in <install folder>.old for the saved registration and shortcuts. It is made before the first file moves, so
; it also marks the backup as the work of a setup.
!define BWC_ROLLBACK_STATE "rollback-state"
; Windows 10 2004 (19041) is TargetPlatformMinVersion in build/Bwc.WinUIApp.props.
!define BWC_MIN_BUILD 19041
!define BWC_RUNID_CHARS "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_"
!define BWC_DIGITS "0123456789"

; Runtime state shared by install and uninstall. Set in .onInit and un.onInit.
!ifdef BWC_E2E
Var BwcRunId
!endif
Var BwcShortcutDir
Var BwcUninstallKey
Var BwcParentPid
Var BwcCloseArgs
Var BwcCommitStarted
Var BwcMovedIn
Var BwcOutFailed
Var BwcRestoreFailed
Var BwcShellStateFailed
Var BwcShellRestoreFailed
Var BwcShellShortcutWritesStarted
Var BwcRegistrationExisted
Var BwcRegistrationRootName
Var BwcPendingKeyHandle
Var BwcTargetLockHandle
Var BwcTargetMutexName
Var BwcCryptoProvider
Var BwcCryptoHash
Var BwcHashLength
Var BwcHashBytes
Var BwcLockReady
; "1" once the section has confirmed that <install folder>.new is free to use (absent, empty, or ours).
Var BwcStageOwned
; The open manifest in <install folder>.new, or "" while it is closed. .onInstFailed closes it.
Var BwcStageManifest
; What a setup that was cut off left behind: "restore", "finish", or "" (see BwcFindInterrupted).
Var BwcInterrupted
; "1" from the moment the install folder is known until the installed Hub was started after a failure (/RELAUNCH).
Var BwcRelaunchReady
; "1" for a per-machine run: every ship run, and the E2E flavor with /MACHINE. "0" is the E2E per-user sandbox.
Var BwcMachine
; Per-machine target rules. The root is what a recorded InstallLocation must be inside, and the default is the folder
; used when nothing valid is recorded.
Var BwcMachineRoot
Var BwcDefaultDir
; The raw /D= value (NSIS drops it from the command line). BwcHintNote carries a log line for the section when the value
; is ignored.
Var BwcRawDir
Var BwcHintNote
; The uninstaller's template cleanup: <ProgramData>\BetterWindowsConfig and its PolicyDefinitions store folder.
Var BwcDataRoot
Var BwcStoreDir

; ---------------------------------------------------------------------------
; Refuses with TEXT, before any change. MessageBox is skipped in silent mode because NSIS would otherwise show it and
; block /S. A refusal in .onInit ends the setup before .onInstFailed runs, so an update (/RELAUNCH) starts the installed
; Hub again from here (installer.md M88). The uninstaller has no such switch.
; ---------------------------------------------------------------------------

!macro BWC_DIR_REFUSE TEXT
  IfSilent +2 0
  MessageBox MB_OK|MB_ICONSTOP "${TEXT}"
  !ifndef __UNINSTALL__
    Call BwcRelaunchAfterFailure
  !endif
  Abort "${TEXT}"
!macroend

; ---------------------------------------------------------------------------
; Host checks (install only). Both run in .onInit, before any file is touched.
; ---------------------------------------------------------------------------

Function BwcCheckHost
  ; CurrentBuildNumber is a string such as "26200". A failed read is empty, which compares as 0
  ; and refuses. IntCmp takes its labels as equal, less, greater: less refuses, the others go on.
  ReadRegStr $0 HKLM "SOFTWARE\Microsoft\Windows NT\CurrentVersion" "CurrentBuildNumber"
  IntCmp $0 ${BWC_MIN_BUILD} BwcHost_ok BwcHost_old BwcHost_ok
  BwcHost_old:
  !insertmacro BWC_DIR_REFUSE "${BWC_PRODUCT} needs Windows 10 build ${BWC_MIN_BUILD} or later. This PC reports build $0. Nothing was changed."
  BwcHost_ok:
FunctionEnd

; The native machine comes from IsWow64Process2. GetNativeSystemInfo is not used: it reports AMD64 to
; the emulated 32-bit setup stub on an ARM64 PC. IMAGE_FILE_MACHINE_AMD64 = 34404, ARM64 = 43620.
; The ARM64 installer needs an ARM64 host. The x64 installer also runs on ARM64, under emulation.
; A failed call aborts rather than guessing.
Function BwcCheckArchitecture
  System::Call 'kernel32::GetCurrentProcess() p .r1'
  System::Call 'kernel32::IsWow64Process2(p r1, *i .r2, *i .r3) i .r0'
  StrCmp $0 "0" BwcArch_unreadable 0
  StrCmp "${BWC_ARCH}" "arm64" 0 BwcArch_x64
  StrCmp $3 "43620" BwcArch_ok BwcArch_bad
  BwcArch_x64:
  StrCmp $3 "34404" BwcArch_ok 0
  StrCmp $3 "43620" BwcArch_ok BwcArch_bad
  BwcArch_unreadable:
  StrCpy $3 "unreadable"
  BwcArch_bad:
  !insertmacro BWC_DIR_REFUSE "This installer is for ${BWC_RID}. This PC reports machine code $3. Download the matching installer. Nothing was changed."
  BwcArch_ok:
FunctionEnd

; ---------------------------------------------------------------------------
; Install folder checks, run by .onInit. The folder is accepted when it is absent, holds no file, holds this
; product's manifest, or is what a setup that was cut off left. A file, a drive root, and a share root are
; refused. BwcTrimInstDir removes trailing backslashes first.
; ---------------------------------------------------------------------------

; Removes every trailing backslash from $INSTDIR, so the quoted --install-dir argument stays intact.
!macro BWC_TRIM_INSTDIR_BODY
  BwcTrim_loop:
  StrLen $R1 $INSTDIR
  StrCmp $R1 "0" BwcTrim_done 0
  StrCpy $R2 $INSTDIR 1 -1
  StrCmp $R2 "\" 0 BwcTrim_done
  StrCpy $INSTDIR $INSTDIR -1
  Goto BwcTrim_loop
  BwcTrim_done:
!macroend

Function BwcTrimInstDir
  !insertmacro BWC_TRIM_INSTDIR_BODY
FunctionEnd

Function un.BwcTrimInstDir
  !insertmacro BWC_TRIM_INSTDIR_BODY
FunctionEnd

; NSIS drops /D= from $CMDLINE and replaces a root given to /D= with the default folder before .onInit runs.
; This reads the raw /D= value from GetCommandLineW and refuses a root, so the refusal still happens.
; An empty value is not refused. The value stays in $R9, which BwcTrimInstDir and BwcIsRoot do not use.
Function BwcCheckRawDir
  System::Call 'kernel32::GetCommandLineW() t .R9'
  StrLen $R7 $R9
  StrCpy $R6 0
  BwcRaw_find:
  IntCmp $R6 $R7 BwcRaw_done BwcRaw_scan BwcRaw_done
  BwcRaw_scan:
  StrCpy $R5 $R9 3 $R6
  StrCmp $R5 "/D=" BwcRaw_found 0
  IntOp $R6 $R6 + 1
  Goto BwcRaw_find
  BwcRaw_found:
  IntOp $R6 $R6 + 3
  StrCpy $R9 $R9 "" $R6
  BwcRaw_trim:
  StrLen $R7 $R9
  StrCmp $R7 "0" BwcRaw_checked 0
  StrCpy $R5 $R9 1 -1
  StrCmp $R5 " " 0 BwcRaw_checked
  StrCpy $R9 $R9 -1
  Goto BwcRaw_trim
  BwcRaw_checked:
  StrCpy $BwcRawDir $R9
  StrCmp $R9 "" BwcRaw_done 0
  StrCpy $R8 $INSTDIR
  StrCpy $INSTDIR $R9
  Call BwcTrimInstDir
  Call BwcIsRoot
  StrCpy $INSTDIR $R8
  StrCmp $R0 "1" 0 BwcRaw_done
  !insertmacro BWC_DIR_REFUSE "$R9 is the root of a drive or a network share. Choose a folder inside it. Nothing was changed."
  BwcRaw_done:
FunctionEnd

; $R0 = "1" when $INSTDIR is empty, a drive root (C:), or a server or share root (\\server\share).
; Counts the backslashes of a UNC path: \\server\share has 3, so 3 or fewer is a root or an incomplete path.
Function BwcIsRoot
  StrCpy $R0 "0"
  StrLen $R1 $INSTDIR
  StrCmp $R1 "0" BwcRoot_yes 0
  StrCpy $R2 $INSTDIR 2 0
  StrCmp $R2 "\\" BwcRoot_unc 0
  StrCmp $R1 "2" 0 BwcRoot_no
  StrCpy $R2 $INSTDIR 1 1
  StrCmp $R2 ":" BwcRoot_yes BwcRoot_no
  BwcRoot_unc:
  StrCpy $R3 0
  StrCpy $R4 0
  BwcRoot_count:
  IntCmp $R3 $R1 BwcRoot_counted BwcRoot_step BwcRoot_counted
  BwcRoot_step:
  StrCpy $R5 $INSTDIR 1 $R3
  StrCmp $R5 "\" 0 +2
  IntOp $R4 $R4 + 1
  IntOp $R3 $R3 + 1
  Goto BwcRoot_count
  BwcRoot_counted:
  IntCmp $R4 3 BwcRoot_yes BwcRoot_yes BwcRoot_no
  BwcRoot_yes:
  StrCpy $R0 "1"
  BwcRoot_no:
FunctionEnd

; $R7 = folder, $R6 = a file name that does not count ("" for none). $R0 = "1" when no file is in the folder or in any
; folder below it, also when the folder is absent. Empty folders do not count: a setup that is cut off at its end leaves
; them, and nothing is lost with them. Calls itself for each subfolder and keeps $R1, $R2, and $R7.
Function BwcTreeHasNoFiles
  Push $R1
  Push $R2
  StrCpy $R0 "1"
  FindFirst $R1 $R2 "$R7\*.*"
  BwcTree_loop:
  StrCmp $R2 "" BwcTree_done 0
  StrCmp $R2 "." BwcTree_next 0
  StrCmp $R2 ".." BwcTree_next 0
  IfFileExists "$R7\$R2\*.*" BwcTree_folder 0
  StrCmp $R2 $R6 BwcTree_next 0
  StrCpy $R0 "0"
  Goto BwcTree_done
  BwcTree_folder:
  Push $R7
  StrCpy $R7 "$R7\$R2"
  Call BwcTreeHasNoFiles
  Pop $R7
  StrCmp $R0 "1" 0 BwcTree_done
  BwcTree_next:
  FindNext $R1 $R2
  Goto BwcTree_loop
  BwcTree_done:
  FindClose $R1
  Pop $R2
  Pop $R1
FunctionEnd

; $R0 = "1" when <install folder>.new is absent, holds no file, or holds this product's staging manifest. "0" when
; it is a file or any other folder. Such a folder is never removed. A setup that was cut off just before its last move
; left the new uninstaller there (BwcFindInterrupted has checked that).
Function BwcStageFree
  StrCpy $R0 "1"
  IfFileExists "$INSTDIR${BWC_STAGE_SUFFIX}\*.*" BwcSf_dir BwcSf_notdir
  BwcSf_notdir:
  IfFileExists "$INSTDIR${BWC_STAGE_SUFFIX}" BwcSf_file BwcSf_done
  BwcSf_dir:
  IfFileExists "$INSTDIR${BWC_STAGE_SUFFIX}\${BWC_MANIFEST}" BwcSf_done 0
  StrCpy $R7 "$INSTDIR${BWC_STAGE_SUFFIX}"
  StrCpy $R6 ""
  StrCmp $BwcInterrupted "finish" 0 +2
  StrCpy $R6 "${BWC_UNINSTALLER}"
  Call BwcTreeHasNoFiles
  Goto BwcSf_done
  BwcSf_file:
  StrCpy $R0 "0"
  BwcSf_done:
FunctionEnd

; Aborts before any change when <install folder>.new belongs to something else. Names the folder.
Function BwcCheckStageFree
  Call BwcStageFree
  StrCmp $R0 "1" BwcStage_ok 0
  !insertmacro BWC_DIR_REFUSE "The folder $INSTDIR${BWC_STAGE_SUFFIX} is in the way and is not a Better Windows Config staging folder. Move it, then run the installer again. Nothing was changed."
  BwcStage_ok:
FunctionEnd

; Removes <install folder>.new. $R0 = "1" when no file is left in it. A file that is in use stays. The manifest is then
; written again, because it is the mark that lets the next run remove the folder.
Function BwcRemoveStage
  RMDir /r "$INSTDIR${BWC_STAGE_SUFFIX}"
  StrCpy $R7 "$INSTDIR${BWC_STAGE_SUFFIX}"
  StrCpy $R6 ""
  Call BwcTreeHasNoFiles
  StrCmp $R0 "1" BwcStageGone_done 0
  FileOpen $R8 "$INSTDIR${BWC_STAGE_SUFFIX}\${BWC_MANIFEST}" a
  FileClose $R8
  BwcStageGone_done:
FunctionEnd

; Looks for the folders of a setup that was cut off (its process ended without the failure path, installer.md M83 to M87).
; Changes nothing. BwcCommit makes <install folder>.old with a rollback-state folder first, moves the old manifest out
; before the old files, and moves the new manifest in after the new files. So:
;   no manifest in the install folder  -> "restore": old and new files are mixed, and the old ones go back first.
;   a manifest in the install folder   -> "finish": the new version is in place, and only the backup is left.
; A backup counts as the work of a setup when it has rollback-state or no old file at all. Setups up to 0.4.1 did not make
; rollback-state at the start, so for them the staging folder is the proof: it has a manifest before the swap ends, and no
; file but the uninstaller after it. Without proof $BwcInterrupted stays "", and BwcClearFinishedBackup refuses the folder.
Function BwcFindInterrupted
  StrCpy $BwcInterrupted ""
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\*.*" 0 BwcInt_done
  IfFileExists "$INSTDIR\${BWC_CLEANUP_MARKER}" BwcInt_done 0
  ; $R0 = "1" when the backup itself is proof.
  StrCpy $R0 "1"
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\${BWC_ROLLBACK_STATE}\*.*" BwcInt_backupKnown 0
  StrCpy $R7 "$INSTDIR${BWC_BACKUP_SUFFIX}"
  StrCpy $R6 "${BWC_UNINSTALLER}"
  Call BwcTreeHasNoFiles
  BwcInt_backupKnown:
  IfFileExists "$INSTDIR\${BWC_MANIFEST}" BwcInt_installed 0
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\${BWC_MANIFEST}" BwcInt_oldVersion 0
  ; No old version anywhere: a first install, or a backup that no setup made.
  StrCmp $R0 "1" 0 BwcInt_done
  IfFileExists "$INSTDIR${BWC_STAGE_SUFFIX}\${BWC_MANIFEST}" BwcInt_restore BwcInt_finish
  BwcInt_oldVersion:
  StrCmp $R0 "1" BwcInt_restore 0
  IfFileExists "$INSTDIR${BWC_STAGE_SUFFIX}\${BWC_MANIFEST}" BwcInt_restore BwcInt_done
  BwcInt_installed:
  StrCmp $R0 "1" BwcInt_finish 0
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\${BWC_MANIFEST}" 0 BwcInt_done
  IfFileExists "$INSTDIR${BWC_STAGE_SUFFIX}\*.*" 0 BwcInt_done
  StrCpy $R7 "$INSTDIR${BWC_STAGE_SUFFIX}"
  StrCpy $R6 "${BWC_UNINSTALLER}"
  Call BwcTreeHasNoFiles
  StrCmp $R0 "1" BwcInt_finish BwcInt_done
  BwcInt_restore:
  StrCpy $BwcInterrupted "restore"
  Return
  BwcInt_finish:
  StrCpy $BwcInterrupted "finish"
  BwcInt_done:
FunctionEnd

; Refuses the install folder: a file, a drive or share root, or a folder that holds a file and has no
; installed-files.txt. Then checks the staging folder. Runs before any change, after BwcFindInterrupted.
Function BwcCheckInstDir
  Call BwcIsRoot
  StrCmp $R0 "1" BwcDir_root 0
  IfFileExists "$INSTDIR" 0 BwcDir_free
  IfFileExists "$INSTDIR\*.*" BwcDir_isdir BwcDir_isfile
  BwcDir_isfile:
  !insertmacro BWC_DIR_REFUSE "$INSTDIR is a file, not a folder. Move it, then run the installer again. Nothing was changed."
  BwcDir_isdir:
  IfFileExists "$INSTDIR\${BWC_MANIFEST}" BwcDir_free 0
  StrCmp $BwcInterrupted "restore" BwcDir_free 0
  StrCpy $R7 "$INSTDIR"
  StrCpy $R6 ""
  Call BwcTreeHasNoFiles
  StrCmp $R0 "1" BwcDir_free 0
  !insertmacro BWC_DIR_REFUSE "$INSTDIR is not empty and is not a Better Windows Config install (no ${BWC_MANIFEST}). Move it, then run the installer again. Nothing was changed."
  BwcDir_root:
  !insertmacro BWC_DIR_REFUSE "$INSTDIR is the root of a drive or a network share. Nothing was changed."
  BwcDir_free:
  Call BwcCheckStageFree
FunctionEnd

; Returns $R0 = "1" when $R9 names an existing directory. A directory at a shortcut's .lnk path is an obstruction,
; not a shortcut that can be snapshotted or replaced, so reject it before staging or changing the installed version.
Function BwcIsPathDirectory
  StrCpy $R0 "0"
  IfFileExists "$R9" 0 BwcPathDirectory_done
  System::Call 'kernel32::GetFileAttributesW(t "$R9") i .R1'
  IntCmp $R1 -1 BwcPathDirectory_done BwcPathDirectory_done BwcPathDirectory_attributes
  BwcPathDirectory_attributes:
  IntOp $R1 $R1 & 0x10
  StrCmp $R1 "16" 0 BwcPathDirectory_done
  StrCpy $R0 "1"
  BwcPathDirectory_done:
FunctionEnd

; Refuses a directory at any product shortcut path before staging. Setup can safely overwrite an existing .lnk file,
; but a directory there cannot be captured as the previous shortcut and must remain owned by its creator.
!macro BWC_CHECK_SHORTCUT_PATH NAME
  StrCpy $R9 "$BwcShortcutDir\${NAME}"
  Call BwcIsPathDirectory
  StrCmp $R0 "1" BwcShortcutPathDirectory_found 0
!macroend

Function BwcCheckShortcutPathDirectories
  !insertmacro BWC_CHECK_SHORTCUT_PATH "${BWC_HUB_SHORTCUT}"
  !insertmacro BWC_CHECK_SHORTCUT_PATH "${BWC_REGEDIT_SHORTCUT}"
  !insertmacro BWC_CHECK_SHORTCUT_PATH "${BWC_GPEDIT_SHORTCUT}"
  !insertmacro BWC_CHECK_SHORTCUT_PATH "${BWC_SERVICES_SHORTCUT}"
  !insertmacro BWC_CHECK_SHORTCUT_PATH "${BWC_SECPOL_SHORTCUT}"
  !insertmacro BWC_CHECK_SHORTCUT_PATH "${BWC_TASKSCHD_SHORTCUT}"
  Return
  BwcShortcutPathDirectory_found:
  !insertmacro BWC_DIR_REFUSE "A directory is in the way of a ${BWC_PRODUCT} shortcut at $R9. Move it, then run setup again. Nothing was changed."
FunctionEnd

; ---------------------------------------------------------------------------
; Strict character check, written inline so that install and uninstall can both use it.
; RESULT becomes "1" when the value is not empty and every character of VALUE appears in ALLOWED,
; otherwise "0". Uses $R3 to $R8. ID keeps the labels unique within the function it is used in.
; ---------------------------------------------------------------------------

!macro BWC_CHARS_OK ID VALUE ALLOWED RESULT
  StrCpy ${RESULT} "0"
  StrLen $R3 ${VALUE}
  StrCmp $R3 "0" BwcChk_${ID}_done 0
  StrLen $R6 ${ALLOWED}
  StrCpy $R4 0
  BwcChk_${ID}_char:
  StrCpy $R5 ${VALUE} 1 $R4
  StrCpy $R7 0
  BwcChk_${ID}_allowed:
  StrCpy $R8 ${ALLOWED} 1 $R7
  StrCmp $R8 $R5 BwcChk_${ID}_found 0
  IntOp $R7 $R7 + 1
  IntCmp $R7 $R6 BwcChk_${ID}_bad BwcChk_${ID}_allowed BwcChk_${ID}_bad
  BwcChk_${ID}_found:
  IntOp $R4 $R4 + 1
  IntCmp $R4 $R3 BwcChk_${ID}_all BwcChk_${ID}_char BwcChk_${ID}_all
  BwcChk_${ID}_all:
  StrCpy ${RESULT} "1"
  Goto BwcChk_${ID}_done
  BwcChk_${ID}_bad:
  StrCpy ${RESULT} "0"
  BwcChk_${ID}_done:
!macroend

; ---------------------------------------------------------------------------
; Close running BWC processes with the copy of BwcUpdate.exe that is being installed. The body is
; shared by the install and uninstall functions. ID keeps labels unique. EXE is the helper's path.
; DIR is the folder whose apps are closed: the install folder.
; $BwcCloseArgs holds the optional "--exclude-pid <n>" (the updater that launched this setup).
;
; Exit 0 continues. Exit 3 means a process is still running: interactive runs offer Retry or
; Cancel, silent runs abort with exit code 2. Exit 4 means a BWC process runs in another Windows
; session: the setup aborts at once (no retry can close it from here), silent runs with exit code 4.
; Any other exit (bad arguments, a missing or unrunnable helper) aborts. Nothing is changed before
; this step succeeds.
; ---------------------------------------------------------------------------

!macro BWC_CLOSE_APPS_BODY ID EXE DIR
  BwcClose_${ID}_run:
  nsExec::ExecToLog '"${EXE}" --close-running --install-dir "${DIR}" $BwcCloseArgs --timeout-seconds 30'
  Pop $0
  StrCmp $0 "0" BwcClose_${ID}_done 0
  StrCmp $0 "3" BwcClose_${ID}_busy 0
  StrCmp $0 "4" BwcClose_${ID}_session 0
  DetailPrint "The close step failed (exit $0). Nothing was changed."
  Abort "Stopped: the close step failed (exit $0). Nothing was changed."
  BwcClose_${ID}_session:
  DetailPrint "Better Windows Config runs in another Windows session (see the lines above). It was not closed."
  IfSilent BwcClose_${ID}_sessionSilent 0
  MessageBox MB_OK|MB_ICONSTOP "${BWC_PRODUCT}, Registry Editor (BWC), Local Group Policy Editor (BWC), Services (BWC), Local Security Policy (BWC), or Task Scheduler (BWC) is running in another Windows session, for example for another signed-in user. Sign that user out or close the apps there, then run setup again. Nothing was changed."
  Abort "Stopped: Better Windows Config runs in another Windows session. Nothing was changed."
  BwcClose_${ID}_sessionSilent:
  SetErrorLevel 4
  Abort "Stopped: Better Windows Config runs in another Windows session. Nothing was changed."
  BwcClose_${ID}_busy:
  DetailPrint "Better Windows Config is still running from ${DIR}."
  IfSilent BwcClose_${ID}_silent 0
  MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "${BWC_PRODUCT}, Registry Editor (BWC), Local Group Policy Editor (BWC), Services (BWC), Local Security Policy (BWC), or Task Scheduler (BWC) is still running from ${DIR}.$\r$\n$\r$\nClose those windows, then click Retry. Click Cancel to stop without changing anything." IDRETRY BwcClose_${ID}_run
  Abort "Stopped: Better Windows Config is still running. Nothing was changed."
  BwcClose_${ID}_silent:
  SetErrorLevel 2
  Abort "Stopped: Better Windows Config is still running. Nothing was changed."
  BwcClose_${ID}_done:
!macroend

; ---------------------------------------------------------------------------
; Wait for the updater that launched this setup (/PARENTPID). The updater starts the installer and exits
; at once, so its copy of BwcUpdate.exe is not held for long. The wait runs before the close step, so
; no file is replaced while the parent still runs. $BwcParentPid holds the pid. EXE is the helper's path.
;
; Exit 0 continues. Exit 3 means the parent still runs: interactive runs offer Retry or Cancel, silent
; runs abort with exit code 2. Any other exit aborts. Nothing is changed before this step succeeds.
; ---------------------------------------------------------------------------

!macro BWC_WAIT_PARENT_BODY ID EXE
  BwcWait_${ID}_run:
  nsExec::ExecToLog '"${EXE}" --wait-pid $BwcParentPid --timeout-seconds 30'
  Pop $0
  StrCmp $0 "0" BwcWait_${ID}_done 0
  StrCmp $0 "3" BwcWait_${ID}_busy 0
  DetailPrint "The wait for the updater failed (exit $0). Nothing was changed."
  Abort "Stopped: the wait for the updater failed (exit $0). Nothing was changed."
  BwcWait_${ID}_busy:
  DetailPrint "The updater (pid $BwcParentPid) is still running."
  IfSilent BwcWait_${ID}_silent 0
  MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "The Better Windows Config updater is still running. Click Retry to wait again, or Cancel to stop without changing anything." IDRETRY BwcWait_${ID}_run
  Abort "Stopped: the updater is still running. Nothing was changed."
  BwcWait_${ID}_silent:
  SetErrorLevel 2
  Abort "Stopped: the updater is still running. Nothing was changed."
  BwcWait_${ID}_done:
!macroend

; ---------------------------------------------------------------------------
; Write System.AppUserModel.ID to a shortcut with the installed BwcUpdate.exe --set-aumid (installer.md M45,
; update-elevation.md SA). No PowerShell: an elevated PowerShell loads the user's modules and compiles in %TEMP%.
; The updater is the self-contained copy in the install folder, which a standard user cannot write in a per-machine
; install. Non-fatal: a warning is logged and the install continues. The running apps still set their own AUMID at
; startup. Uses $0.
; ---------------------------------------------------------------------------

!macro BWC_SET_AUMID_BODY SHORTCUT APPID
  nsExec::ExecToLog '"$INSTDIR\${BWC_UPDATER_EXE}" --set-aumid "${SHORTCUT}" ${APPID}'
  Pop $0
  StrCmp $0 "0" +2 0
  DetailPrint "WARNING: AppUserModelID ${APPID} was not written to ${SHORTCUT} (helper exit $0). Taskbar grouping of a pinned shortcut may differ."
!macroend

; Sets RESULT to "1" when VALUE is a relative path that may be moved: no leading "\", no ":" at position 2,
; and no "/", ":", or ".." anywhere. Uses $R5 to $R8. ID keeps the labels unique.
!macro BWC_PATH_LINE_OK ID VALUE RESULT
  StrCpy ${RESULT} "0"
  StrCpy $R5 ${VALUE} 1 0
  StrCmp $R5 "\" BwcPl_${ID}_done 0
  StrCpy $R5 ${VALUE} 1 1
  StrCmp $R5 ":" BwcPl_${ID}_done 0
  StrLen $R6 ${VALUE}
  StrCpy $R5 0
  BwcPl_${ID}_char:
  IntCmp $R5 $R6 BwcPl_${ID}_clean BwcPl_${ID}_scan BwcPl_${ID}_clean
  BwcPl_${ID}_scan:
  StrCpy $R7 ${VALUE} 1 $R5
  StrCmp $R7 "/" BwcPl_${ID}_done 0
  StrCmp $R7 ":" BwcPl_${ID}_done 0
  IntOp $R8 $R5 + 1
  StrCpy $R8 ${VALUE} 1 $R8
  StrCmp $R7 "." 0 BwcPl_${ID}_next
  StrCmp $R8 "." BwcPl_${ID}_done 0
  BwcPl_${ID}_next:
  IntOp $R5 $R5 + 1
  Goto BwcPl_${ID}_char
  BwcPl_${ID}_clean:
  StrCpy ${RESULT} "1"
  BwcPl_${ID}_done:
!macroend

; E2E flavor only: ends this process at POINT, as a power cut or a killed setup does. Uses $R0.
!macro BWC_TEST_CUT POINT
  !ifdef BWC_E2E
    ReadEnvStr $R0 "BWC_E2E_INSTALLER_CUT_AT"
    StrCmp $R0 "${POINT}" 0 BwcTestCut_${POINT}_no
    System::Call 'kernel32::TerminateProcess(p -1, i 41)'
    BwcTestCut_${POINT}_no:
  !endif
!macroend

; ---------------------------------------------------------------------------
; One walk over a manifest (installed-files.txt) for the move-out, the restore, and the recovery. ACTION is a macro that gets
; the ID and works on the relative path in $R1. It jumps to BwcWalk_<ID>_next to go on early, or to BwcWalk_<ID>_stop when
; it failed. Empty lines, absolute paths, and lines with "..", "/", or ":" are skipped, so nothing outside the folders is
; touched. RESULT, a Var, is "1" after a failure, also when the manifest cannot be opened, else "0". Uses $R0 to $R8.
; ---------------------------------------------------------------------------

!macro BWC_WALK_LISTED ID MANIFEST ACTION RESULT
  StrCpy ${RESULT} "0"
  ; An earlier Delete or RMDir can leave the error flag set (a folder that still holds a user file). It must not stop the
  ; walk, so it is cleared before the first check.
  ClearErrors
  FileOpen $R0 "${MANIFEST}" r
  IfErrors BwcWalk_${ID}_failed 0
  BwcWalk_${ID}_next:
  ClearErrors
  FileRead $R0 $R1
  IfErrors BwcWalk_${ID}_close 0
  ; FileRead keeps the trailing CR LF (or LF). Strip LF first, then CR.
  StrCpy $R3 $R1 1 -1
  StrCmp $R3 "$\n" 0 +2
  StrCpy $R1 $R1 -1
  StrCpy $R3 $R1 1 -1
  StrCmp $R3 "$\r" 0 +2
  StrCpy $R1 $R1 -1
  StrCmp $R1 "" BwcWalk_${ID}_next 0
  !insertmacro BWC_PATH_LINE_OK "${ID}_path" "$R1" $R2
  StrCmp $R2 "1" 0 BwcWalk_${ID}_next
  !insertmacro ${ACTION} "${ID}"
  Goto BwcWalk_${ID}_next
  BwcWalk_${ID}_stop:
  FileClose $R0
  BwcWalk_${ID}_failed:
  StrCpy ${RESULT} "1"
  Goto BwcWalk_${ID}_done
  BwcWalk_${ID}_close:
  FileClose $R0
  BwcWalk_${ID}_done:
!macroend

; Removes the folders above FILE that are empty, up to ROOT, which stays. Uses $R4.
!macro BWC_REMOVE_EMPTY_PARENTS ID FILE ROOT
  StrCpy $R4 "${FILE}"
  BwcParents_${ID}_up:
  ${GetParent} "$R4" $R4
  StrCmp $R4 "" BwcParents_${ID}_done 0
  StrCmp $R4 "${ROOT}" BwcParents_${ID}_done 0
  ClearErrors
  RMDir "$R4"
  IfErrors BwcParents_${ID}_done BwcParents_${ID}_up
  BwcParents_${ID}_done:
!macroend

; Walk action of the move-out: one listed file goes from the install folder to <install folder>.old. A folder that the
; move empties is removed.
!macro BWC_MOVE_OUT_ONE ID
  IfFileExists "$INSTDIR\$R1" 0 BwcWalk_${ID}_next
  ${GetParent} "$INSTDIR${BWC_BACKUP_SUFFIX}\$R1" $R4
  CreateDirectory "$R4"
  ClearErrors
  Rename "$INSTDIR\$R1" "$INSTDIR${BWC_BACKUP_SUFFIX}\$R1"
  IfErrors BwcWalk_${ID}_stop 0
  !insertmacro BWC_REMOVE_EMPTY_PARENTS "${ID}" "$INSTDIR\$R1" "$INSTDIR"
!macroend

; Walk action of the restore: one listed file goes back from <install folder>.old. A file that is not in the backup is
; skipped.
!macro BWC_RESTORE_ONE ID
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\$R1" 0 BwcWalk_${ID}_next
  ${GetParent} "$INSTDIR\$R1" $R4
  CreateDirectory "$R4"
  Delete "$INSTDIR\$R1"
  ClearErrors
  Rename "$INSTDIR${BWC_BACKUP_SUFFIX}\$R1" "$INSTDIR\$R1"
  IfErrors BwcWalk_${ID}_stop 0
!macroend

; Walk action of the recovery, over the manifest in <install folder>.new: writes a file to $R9 when the cut-off setup had
; moved it in (it is gone from .new, and the install folder has it). A folder that the move-in made and never filled is
; removed.
!macro BWC_LIST_MOVED_IN_ONE ID
  IfFileExists "$INSTDIR${BWC_STAGE_SUFFIX}\$R1" BwcWalk_${ID}_notMoved 0
  IfFileExists "$INSTDIR\$R1" 0 BwcWalk_${ID}_notMoved
  ClearErrors
  FileWrite $R9 "$R1$\r$\n"
  IfErrors BwcWalk_${ID}_stop BwcWalk_${ID}_next
  BwcWalk_${ID}_notMoved:
  !insertmacro BWC_REMOVE_EMPTY_PARENTS "${ID}" "$INSTDIR\$R1" "$INSTDIR"
!macroend

; ---------------------------------------------------------------------------
; Per-machine rules. They run for every ship build, and for the E2E flavor with /MACHINE. See
; docs/failure-modes/installer.md, "Per-machine install and migration (0.1.2)".
; ---------------------------------------------------------------------------

; Sets RESULT to "1" when the process token is elevated, otherwise "0". A token that cannot be read counts as not
; elevated. TokenElevation is information class 20. Uses $1 to $6. ID keeps the labels unique.
!macro BWC_IS_ELEVATED_BODY ID RESULT
  StrCpy ${RESULT} "0"
  System::Call 'kernel32::GetCurrentProcess() p .r1'
  System::Call 'advapi32::OpenProcessToken(p r1, i 8, *p .r2) i .r3'
  StrCmp $3 "0" BwcElev_${ID}_done 0
  System::Call 'advapi32::GetTokenInformation(p r2, i 20, *i .r4, i 4, *i .r5) i .r6'
  System::Call 'kernel32::CloseHandle(p r2)'
  StrCmp $6 "0" BwcElev_${ID}_done 0
  StrCmp $4 "0" BwcElev_${ID}_done 0
  StrCpy ${RESULT} "1"
  BwcElev_${ID}_done:
!macroend

; The per-machine install writes Program Files, HKLM, and the all-users Start menu. The ship setup asks for
; elevation in its manifest, so this only catches a token that was lowered (for example by RunAsInvoker). The E2E
; flavor never asks: with /MACHINE it needs a shell that is already elevated, and refuses otherwise.
Function BwcRequireElevated
  !insertmacro BWC_IS_ELEVATED_BODY "in" $R1
  StrCmp $R1 "1" BwcRequire_ok 0
  !ifdef BWC_E2E
    !insertmacro BWC_DIR_REFUSE "The E2E /MACHINE mode needs a shell that is already elevated, and it never asks for elevation. Nothing was changed."
  !else
    !insertmacro BWC_DIR_REFUSE "${BWC_PRODUCT} must be installed by an administrator, and this setup is not elevated. Nothing was changed."
  !endif
  BwcRequire_ok:
FunctionEnd

Function un.BwcRequireElevated
  !insertmacro BWC_IS_ELEVATED_BODY "un" $R1
  StrCmp $R1 "1" BwcRequireUn_ok 0
  !ifdef BWC_E2E
    !insertmacro BWC_DIR_REFUSE "The E2E /MACHINE mode needs a shell that is already elevated, and it never asks for elevation. Nothing was changed."
  !else
    !insertmacro BWC_DIR_REFUSE "${BWC_PRODUCT} must be uninstalled by an administrator, and this uninstaller is not elevated. Nothing was changed."
  !endif
  BwcRequireUn_ok:
FunctionEnd

; Per-machine runs use the 64-bit registry view and the all-users shell folders. The per-user E2E sandbox keeps the
; defaults it always had. SHCTX in the registry code follows SetShellVarContext (HKLM for all, HKCU for current).
Function BwcApplyContext
  StrCmp $BwcMachine "1" BwcCtx_machine 0
  SetShellVarContext current
  Return
  BwcCtx_machine:
  SetRegView 64
  SetShellVarContext all
FunctionEnd

Function un.BwcApplyContext
  StrCmp $BwcMachine "1" BwcCtxUn_machine 0
  SetShellVarContext current
  Return
  BwcCtxUn_machine:
  SetRegView 64
  SetShellVarContext all
FunctionEnd

; $R1 = "1" when $R0 is a plain absolute drive path: "X:\" and more, with no "..", no "/", and no double quote
; (it goes into quoted command lines). A UNC path is not plain. Uses $R2 to $R5.
!macro BWC_PLAIN_ABS_BODY
  StrCpy $R1 "0"
  StrLen $R2 $R0
  IntCmp $R2 4 BwcPlain_len BwcPlain_done BwcPlain_len
  BwcPlain_len:
  StrCpy $R3 $R0 1 1
  StrCmp $R3 ":" 0 BwcPlain_done
  StrCpy $R3 $R0 1 2
  StrCmp $R3 "\" 0 BwcPlain_done
  StrCpy $R4 0
  BwcPlain_scan:
  IntCmp $R4 $R2 BwcPlain_ok BwcPlain_char BwcPlain_ok
  BwcPlain_char:
  StrCpy $R3 $R0 1 $R4
  StrCmp $R3 "/" BwcPlain_done 0
  StrCmp $R3 '"' BwcPlain_done 0
  StrCmp $R3 "." 0 BwcPlain_next
  IntOp $R5 $R4 + 1
  StrCpy $R5 $R0 1 $R5
  StrCmp $R5 "." BwcPlain_done 0
  BwcPlain_next:
  IntOp $R4 $R4 + 1
  Goto BwcPlain_scan
  BwcPlain_ok:
  StrCpy $R1 "1"
  BwcPlain_done:
!macroend

Function BwcPlainAbsPath
  !insertmacro BWC_PLAIN_ABS_BODY
FunctionEnd

Function un.BwcPlainAbsPath
  !insertmacro BWC_PLAIN_ABS_BODY
FunctionEnd

; $R1 = "1" when $R0 is inside $BwcMachineRoot (a folder below it, compared without regard to case). The root itself
; is not inside it. Uses $R2 to $R5.
!macro BWC_UNDER_ROOT_BODY
  StrCpy $R1 "0"
  StrLen $R2 $BwcMachineRoot
  StrCpy $R3 $R0 $R2
  System::Call 'kernel32::lstrcmpiW(t "$R3", t "$BwcMachineRoot") i .R4'
  StrCmp $R4 "0" 0 BwcUnder_done
  StrCpy $R3 $R0 1 $R2
  StrCmp $R3 "\" 0 BwcUnder_done
  IntOp $R2 $R2 + 1
  StrLen $R5 $R0
  IntCmp $R5 $R2 BwcUnder_done BwcUnder_done BwcUnder_yes
  BwcUnder_yes:
  StrCpy $R1 "1"
  BwcUnder_done:
!macroend

Function BwcUnderMachineRoot
  !insertmacro BWC_UNDER_ROOT_BODY
FunctionEnd

Function un.BwcUnderMachineRoot
  !insertmacro BWC_UNDER_ROOT_BODY
FunctionEnd

; The per-machine target is the recorded InstallLocation when it is a plain path inside $BwcMachineRoot, otherwise
; the default folder. Nothing else chooses it: not /D=, and not the current user's registry. The folder rules
; (BwcCheckInstDir) still apply after this.
Function BwcPickMachineTarget
  StrCpy $INSTDIR $BwcDefaultDir
  ReadRegStr $R0 SHCTX "$BwcUninstallKey" "InstallLocation"
  StrCmp $R0 "" BwcPick_done 0
  Call BwcPlainAbsPath
  StrCmp $R1 "1" 0 BwcPick_done
  Call BwcUnderMachineRoot
  StrCmp $R1 "1" 0 BwcPick_done
  StrCpy $INSTDIR $R0
  BwcPick_done:
FunctionEnd

; NSIS applies /D= to $INSTDIR before .onInit, and BwcCheckRawDir kept the raw value. A per-machine run never installs
; there (the updater still passes the install folder, so /D= is accepted). A value that names another folder is ignored
; and the section logs one note. Nothing in that folder is read, closed, or changed.
Function BwcNoteRawDir
  StrCpy $BwcHintNote ""
  StrCmp $BwcRawDir "" BwcHint_done 0
  StrCpy $R0 $BwcRawDir
  Call BwcPlainAbsPath
  StrCmp $R1 "1" BwcHint_plain 0
  StrCpy $BwcHintNote "Ignored /D=$BwcRawDir: it is not a plain folder path. The setup chooses the install folder."
  Goto BwcHint_done
  BwcHint_plain:
  StrCpy $R8 $INSTDIR
  StrCpy $INSTDIR $BwcRawDir
  Call BwcTrimInstDir
  StrCpy $R0 $INSTDIR
  StrCpy $INSTDIR $R8
  System::Call 'kernel32::lstrcmpiW(t "$R0", t "$INSTDIR") i .R1'
  StrCmp $R1 "0" BwcHint_done 0
  StrCpy $BwcHintNote "Ignored /D=$R0: the setup chooses the install folder."
  BwcHint_done:
FunctionEnd

; ---------------------------------------------------------------------------
; Version order for "refuse to install over a newer version". Versions are X.Y.Z or X.Y.Z-beta.N (what the build
; accepts). A prerelease is older than its release, and N orders the betas. Text that is not in this form is not valid.
; ---------------------------------------------------------------------------

; Reads decimal digits of $R0 starting at position $R6. $R1 = the value, $R2 = how many digits (0 when none, or more
; than 9). Moves $R6 past them. Uses $R3 to $R5. A single character that is not 0 to 9 reads as 0 in IntOp, so only
; "0" needs its own test.
Function BwcReadVerNum
  StrCpy $R1 0
  StrCpy $R2 0
  BwcNum_loop:
  StrCpy $R3 $R0 1 $R6
  StrCmp $R3 "" BwcNum_done 0
  StrCmp $R3 "0" BwcNum_digit 0
  IntOp $R5 $R3 + 0
  IntCmp $R5 0 BwcNum_done BwcNum_digit BwcNum_digit
  BwcNum_digit:
  IntOp $R5 $R3 + 0
  IntOp $R1 $R1 * 10
  IntOp $R1 $R1 + $R5
  IntOp $R2 $R2 + 1
  IntOp $R6 $R6 + 1
  Goto BwcNum_loop
  BwcNum_done:
  IntCmp $R2 9 BwcNum_end BwcNum_end 0
  StrCpy $R2 0
  BwcNum_end:
FunctionEnd

; Parses the version in $R0. Pushes, last pushed = first popped: valid ("1" or "0"), major, minor, patch, stable
; ("1" for a release, "0" for -beta.N), N. Clobbers $1 to $6 and $R1 to $R6.
Function BwcParseVersion
  StrCpy $1 0
  StrCpy $2 0
  StrCpy $3 0
  StrCpy $4 1
  StrCpy $5 0
  StrCpy $6 0
  StrCpy $R6 0
  Call BwcReadVerNum
  StrCmp $R2 "0" BwcPv_out 0
  StrCpy $1 $R1
  StrCpy $R3 $R0 1 $R6
  StrCmp $R3 "." 0 BwcPv_out
  IntOp $R6 $R6 + 1
  Call BwcReadVerNum
  StrCmp $R2 "0" BwcPv_out 0
  StrCpy $2 $R1
  StrCpy $R3 $R0 1 $R6
  StrCmp $R3 "." 0 BwcPv_out
  IntOp $R6 $R6 + 1
  Call BwcReadVerNum
  StrCmp $R2 "0" BwcPv_out 0
  StrCpy $3 $R1
  StrCpy $R3 $R0 1 $R6
  StrCmp $R3 "" BwcPv_valid 0
  StrCpy $R3 $R0 6 $R6
  StrCmp $R3 "-beta." 0 BwcPv_out
  IntOp $R6 $R6 + 6
  Call BwcReadVerNum
  StrCmp $R2 "0" BwcPv_out 0
  StrCpy $R3 $R0 1 $R6
  StrCmp $R3 "" 0 BwcPv_out
  StrCpy $4 0
  StrCpy $5 $R1
  BwcPv_valid:
  StrCpy $6 1
  BwcPv_out:
  Push $5
  Push $4
  Push $3
  Push $2
  Push $1
  Push $6
FunctionEnd

; $R9 = a version text (an installed DisplayVersion). $R1 = "1" when it is a valid version that is newer than
; ${BWC_VERSION}, otherwise "0". A text that is not a version is never newer, so a damaged value cannot block a repair.
Function BwcInstalledIsNewer
  StrCpy $R0 $R9
  Call BwcParseVersion
  StrCpy $R0 "${BWC_VERSION}"
  Call BwcParseVersion
  Pop $R7
  Pop $4
  Pop $3
  Pop $2
  Pop $1
  Pop $0
  Pop $R8
  Pop $9
  Pop $8
  Pop $7
  Pop $6
  Pop $5
  StrCpy $R1 "0"
  StrCmp $R8 "1" 0 BwcNewer_done
  StrCmp $R7 "1" 0 BwcNewer_done
  IntCmp $9 $4 BwcNewer_minor BwcNewer_done BwcNewer_yes
  BwcNewer_minor:
  IntCmp $8 $3 BwcNewer_patch BwcNewer_done BwcNewer_yes
  BwcNewer_patch:
  IntCmp $7 $2 BwcNewer_stable BwcNewer_done BwcNewer_yes
  BwcNewer_stable:
  IntCmp $6 $1 BwcNewer_beta BwcNewer_done BwcNewer_yes
  BwcNewer_beta:
  IntCmp $5 $0 BwcNewer_done BwcNewer_done BwcNewer_yes
  BwcNewer_yes:
  StrCpy $R1 "1"
  BwcNewer_done:
FunctionEnd

; Refuses, before any change, to install over a newer version. The same version is a repair. Reads the key of this run
; (HKLM in a per-machine run, the sandbox key in the per-user E2E flavor).
Function BwcRefuseNewer
  ReadRegStr $R9 SHCTX "$BwcUninstallKey" "DisplayVersion"
  StrCmp $R9 "" BwcRefuse_ok 0
  Call BwcInstalledIsNewer
  StrCmp $R1 "1" 0 BwcRefuse_ok
  !insertmacro BWC_DIR_REFUSE "A newer version ($R9) of ${BWC_PRODUCT} is installed, and this setup installs ${BWC_VERSION}. Nothing was changed."
  BwcRefuse_ok:
FunctionEnd

; ---------------------------------------------------------------------------
; <install folder>.upd is where the elevated updater puts the verified copy of the installer it runs, in a
; <32 hex> folder. A crashed update can leave such folders. This removes them: only direct subfolders named with 32 hex
; digits, only a plain folder that holds plain files, never through a link or junction (a reparse point or an
; unreadable attribute keeps the folder), never the folder this setup runs from ($EXEDIR). A folder that holds a
; subfolder stays, except one plain "tmp" folder of plain files (the installer's own temp, installer.md M50). The
; .upd folder itself must not be a link. Uses $0, $1, $9 and $R0 to $R9. ID keeps labels unique.
; ---------------------------------------------------------------------------

!macro BWC_PROTECTED_CLEAN_BODY ID
  IfFileExists "$INSTDIR${BWC_PROTECTED_SUFFIX}\*.*" 0 BwcUpd_${ID}_end
  System::Call 'kernel32::GetFileAttributesW(t "$INSTDIR${BWC_PROTECTED_SUFFIX}") i .R0'
  IntOp $R0 $R0 & 1040
  StrCmp $R0 "16" 0 BwcUpd_${ID}_end
  FindFirst $R1 $R2 "$INSTDIR${BWC_PROTECTED_SUFFIX}\*.*"
  BwcUpd_${ID}_next:
  StrCmp $R2 "" BwcUpd_${ID}_close 0
  StrCmp $R2 "." BwcUpd_${ID}_more 0
  StrCmp $R2 ".." BwcUpd_${ID}_more 0
  StrLen $R3 $R2
  StrCmp $R3 "32" 0 BwcUpd_${ID}_more
  !insertmacro BWC_CHARS_OK "upd_${ID}" "$R2" "${BWC_HEX}" $R9
  StrCmp $R9 "1" 0 BwcUpd_${ID}_more
  StrCpy $R5 "$INSTDIR${BWC_PROTECTED_SUFFIX}\$R2"
  System::Call 'kernel32::lstrcmpiW(t "$EXEDIR", t "$R5") i .R3'
  StrCmp $R3 "0" BwcUpd_${ID}_more 0
  System::Call 'kernel32::GetFileAttributesW(t "$R5") i .R3'
  IntOp $R4 $R3 & 1040
  StrCmp $R4 "16" 0 BwcUpd_${ID}_more
  StrCpy $R8 "1"
  FindFirst $R6 $R7 "$R5\*.*"
  BwcUpd_${ID}_inner:
  StrCmp $R7 "" BwcUpd_${ID}_innerdone 0
  StrCmp $R7 "." BwcUpd_${ID}_innernext 0
  StrCmp $R7 ".." BwcUpd_${ID}_innernext 0
  System::Call 'kernel32::GetFileAttributesW(t "$R5\$R7") i .R3'
  IntOp $R4 $R3 & 1040
  StrCmp $R4 "0" BwcUpd_${ID}_innerfile 0
  StrCmp $R4 "16" 0 BwcUpd_${ID}_keep
  StrCmp $R7 "tmp" BwcUpd_${ID}_tmp 0
  BwcUpd_${ID}_keep:
  StrCpy $R8 "0"
  Goto BwcUpd_${ID}_innernext
  ; The installer's own temp folder (update-elevation.md HT1): plain files only. A folder or a link inside it keeps it.
  BwcUpd_${ID}_tmp:
  StrCpy $9 "1"
  FindFirst $0 $1 "$R5\tmp\*.*"
  BwcUpd_${ID}_tmploop:
  StrCmp $1 "" BwcUpd_${ID}_tmpdone 0
  StrCmp $1 "." BwcUpd_${ID}_tmpnext 0
  StrCmp $1 ".." BwcUpd_${ID}_tmpnext 0
  System::Call 'kernel32::GetFileAttributesW(t "$R5\tmp\$1") i .R3'
  IntOp $R4 $R3 & 1040
  StrCmp $R4 "0" BwcUpd_${ID}_tmpfile 0
  StrCpy $9 "0"
  Goto BwcUpd_${ID}_tmpnext
  BwcUpd_${ID}_tmpfile:
  Delete "$R5\tmp\$1"
  BwcUpd_${ID}_tmpnext:
  FindNext $0 $1
  Goto BwcUpd_${ID}_tmploop
  BwcUpd_${ID}_tmpdone:
  FindClose $0
  StrCmp $9 "1" 0 BwcUpd_${ID}_tmpkept
  RMDir "$R5\tmp"
  BwcUpd_${ID}_tmpkept:
  IfFileExists "$R5\tmp" 0 BwcUpd_${ID}_innernext
  StrCpy $R8 "0"
  Goto BwcUpd_${ID}_innernext
  BwcUpd_${ID}_innerfile:
  Delete "$R5\$R7"
  BwcUpd_${ID}_innernext:
  FindNext $R6 $R7
  Goto BwcUpd_${ID}_inner
  BwcUpd_${ID}_innerdone:
  FindClose $R6
  StrCmp $R8 "1" 0 BwcUpd_${ID}_more
  RMDir "$R5"
  BwcUpd_${ID}_more:
  FindNext $R1 $R2
  Goto BwcUpd_${ID}_next
  BwcUpd_${ID}_close:
  FindClose $R1
  BwcUpd_${ID}_end:
!macroend

Function BwcClearStaleProtected
  !insertmacro BWC_PROTECTED_CLEAN_BODY "in"
FunctionEnd

Function un.BwcRemoveProtected
  !insertmacro BWC_PROTECTED_CLEAN_BODY "un"
FunctionEnd

; ---------------------------------------------------------------------------
; Uninstall: the imported policy templates (installer.md M62 to M65). The Local Group Policy Editor imports ADMX and ADML
; files into <ProgramData>\BetterWindowsConfig\PolicyDefinitions (ADMX in the folder, ADML in language folders below it).
; The uninstaller deletes only those two kinds of file, then removes the folders it emptied, and the data root last, each
; only with RMDir (no /r, so a folder with anything else in it stays). The policy backups live in <data root>\gpedit\backup
; and are never entered. A link on the path (the data root, the store folder, or any language folder as a junction or
; symbolic link) skips the whole step, and the check is made for every folder before the first delete. There is no recursive
; delete and no wildcard delete: each file is deleted by its own name after its attributes show a file.
; ---------------------------------------------------------------------------

; $R0 = a path. $R1 = "0" when it does not exist (or cannot be read), "1" for a plain folder, "2" for a file (including a
; file link), "3" for a folder that is a reparse point (junction or symbolic link). The test is the one that
; BWC_PROTECTED_CLEAN_BODY uses: the directory bit (16) and the reparse bit (1024) of GetFileAttributesW. Uses $R2, $R3.
Function un.BwcPathKind
  StrCpy $R1 "0"
  System::Call 'kernel32::GetFileAttributesW(t "$R0") i .R2'
  IntCmp $R2 -1 BwcKind_done BwcKind_known BwcKind_known
  BwcKind_known:
  IntOp $R3 $R2 & 1040
  StrCmp $R3 "16" BwcKind_folder 0
  StrCmp $R3 "1040" BwcKind_link 0
  StrCpy $R1 "2"
  Return
  BwcKind_folder:
  StrCpy $R1 "1"
  Return
  BwcKind_link:
  StrCpy $R1 "3"
  BwcKind_done:
FunctionEnd

; $R0 = a path. $R1 = "1" when its owner is BUILTIN\Administrators (S-1-5-32-544, well-known SID 26) or LocalSystem
; (S-1-5-18, well-known SID 22), else "0". An owner that cannot be read is "0". A standard user can create and own
; %ProgramData%\BetterWindowsConfig, and an owner can swap a folder for a junction between the link check and the deletes,
; so the elevated uninstaller deletes only below folders that a standard user does not own (installer.md M67). The E2E
; flavor alone also accepts the current user (the unelevated test makes its sandbox folders); ship never does. Uses only
; $R1 to $R9, so a caller's $0 to $5 stay.
Function un.BwcOwnerOk
  StrCpy $R1 "0"
  System::Call 'advapi32::GetNamedSecurityInfoW(t "$R0", i 1, i 1, *p .R2, p 0, p 0, p 0, *p .R3) i .R4'
  StrCmp $R4 "0" 0 BwcOwn_done
  StrCmp $R2 "0" BwcOwn_free 0
  System::Call 'advapi32::IsWellKnownSid(p $R2, i 26) i .R4'
  StrCmp $R4 "0" 0 BwcOwn_yes
  System::Call 'advapi32::IsWellKnownSid(p $R2, i 22) i .R4'
  StrCmp $R4 "0" 0 BwcOwn_yes
  !ifdef BWC_E2E
    ; TokenUser is information class 1. The buffer starts with the user's SID pointer.
    System::Call 'kernel32::GetCurrentProcess() p .R9'
    System::Call 'advapi32::OpenProcessToken(p $R9, i 8, *p .R5) i .R4'
    StrCmp $R4 "0" BwcOwn_free 0
    System::Alloc 512
    Pop $R6
    System::Call 'advapi32::GetTokenInformation(p $R5, i 1, p $R6, i 512, *i .R8) i .R4'
    System::Call 'kernel32::CloseHandle(p $R5)'
    StrCmp $R4 "0" BwcOwn_noUser 0
    System::Call '*$R6(p .R7)'
    System::Call 'advapi32::EqualSid(p $R2, p $R7) i .R4'
    System::Free $R6
    StrCmp $R4 "0" BwcOwn_free BwcOwn_yes
    BwcOwn_noUser:
    System::Free $R6
  !endif
  Goto BwcOwn_free
  BwcOwn_yes:
  StrCpy $R1 "1"
  BwcOwn_free:
  System::Call 'kernel32::LocalFree(p $R3)'
  BwcOwn_done:
FunctionEnd

; Deletes the imported templates. Never fails the uninstall: a file that stays is left. Uses $0 to $5 and $R0 to $R9.
Function un.BwcRemoveTemplates
  !ifdef BWC_E2E
    ; The E2E flavor never reads the real %ProgramData%. The test names a folder of its own that stands in for it.
    ReadEnvStr $R0 "BWC_E2E_INSTALLER_PROGRAMDATA"
    StrCmp $R0 "" 0 BwcTpl_haveRoot
    DetailPrint "The imported policy templates were not removed: BWC_E2E_INSTALLER_PROGRAMDATA is not set."
    Return
    BwcTpl_haveRoot:
  !else
    ; $APPDATA is the all-users Common AppData folder (%ProgramData%) under SetShellVarContext all, which a ship run has.
    StrCpy $R0 "$APPDATA"
  !endif
  Call un.BwcPlainAbsPath
  StrCmp $R1 "1" BwcTpl_plain 0
  DetailPrint "The imported policy templates were not removed: the ProgramData folder is not a plain absolute path."
  Return
  BwcTpl_plain:
  StrCpy $BwcDataRoot "$R0\BetterWindowsConfig"
  StrCpy $BwcStoreDir "$BwcDataRoot\PolicyDefinitions"

  ; Every folder on the path is checked before the first delete.
  StrCpy $R0 "$BwcDataRoot"
  Call un.BwcPathKind
  StrCmp $R1 "0" BwcTpl_end 0
  StrCmp $R1 "1" 0 BwcTpl_skipped
  Call un.BwcOwnerOk
  StrCmp $R1 "1" 0 BwcTpl_skipped
  StrCpy $R0 "$BwcStoreDir"
  Call un.BwcPathKind
  StrCmp $R1 "0" BwcTpl_root 0
  StrCmp $R1 "1" 0 BwcTpl_skipped
  Call un.BwcOwnerOk
  StrCmp $R1 "1" 0 BwcTpl_skipped
  FindFirst $0 $1 "$BwcStoreDir\*.*"
  BwcTpl_scan:
  StrCmp $1 "" BwcTpl_scanned 0
  StrCmp $1 "." BwcTpl_scanNext 0
  StrCmp $1 ".." BwcTpl_scanNext 0
  StrCpy $R0 "$BwcStoreDir\$1"
  Call un.BwcPathKind
  StrCmp $R1 "3" BwcTpl_skippedClose 0
  StrCmp $R1 "1" 0 BwcTpl_scanNext
  Call un.BwcOwnerOk
  StrCmp $R1 "1" BwcTpl_scanNext BwcTpl_skippedClose
  BwcTpl_scanNext:
  FindNext $0 $1
  Goto BwcTpl_scan
  BwcTpl_scanned:
  FindClose $0

  ; Delete the templates. Only a name that ends in .admx or .adml (compared here, not by the wildcard, which can also match
  ; a longer extension through a short name), and only an entry that is a file.
  DetailPrint "Removing the imported policy templates from $BwcStoreDir"
  FindFirst $0 $1 "$BwcStoreDir\*.*"
  BwcTpl_store:
  StrCmp $1 "" BwcTpl_storeDone 0
  StrCmp $1 "." BwcTpl_storeNext 0
  StrCmp $1 ".." BwcTpl_storeNext 0
  StrCpy $R0 "$BwcStoreDir\$1"
  Call un.BwcPathKind
  StrCmp $R1 "1" BwcTpl_lang 0
  StrCmp $R1 "2" 0 BwcTpl_storeNext
  StrCpy $5 $1 5 -5
  StrCmp $5 ".admx" 0 BwcTpl_storeNext
  Delete "$BwcStoreDir\$1"
  Goto BwcTpl_storeNext
  BwcTpl_lang:
  StrCpy $2 "$BwcStoreDir\$1"
  FindFirst $3 $4 "$2\*.*"
  BwcTpl_langLoop:
  StrCmp $4 "" BwcTpl_langDone 0
  StrCmp $4 "." BwcTpl_langNext 0
  StrCmp $4 ".." BwcTpl_langNext 0
  StrCpy $R0 "$2\$4"
  Call un.BwcPathKind
  StrCmp $R1 "2" 0 BwcTpl_langNext
  StrCpy $5 $4 5 -5
  StrCmp $5 ".adml" 0 BwcTpl_langNext
  Delete "$2\$4"
  BwcTpl_langNext:
  FindNext $3 $4
  Goto BwcTpl_langLoop
  BwcTpl_langDone:
  FindClose $3
  RMDir "$2"
  BwcTpl_storeNext:
  FindNext $0 $1
  Goto BwcTpl_store
  BwcTpl_storeDone:
  FindClose $0
  RMDir "$BwcStoreDir"
  BwcTpl_root:
  RMDir "$BwcDataRoot"
  Goto BwcTpl_end
  BwcTpl_skippedClose:
  FindClose $0
  BwcTpl_skipped:
  DetailPrint "The imported policy templates were not removed: $BwcDataRoot or a folder in it is a link, a file, unreadable, or not owned by Administrators or SYSTEM."
  BwcTpl_end:
FunctionEnd

; ---------------------------------------------------------------------------
; Environment clean-up (installer.md M48, M49). A setup or uninstaller that the user starts by hand passes its environment
; to the elevated BwcUpdate children it starts. This removes, from the process environment, every variable whose name
; starts with DOTNET_, COREHOST_, CORECLR_, or COMPlus_ (the same rule as ChildEnvironment in BwcUpdate), and
; __COMPAT_LAYER. It reads the whole block (GetEnvironmentStringsW), so no name has to be listed. NSIS compares names
; without regard to case, as Windows does. It runs before the first child starts. Uses $0 to $9. ID keeps labels unique.
; ---------------------------------------------------------------------------

!macro BWC_CLEAR_RUNTIME_ENV_BODY ID
  System::Call 'kernel32::GetEnvironmentStringsW() p .r1'
  StrCmp $1 "0" BwcEnv_${ID}_end 0
  StrCpy $2 $1
  BwcEnv_${ID}_next:
  System::Call 'kernel32::lstrlenW(p $2) i .r3'
  StrCmp $3 "0" BwcEnv_${ID}_free 0
  System::Call 'kernel32::lstrcpynW(t .r4, p $2, i 1000) i .r5'
  StrCpy $5 $4 7
  StrCmp $5 "DOTNET_" BwcEnv_${ID}_clear 0
  StrCpy $5 $4 9
  StrCmp $5 "COREHOST_" BwcEnv_${ID}_clear 0
  StrCpy $5 $4 8
  StrCmp $5 "CORECLR_" BwcEnv_${ID}_clear 0
  StrCmp $5 "COMPlus_" BwcEnv_${ID}_clear 0
  StrCpy $5 $4 15
  StrCmp $5 "__COMPAT_LAYER=" BwcEnv_${ID}_clear BwcEnv_${ID}_advance
  BwcEnv_${ID}_clear:
  StrCpy $7 0
  BwcEnv_${ID}_eq:
  StrCpy $8 $4 1 $7
  StrCmp $8 "" BwcEnv_${ID}_advance 0
  StrCmp $8 "=" BwcEnv_${ID}_named 0
  IntOp $7 $7 + 1
  Goto BwcEnv_${ID}_eq
  BwcEnv_${ID}_named:
  StrCpy $8 $4 $7
  System::Call 'kernel32::SetEnvironmentVariableW(t "$8", p 0) i .r9'
  BwcEnv_${ID}_advance:
  IntOp $3 $3 + 1
  IntOp $3 $3 * 2
  IntOp $2 $2 + $3
  Goto BwcEnv_${ID}_next
  BwcEnv_${ID}_free:
  System::Call 'kernel32::FreeEnvironmentStringsW(p $1) i .r9'
  BwcEnv_${ID}_end:
!macroend

Function BwcClearRuntimeEnvironment
  !insertmacro BWC_CLEAR_RUNTIME_ENV_BODY "in"
FunctionEnd

Function un.BwcClearRuntimeEnvironment
  !insertmacro BWC_CLEAR_RUNTIME_ENV_BODY "un"
FunctionEnd

; Windows finds %ProgramData% and the all-users Start menu through the variables SystemDrive and ProgramData. A user can
; set them in HKCU\Environment, and an elevated process of that user then starts with them (installer.md M82). $WINDIR does
; not follow the environment, so the drive comes from it. The order matters: $APPDATA (all users) needs the right drive, and
; $SMPROGRAMS needs the right ProgramData. Per-machine runs only, after BwcApplyContext and before any use of these two
; folders. The children inherit the values. Uses $0.
!macro BWC_SYSTEM_FOLDERS_BODY
  StrCpy $0 $WINDIR 2
  System::Call 'kernel32::SetEnvironmentVariableW(t "SystemDrive", t r0)'
  StrCpy $0 $APPDATA
  System::Call 'kernel32::SetEnvironmentVariableW(t "ProgramData", t r0)'
  System::Call 'kernel32::SetEnvironmentVariableW(t "ALLUSERSPROFILE", t r0)'
!macroend

Function BwcSetSystemFolders
  !insertmacro BWC_SYSTEM_FOLDERS_BODY
FunctionEnd

Function un.BwcSetSystemFolders
  !insertmacro BWC_SYSTEM_FOLDERS_BODY
FunctionEnd

; ---------------------------------------------------------------------------
; The uninstaller of a per-machine install trusts nothing the command line says (installer.md M47). NSIS sets $INSTDIR from
; _?=<dir>, and a hand-run `Uninstall.exe _?=<a folder the user can write>` would otherwise run BwcUpdate.exe from there
; elevated and delete the payload names there. Runs in un.onInit after the elevated-token check, so it needs
; $BwcUninstallKey and the registry view (un.BwcApplyContext). $INSTDIR must be a plain absolute path inside the machine
; root and equal to the HKLM InstallLocation of this run's key. Nothing is changed before this passes.
; ---------------------------------------------------------------------------

Function un.BwcCheckInstallLocation
  !ifdef BWC_E2E
    StrCpy $BwcMachineRoot "$PROGRAMFILES64\${BWC_E2E_FOLDER}"
  !else
    StrCpy $BwcMachineRoot "$PROGRAMFILES64"
  !endif
  Call un.BwcTrimInstDir
  StrCpy $R0 $INSTDIR
  Call un.BwcPlainAbsPath
  StrCmp $R1 "1" 0 BwcUnLoc_refuse
  StrCpy $R0 $INSTDIR
  Call un.BwcUnderMachineRoot
  StrCmp $R1 "1" 0 BwcUnLoc_refuse
  ReadRegStr $R2 SHCTX "$BwcUninstallKey" "InstallLocation"
  StrCmp $R2 "" BwcUnLoc_refuse 0
  StrCpy $R3 $R2 1 -1
  StrCmp $R3 "\" 0 +2
  StrCpy $R2 $R2 -1
  System::Call 'kernel32::lstrcmpiW(t "$R2", t "$INSTDIR") i .R4'
  StrCmp $R4 "0" BwcUnLoc_ok 0
  BwcUnLoc_refuse:
  !insertmacro BWC_DIR_REFUSE "This uninstaller was not started from the folder that the uninstall entry names, so it stops. Use Apps and Features, or the uninstall entry of ${BWC_PRODUCT}. Nothing was changed."
  BwcUnLoc_ok:
FunctionEnd

; ---------------------------------------------------------------------------
; A reinstall before the restart that follows an uninstall (installer.md M51). The in-place uninstaller queued
; "Delete /REBOOTOK <install dir>\Uninstall.exe", and a new Uninstall.exe written now would be deleted at the restart.
; PendingFileRenameOperations is a REG_MULTI_SZ of pairs (source, destination), and a delete has an empty destination. The
; value is read whole with the System plugin (ReadRegStr returns only its first string). The observed *1 source prefix is
; removed before comparing. Only a valid deletion pair that names this install's Uninstall.exe aborts with "restart first".
; An unreadable or malformed value is not a refusal. Uses $R0 to $R9 and BwcPendingKeyHandle.
; ---------------------------------------------------------------------------

Function BwcRefusePendingUninstall
  StrCpy $R3 "\??\$INSTDIR\${BWC_UNINSTALLER}"
  StrCpy $BwcPendingKeyHandle ""
  System::Call 'advapi32::RegOpenKeyExW(p 0x80000002, t "SYSTEM\CurrentControlSet\Control\Session Manager", i 0, i 0x20119, *p .R1) i .R2'
  StrCmp $R2 "0" 0 BwcPend_end
  StrCpy $BwcPendingKeyHandle $R1
  System::Alloc 4
  Pop $R6
  StrCmp $R6 "0" BwcPend_end 0
  System::Call '*$R6(i 0)'
  System::Call 'advapi32::RegQueryValueExW(p $BwcPendingKeyHandle, t "PendingFileRenameOperations", p 0, *i .R9, p 0, p $R6) i .R2'
  StrCmp $R2 "0" 0 BwcPend_freeCell
  StrCmp $R9 "7" BwcPend_typeOk 0
  Goto BwcPend_freeCell
  BwcPend_typeOk:
  System::Call '*$R6(i .R4)'
  IntCmp $R4 4194304 BwcPend_initialSizeOk BwcPend_initialSizeOk BwcPend_freeCell
  BwcPend_initialSizeOk:
  IntOp $R9 $R4 / 2
  IntOp $R9 $R9 * 2
  StrCmp $R9 $R4 BwcPend_initialSizeEven 0
  Goto BwcPend_freeCell
  BwcPend_initialSizeEven:
  IntOp $R5 $R4 + 4
  System::Alloc $R5
  Pop $R5
  StrCmp $R5 "0" BwcPend_freeCell 0
  System::Call 'advapi32::RegQueryValueExW(p $BwcPendingKeyHandle, t "PendingFileRenameOperations", p 0, *i .R9, p $R5, p $R6) i .R2'
  StrCmp $R2 "0" 0 BwcPend_freeData
  StrCmp $R9 "7" BwcPend_typeRead 0
  Goto BwcPend_freeData
  BwcPend_typeRead:
  System::Call '*$R6(i .R4)'
  IntCmp $R4 4 BwcPend_minSizeOk BwcPend_freeData BwcPend_minSizeOk
  BwcPend_minSizeOk:
  IntCmp $R4 4194304 BwcPend_dataSizeOk BwcPend_dataSizeOk BwcPend_freeData
  BwcPend_dataSizeOk:
  IntOp $R9 $R4 / 2
  IntOp $R9 $R9 * 2
  StrCmp $R9 $R4 BwcPend_dataSizeEven 0
  Goto BwcPend_freeData
  BwcPend_dataSizeEven:
  IntOp $R8 $R5 + $R4
  IntOp $R0 $R8 - 4
  System::Call '*$R0(i .R9)'
  StrCmp $R9 "0" BwcPend_terminatorOk 0
  Goto BwcPend_freeData
  BwcPend_terminatorOk:
  ; Add two zero WCHARs in the extra allocation so malformed data cannot make lstrlenW read out of bounds.
  IntOp $R0 $R5 + $R4
  System::Call '*$R0(i 0)'
  StrCpy $R7 $R5
  BwcPend_nextPair:
  IntCmpU $R7 $R8 BwcPend_freeData BwcPend_source BwcPend_freeData
  BwcPend_source:
  System::Call 'kernel32::lstrlenW(p $R7) i .R9'
  StrCmp $R9 "0" BwcPend_freeData 0
  IntOp $R0 $R9 + 1
  IntOp $R0 $R0 * 2
  IntOp $R0 $R7 + $R0
  IntCmpU $R0 $R8 BwcPend_sourceTerminated BwcPend_sourceTerminated BwcPend_freeData
  BwcPend_sourceTerminated:
  System::Call 'kernel32::lstrcpynW(t .R0, p $R7, i 1000) i .R2'
  StrCpy $R1 $R0 2
  StrCmp $R1 "*1" BwcPend_stripPrefix 0
  Goto BwcPend_compareSource
  BwcPend_stripPrefix:
  StrCpy $R0 $R0 "" 2
  BwcPend_compareSource:
  System::Call 'kernel32::lstrcmpiW(t "$R0", t "$R3") i .R2'
  IntOp $R0 $R9 + 1
  IntOp $R0 $R0 * 2
  IntOp $R7 $R7 + $R0
  IntCmpU $R7 $R8 BwcPend_freeData BwcPend_destination BwcPend_freeData
  BwcPend_destination:
  System::Call 'kernel32::lstrlenW(p $R7) i .R9'
  IntOp $R0 $R9 + 1
  IntOp $R0 $R0 * 2
  IntOp $R0 $R7 + $R0
  IntCmpU $R0 $R8 BwcPend_destinationTerminated BwcPend_destinationTerminated BwcPend_freeData
  BwcPend_destinationTerminated:
  StrCmp $R2 "0" BwcPend_checkDeletion 0
  Goto BwcPend_advanceDestination
  BwcPend_checkDeletion:
  StrCmp $R9 "0" BwcPend_found 0
  BwcPend_advanceDestination:
  IntOp $R0 $R9 + 1
  IntOp $R0 $R0 * 2
  IntOp $R7 $R7 + $R0
  Goto BwcPend_nextPair
  BwcPend_found:
  System::Free $R5
  System::Free $R6
  System::Call 'advapi32::RegCloseKey(p $BwcPendingKeyHandle) i .R2'
  StrCpy $BwcPendingKeyHandle ""
  !insertmacro BWC_DIR_REFUSE "Windows has to restart first: an earlier uninstall of ${BWC_PRODUCT} left $INSTDIR\${BWC_UNINSTALLER} to be removed at the next restart, and a new install would lose it. Restart Windows, then run the installer again. Nothing was changed."
  BwcPend_freeData:
  System::Free $R5
  BwcPend_freeCell:
  System::Free $R6
  BwcPend_end:
  StrCmp $BwcPendingKeyHandle "" BwcPend_done 0
  System::Call 'advapi32::RegCloseKey(p $BwcPendingKeyHandle) i .R2'
  StrCpy $BwcPendingKeyHandle ""
  BwcPend_done:
FunctionEnd

; ---------------------------------------------------------------------------
; Per-target setup ownership. The case-folded absolute target path is SHA-256 hashed into a global mutex name. Setup,
; updater-launched setup, and uninstall all acquire the same mutex before staging or changing files, keys, or shortcuts.
; ---------------------------------------------------------------------------

!macro BWC_ACQUIRE_TARGET_LOCK_BODY ID
  StrCpy $BwcTargetLockHandle ""
  StrCpy $BwcCryptoProvider ""
  StrCpy $BwcCryptoHash ""
  StrCpy $BwcHashLength ""
  StrCpy $BwcHashBytes ""
  StrCpy $BwcLockReady "0"
  GetFullPathName $R0 "$INSTDIR"
  System::Call 'kernel32::LCMapStringW(i 127, i 0x100, t "$R0", i -1, t .R1, i 1024) i .R2'
  StrCmp $R2 "0" BwcLock_${ID}_cleanup 0
  StrLen $R3 $R1
  IntOp $R3 $R3 * 2
  System::Call 'advapi32::CryptAcquireContextW(*p .R4, p 0, p 0, i 24, i 0xF0000000) i .R5'
  StrCmp $R5 "0" BwcLock_${ID}_cleanup 0
  StrCpy $BwcCryptoProvider $R4
  System::Call 'advapi32::CryptCreateHash(p $BwcCryptoProvider, i 0x800c, p 0, i 0, *p .R4) i .R5'
  StrCmp $R5 "0" BwcLock_${ID}_cleanup 0
  StrCpy $BwcCryptoHash $R4
  System::Call 'advapi32::CryptHashData(p $BwcCryptoHash, t "$R1", i $R3, i 0) i .R5'
  StrCmp $R5 "0" BwcLock_${ID}_cleanup 0
  System::Alloc 4
  Pop $BwcHashLength
  StrCmp $BwcHashLength "0" BwcLock_${ID}_cleanup 0
  System::Call '*$BwcHashLength(i 32)'
  System::Alloc 32
  Pop $BwcHashBytes
  StrCmp $BwcHashBytes "0" BwcLock_${ID}_cleanup 0
  System::Call 'advapi32::CryptGetHashParam(p $BwcCryptoHash, i 2, p $BwcHashBytes, p $BwcHashLength, i 0) i .R5'
  StrCmp $R5 "0" BwcLock_${ID}_cleanup 0
  StrCpy $BwcTargetMutexName "Global\BWC-Target-"
  StrCpy $R6 $BwcHashBytes
  StrCpy $R9 0
  BwcLock_${ID}_hashLoop:
  IntCmp $R9 32 BwcLock_${ID}_hashDone BwcLock_${ID}_hashByte BwcLock_${ID}_hashDone
  BwcLock_${ID}_hashByte:
  System::Call '*$R6(&i1 .R0)'
  IntOp $R8 $R0 / 16
  IntOp $R7 $R8 * 16
  IntOp $R7 $R0 - $R7
  StrCpy $R1 ${BWC_HEX} 1 $R8
  StrCpy $R2 ${BWC_HEX} 1 $R7
  StrCpy $BwcTargetMutexName "$BwcTargetMutexName$R1$R2"
  IntOp $R6 $R6 + 1
  IntOp $R9 $R9 + 1
  Goto BwcLock_${ID}_hashLoop
  BwcLock_${ID}_hashDone:
  StrCpy $BwcLockReady "1"
  BwcLock_${ID}_cleanup:
  StrCmp $BwcHashBytes "" BwcLock_${ID}_skipHashBytes 0
  StrCmp $BwcHashBytes "0" BwcLock_${ID}_skipHashBytes 0
  System::Free $BwcHashBytes
  BwcLock_${ID}_skipHashBytes:
  StrCmp $BwcHashLength "" BwcLock_${ID}_skipHashLength 0
  StrCmp $BwcHashLength "0" BwcLock_${ID}_skipHashLength 0
  System::Free $BwcHashLength
  BwcLock_${ID}_skipHashLength:
  StrCmp $BwcCryptoHash "" BwcLock_${ID}_skipHash 0
  System::Call 'advapi32::CryptDestroyHash(p $BwcCryptoHash) i .R5'
  BwcLock_${ID}_skipHash:
  StrCmp $BwcCryptoProvider "" BwcLock_${ID}_skipProvider 0
  System::Call 'advapi32::CryptReleaseContext(p $BwcCryptoProvider, i 0) i .R5'
  BwcLock_${ID}_skipProvider:
  StrCmp $BwcLockReady "1" BwcLock_${ID}_createMutex 0
  !insertmacro BWC_DIR_REFUSE "Windows could not create a setup lock for $INSTDIR. Nothing was changed."
  BwcLock_${ID}_createMutex:
  !ifdef BWC_E2E
    ReadEnvStr $R0 "BWC_E2E_INSTALLER_LOCK_WAITING"
    StrCmp $R0 "" BwcLock_${ID}_create 0
    ClearErrors
    FileOpen $R1 "$R0" w
    IfErrors BwcLock_${ID}_create 0
    FileWrite $R1 "waiting$\r$\n"
    FileClose $R1
    BwcLock_${ID}_create:
  !endif
  ; No initial ownership: the wait below is the only acquisition, and one ReleaseMutex frees it.
  System::Call 'kernel32::CreateMutexW(p 0, i 0, t "$BwcTargetMutexName") p .R0'
  StrCmp $R0 "0" BwcLock_${ID}_refused 0
  StrCpy $BwcTargetLockHandle $R0
  System::Call 'kernel32::WaitForSingleObject(p $BwcTargetLockHandle, i -1) i .R2'
  StrCmp $R2 "0" BwcLock_${ID}_acquired 0
  StrCmp $R2 "128" BwcLock_${ID}_acquired 0
  System::Call 'kernel32::CloseHandle(p $BwcTargetLockHandle) i .R2'
  StrCpy $BwcTargetLockHandle ""
  BwcLock_${ID}_refused:
  !insertmacro BWC_DIR_REFUSE "Another setup or uninstall could not be excluded for $INSTDIR. Nothing was changed."
  BwcLock_${ID}_acquired:
!macroend

Function BwcAcquireTargetLock
  !insertmacro BWC_ACQUIRE_TARGET_LOCK_BODY "in"
FunctionEnd

Function un.BwcAcquireTargetLock
  !insertmacro BWC_ACQUIRE_TARGET_LOCK_BODY "un"
FunctionEnd

Function BwcReleaseTargetLock
  StrCmp $BwcTargetLockHandle "" BwcLockRelease_done 0
  System::Call 'kernel32::ReleaseMutex(p $BwcTargetLockHandle) i .R0'
  System::Call 'kernel32::CloseHandle(p $BwcTargetLockHandle) i .R0'
  StrCpy $BwcTargetLockHandle ""
  BwcLockRelease_done:
FunctionEnd

Function un.BwcReleaseTargetLock
  StrCmp $BwcTargetLockHandle "" BwcLockReleaseUn_done 0
  System::Call 'kernel32::ReleaseMutex(p $BwcTargetLockHandle) i .R0'
  System::Call 'kernel32::CloseHandle(p $BwcTargetLockHandle) i .R0'
  StrCpy $BwcTargetLockHandle ""
  BwcLockReleaseUn_done:
FunctionEnd

; Controlled E2E gate after ownership is acquired and before any folder or registry write. Release builds contain no gate.
Function BwcTestWaitAfterTargetLock
  !ifdef BWC_E2E
    ReadEnvStr $R0 "BWC_E2E_INSTALLER_LOCK_ENTERED"
    StrCmp $R0 "" BwcTestLock_done 0
    ClearErrors
    FileOpen $R1 "$R0" w
    IfErrors BwcTestLock_done 0
    FileWrite $R1 "held$\r$\n"
    FileClose $R1
    ReadEnvStr $R0 "BWC_E2E_INSTALLER_LOCK_WAITING"
    StrCmp $R0 "" BwcTestLock_testGate 0
    Goto BwcTestLock_done
    BwcTestLock_testGate:
    StrCpy $R0 "Local\BWC-E2E-Installer-Gate-$BwcRunId"
    System::Call 'kernel32::OpenMutexW(i 0x00100000, i 0, t "$R0") p .R1'
    StrCmp $R1 "0" BwcTestLock_gateMissing 0
    System::Call 'kernel32::WaitForSingleObject(p $R1, i -1) i .R2'
    StrCmp $R2 "0" BwcTestLock_releaseGate 0
    StrCmp $R2 "128" BwcTestLock_releaseGate 0
    System::Call 'kernel32::CloseHandle(p $R1) i .R3'
    !insertmacro BWC_DIR_REFUSE "The E2E setup test gate failed for $INSTDIR. Nothing was changed."
    BwcTestLock_releaseGate:
    System::Call 'kernel32::ReleaseMutex(p $R1) i .R3'
    System::Call 'kernel32::CloseHandle(p $R1) i .R3'
    Goto BwcTestLock_done
    BwcTestLock_gateMissing:
    !insertmacro BWC_DIR_REFUSE "The E2E setup test gate was not created for $INSTDIR. Nothing was changed."
    BwcTestLock_done:
  !endif
FunctionEnd

; ---------------------------------------------------------------------------
; Snapshot the existing uninstall key and product shortcuts before setup replaces them. The .old folder survives until
; the upgrade either succeeds or rolls back, so the complete old shell state can be restored after a late write failure.
; ---------------------------------------------------------------------------

; Copies one shortcut to the saved state when it exists. For BwcSaveShellState only: a failure jumps to its label.
!macro BWC_SAVE_SHORTCUT KEY NAME
  IfFileExists "$BwcShortcutDir\${NAME}" 0 BwcSaveShell_${KEY}Saved
  ClearErrors
  CopyFiles /SILENT "$BwcShortcutDir\${NAME}" "$INSTDIR${BWC_BACKUP_SUFFIX}\${BWC_ROLLBACK_STATE}\shortcuts"
  IfErrors BwcSaveShell_failed 0
  BwcSaveShell_${KEY}Saved:
!macroend

Function BwcSaveShellState
  StrCpy $BwcShellStateFailed "0"
  StrCpy $BwcShellRestoreFailed "0"
  StrCpy $BwcShellShortcutWritesStarted "0"
  StrCpy $BwcRegistrationExisted "0"
  StrCmp $BwcMachine "1" BwcSaveShell_machine 0
  StrCpy $BwcRegistrationRootName "HKCU"
  System::Call 'advapi32::RegOpenKeyExW(p 0x80000001, t "$BwcUninstallKey", i 0, i 0x101, *p .R1) i .R2'
  Goto BwcSaveShell_keyOpened
  BwcSaveShell_machine:
  StrCpy $BwcRegistrationRootName "HKLM"
  System::Call 'advapi32::RegOpenKeyExW(p 0x80000002, t "$BwcUninstallKey", i 0, i 0x101, *p .R1) i .R2'
  BwcSaveShell_keyOpened:
  StrCmp $R2 "2" BwcSaveShell_keyMissing 0
  StrCmp $R2 "0" BwcSaveShell_keyPresent 0
  Goto BwcSaveShell_failed
  BwcSaveShell_keyPresent:
  System::Call 'advapi32::RegCloseKey(p $R1) i .R3'
  StrCpy $BwcRegistrationExisted "1"
  CreateDirectory "$INSTDIR${BWC_BACKUP_SUFFIX}\${BWC_ROLLBACK_STATE}"
  IfErrors BwcSaveShell_failed 0
  ClearErrors
  ; nsExec runs reg.exe without a console window. Only the result "0" is success.
  nsExec::Exec '"$WINDIR\System32\reg.exe" export "$BwcRegistrationRootName\$BwcUninstallKey" "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\registration.reg" /y /reg:64'
  Pop $R0
  StrCmp $R0 "0" BwcSaveShell_shortcuts 0
  Goto BwcSaveShell_failed
  BwcSaveShell_keyMissing:
  CreateDirectory "$INSTDIR${BWC_BACKUP_SUFFIX}\${BWC_ROLLBACK_STATE}"
  IfErrors BwcSaveShell_failed 0
  BwcSaveShell_shortcuts:
  CreateDirectory "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts"
  IfErrors BwcSaveShell_failed 0
  !insertmacro BWC_SAVE_SHORTCUT "hub" "${BWC_HUB_SHORTCUT}"
  !insertmacro BWC_SAVE_SHORTCUT "regedit" "${BWC_REGEDIT_SHORTCUT}"
  !insertmacro BWC_SAVE_SHORTCUT "gpedit" "${BWC_GPEDIT_SHORTCUT}"
  !insertmacro BWC_SAVE_SHORTCUT "services" "${BWC_SERVICES_SHORTCUT}"
  !insertmacro BWC_SAVE_SHORTCUT "secpol" "${BWC_SECPOL_SHORTCUT}"
  !insertmacro BWC_SAVE_SHORTCUT "taskschd" "${BWC_TASKSCHD_SHORTCUT}"
  Return
  BwcSaveShell_failed:
  StrCpy $BwcShellStateFailed "1"
FunctionEnd

Function BwcRestoreShellState
  StrCpy $BwcShellRestoreFailed "0"
  ClearErrors
  DeleteRegKey SHCTX "$BwcUninstallKey"
  IfErrors BwcRestoreShell_verifyDelete 0
  Goto BwcRestoreShell_registryDeleted
  BwcRestoreShell_verifyDelete:
  StrCmp $BwcMachine "1" BwcRestoreShell_verifyMachineRoot 0
  System::Call 'advapi32::RegOpenKeyExW(p 0x80000001, t "$BwcUninstallKey", i 0, i 0x101, *p .R1) i .R2'
  Goto BwcRestoreShell_verifyKey
  BwcRestoreShell_verifyMachineRoot:
  System::Call 'advapi32::RegOpenKeyExW(p 0x80000002, t "$BwcUninstallKey", i 0, i 0x101, *p .R1) i .R2'
  BwcRestoreShell_verifyKey:
  StrCmp $R2 "2" BwcRestoreShell_registryDeleted 0
  StrCmp $R2 "0" BwcRestoreShell_keyStillPresent 0
  Goto BwcRestoreShell_regFailed
  BwcRestoreShell_keyStillPresent:
  System::Call 'advapi32::RegCloseKey(p $R1) i .R3'
  Goto BwcRestoreShell_regFailed
  BwcRestoreShell_registryDeleted:
  StrCmp $BwcRegistrationExisted "1" BwcRestoreShell_import 0
  Goto BwcRestoreShell_shortcuts
  BwcRestoreShell_import:
  ClearErrors
  ; nsExec runs reg.exe without a console window. Only the result "0" is success.
  nsExec::Exec '"$WINDIR\System32\reg.exe" import "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\registration.reg" /reg:64'
  Pop $R0
  StrCmp $R0 "0" BwcRestoreShell_shortcuts 0
  BwcRestoreShell_regFailed:
  StrCpy $BwcShellRestoreFailed "1"
  BwcRestoreShell_shortcuts:
  CreateDirectory "$BwcShortcutDir"
  IfErrors BwcRestoreShell_shortcutDirFailed 0
  Goto BwcRestoreShell_hubCheck
  BwcRestoreShell_shortcutDirFailed:
  ; If this run has not started shortcut writes and there were no saved shortcuts, there is no shell state to restore.
  ; A blocked destination folder on a first install must not strand the payload rollback and its empty backup folder.
  StrCmp $BwcShellShortcutWritesStarted "1" BwcRestoreShell_shortcutDirFailedNeeded 0
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_HUB_SHORTCUT}" BwcRestoreShell_shortcutDirFailedNeeded 0
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_REGEDIT_SHORTCUT}" BwcRestoreShell_shortcutDirFailedNeeded 0
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_GPEDIT_SHORTCUT}" BwcRestoreShell_shortcutDirFailedNeeded 0
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_SERVICES_SHORTCUT}" BwcRestoreShell_shortcutDirFailedNeeded 0
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_SECPOL_SHORTCUT}" BwcRestoreShell_shortcutDirFailedNeeded 0
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_TASKSCHD_SHORTCUT}" BwcRestoreShell_shortcutDirFailedNeeded 0
  Goto BwcRestoreShell_done
  BwcRestoreShell_shortcutDirFailedNeeded:
  StrCpy $BwcShellRestoreFailed "1"
  Goto BwcRestoreShell_done
  BwcRestoreShell_hubCheck:
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_HUB_SHORTCUT}" BwcRestoreShell_hubCopy 0
  ClearErrors
  Delete "$BwcShortcutDir\${BWC_HUB_SHORTCUT}"
  IfFileExists "$BwcShortcutDir\${BWC_HUB_SHORTCUT}" BwcRestoreShell_hubDeleteFailed 0
  Goto BwcRestoreShell_regeditCheck
  BwcRestoreShell_hubDeleteFailed:
  StrCpy $BwcShellRestoreFailed "1"
  DetailPrint "The ${BWC_HUB_SHORTCUT} shortcut remains after rollback tried to delete it; retaining the backup."
  Goto BwcRestoreShell_regeditCheck
  BwcRestoreShell_hubCopy:
  ClearErrors
  CopyFiles /SILENT "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_HUB_SHORTCUT}" "$BwcShortcutDir"
  IfErrors BwcRestoreShell_hubFailed 0
  Goto BwcRestoreShell_regeditCheck
  BwcRestoreShell_hubFailed:
  StrCpy $BwcShellRestoreFailed "1"
  BwcRestoreShell_regeditCheck:
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_REGEDIT_SHORTCUT}" BwcRestoreShell_regeditCopy 0
  ClearErrors
  Delete "$BwcShortcutDir\${BWC_REGEDIT_SHORTCUT}"
  IfFileExists "$BwcShortcutDir\${BWC_REGEDIT_SHORTCUT}" BwcRestoreShell_regeditDeleteFailed 0
  Goto BwcRestoreShell_gpeditCheck
  BwcRestoreShell_regeditDeleteFailed:
  StrCpy $BwcShellRestoreFailed "1"
  DetailPrint "The ${BWC_REGEDIT_SHORTCUT} shortcut remains after rollback tried to delete it; retaining the backup."
  Goto BwcRestoreShell_gpeditCheck
  BwcRestoreShell_regeditCopy:
  ClearErrors
  CopyFiles /SILENT "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_REGEDIT_SHORTCUT}" "$BwcShortcutDir"
  IfErrors BwcRestoreShell_regeditFailed 0
  Goto BwcRestoreShell_gpeditCheck
  BwcRestoreShell_regeditFailed:
  StrCpy $BwcShellRestoreFailed "1"
  BwcRestoreShell_gpeditCheck:
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_GPEDIT_SHORTCUT}" BwcRestoreShell_gpeditCopy 0
  ClearErrors
  Delete "$BwcShortcutDir\${BWC_GPEDIT_SHORTCUT}"
  IfFileExists "$BwcShortcutDir\${BWC_GPEDIT_SHORTCUT}" BwcRestoreShell_gpeditDeleteFailed 0
  Goto BwcRestoreShell_servicesCheck
  BwcRestoreShell_gpeditDeleteFailed:
  StrCpy $BwcShellRestoreFailed "1"
  DetailPrint "The ${BWC_GPEDIT_SHORTCUT} shortcut remains after rollback tried to delete it; retaining the backup."
  Goto BwcRestoreShell_servicesCheck
  BwcRestoreShell_gpeditCopy:
  ClearErrors
  CopyFiles /SILENT "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_GPEDIT_SHORTCUT}" "$BwcShortcutDir"
  IfErrors BwcRestoreShell_gpeditFailed 0
  Goto BwcRestoreShell_servicesCheck
  BwcRestoreShell_gpeditFailed:
  StrCpy $BwcShellRestoreFailed "1"
  BwcRestoreShell_servicesCheck:
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_SERVICES_SHORTCUT}" BwcRestoreShell_servicesCopy 0
  ClearErrors
  Delete "$BwcShortcutDir\${BWC_SERVICES_SHORTCUT}"
  IfFileExists "$BwcShortcutDir\${BWC_SERVICES_SHORTCUT}" BwcRestoreShell_servicesDeleteFailed 0
  Goto BwcRestoreShell_secpolCheck
  BwcRestoreShell_servicesDeleteFailed:
  StrCpy $BwcShellRestoreFailed "1"
  DetailPrint "The ${BWC_SERVICES_SHORTCUT} shortcut remains after rollback tried to delete it; retaining the backup."
  Goto BwcRestoreShell_secpolCheck
  BwcRestoreShell_servicesCopy:
  ClearErrors
  CopyFiles /SILENT "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_SERVICES_SHORTCUT}" "$BwcShortcutDir"
  IfErrors BwcRestoreShell_servicesFailed 0
  Goto BwcRestoreShell_secpolCheck
  BwcRestoreShell_servicesFailed:
  StrCpy $BwcShellRestoreFailed "1"
  BwcRestoreShell_secpolCheck:
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_SECPOL_SHORTCUT}" BwcRestoreShell_secpolCopy 0
  ClearErrors
  Delete "$BwcShortcutDir\${BWC_SECPOL_SHORTCUT}"
  IfFileExists "$BwcShortcutDir\${BWC_SECPOL_SHORTCUT}" BwcRestoreShell_secpolDeleteFailed 0
  Goto BwcRestoreShell_taskschdCheck
  BwcRestoreShell_secpolDeleteFailed:
  StrCpy $BwcShellRestoreFailed "1"
  DetailPrint "The ${BWC_SECPOL_SHORTCUT} shortcut remains after rollback tried to delete it; retaining the backup."
  Goto BwcRestoreShell_taskschdCheck
  BwcRestoreShell_secpolCopy:
  ClearErrors
  CopyFiles /SILENT "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_SECPOL_SHORTCUT}" "$BwcShortcutDir"
  IfErrors BwcRestoreShell_secpolFailed 0
  Goto BwcRestoreShell_taskschdCheck
  BwcRestoreShell_secpolFailed:
  StrCpy $BwcShellRestoreFailed "1"
  BwcRestoreShell_taskschdCheck:
  IfFileExists "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_TASKSCHD_SHORTCUT}" BwcRestoreShell_taskschdCopy 0
  ClearErrors
  Delete "$BwcShortcutDir\${BWC_TASKSCHD_SHORTCUT}"
  IfFileExists "$BwcShortcutDir\${BWC_TASKSCHD_SHORTCUT}" BwcRestoreShell_taskschdDeleteFailed 0
  Goto BwcRestoreShell_done
  BwcRestoreShell_taskschdDeleteFailed:
  StrCpy $BwcShellRestoreFailed "1"
  DetailPrint "The ${BWC_TASKSCHD_SHORTCUT} shortcut remains after rollback tried to delete it; retaining the backup."
  Goto BwcRestoreShell_done
  BwcRestoreShell_taskschdCopy:
  ClearErrors
  CopyFiles /SILENT "$INSTDIR${BWC_BACKUP_SUFFIX}\rollback-state\shortcuts\${BWC_TASKSCHD_SHORTCUT}" "$BwcShortcutDir"
  IfErrors BwcRestoreShell_taskschdFailed 0
  Goto BwcRestoreShell_done
  BwcRestoreShell_taskschdFailed:
  StrCpy $BwcShellRestoreFailed "1"
  BwcRestoreShell_done:
FunctionEnd

; ---------------------------------------------------------------------------
; Mode setup, the first step of .onInit. Ship builds are always per machine. The E2E flavor is a per-user sandbox
; unless /MACHINE is given. After this, $BwcMachine, $BwcUninstallKey, and $BwcShortcutDir are set, the registry view
; and shell context are applied, and a per-machine run has been checked for an elevated token.
; ---------------------------------------------------------------------------

Function BwcInitMode
  !ifdef BWC_E2E
    Call BwcReadE2eSwitches
  !else
    StrCpy $BwcMachine "1"
    StrCpy $BwcUninstallKey "${BWC_UNINSTALL_SUBKEY}"
  !endif
  StrCmp $BwcMachine "1" 0 +2
  Call BwcClearRuntimeEnvironment
  Call BwcApplyContext
  StrCmp $BwcMachine "1" BwcMode_machine 0
  Return
  BwcMode_machine:
  Call BwcSetSystemFolders
  Call BwcRequireElevated
  !ifdef BWC_E2E
    StrCpy $BwcMachineRoot "$PROGRAMFILES64\${BWC_E2E_FOLDER}"
    StrCpy $BwcDefaultDir "$BwcMachineRoot\$BwcRunId"
    StrCpy $BwcShortcutDir "$SMPROGRAMS\${BWC_E2E_START_PREFIX}$BwcRunId"
  !else
    StrCpy $BwcMachineRoot "$PROGRAMFILES64"
    StrCpy $BwcDefaultDir "$PROGRAMFILES64\${BWC_PRODUCT}"
    StrCpy $BwcShortcutDir "$SMPROGRAMS"
  !endif
FunctionEnd

; ---------------------------------------------------------------------------
; E2E switch handling. Release builds never call these. /RUNID is required, and so is /SHORTCUTS unless /MACHINE is
; given, so that a test run cannot write to the real Start menu or the real Uninstall key by accident. /MACHINE is the
; per-machine layout in a sandbox (Program Files\BWC-E2E\<RUNID>, HKLM\Software\BWC-E2E\<RUNID>); it never asks for
; elevation (BwcRequireElevated). RUNID must be 1 to 64 letters, digits, dash, or underscore. The harness controls it.
; ---------------------------------------------------------------------------

!ifdef BWC_E2E
Function BwcReadE2eSwitches
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/RUNID=" $BwcRunId
  IfErrors 0 +2
  ReadEnvStr $BwcRunId "BWC_E2E_INSTALLER_RUNID"
  StrCpy $BwcMachine "0"
  ClearErrors
  ${GetOptions} $R0 "/MACHINE" $R1
  IfErrors +2 0
  StrCpy $BwcMachine "1"
  ClearErrors
  ${GetOptions} $R0 "/SHORTCUTS=" $BwcShortcutDir
  IfErrors 0 +2
  ReadEnvStr $BwcShortcutDir "BWC_E2E_INSTALLER_SHORTCUTS"
  StrCmp $BwcRunId "" BwcE2e_missing 0
  StrCmp $BwcMachine "1" BwcE2e_shortcutsok 0
  StrCmp $BwcShortcutDir "" BwcE2e_missing 0
  BwcE2e_shortcutsok:
  StrLen $R3 $BwcRunId
  IntCmp $R3 64 BwcE2e_lenok BwcE2e_lenok BwcE2e_missing
  BwcE2e_lenok:
  !insertmacro BWC_CHARS_OK "install" "$BwcRunId" "${BWC_RUNID_CHARS}" $R2
  StrCmp $R2 "1" BwcE2e_idok 0
  Abort "The E2E installer needs /RUNID=<id> with 1 to 64 letters, digits, dash, or underscore. Nothing was changed."
  BwcE2e_idok:
  StrCpy $BwcUninstallKey "${BWC_E2E_ROOT}\$BwcRunId\Uninstall\BetterWindowsConfig"
  Return
  BwcE2e_missing:
  Abort "The E2E installer needs /RUNID=<id> and /SHORTCUTS=<folder> (or /MACHINE). Nothing was changed."
FunctionEnd

Function un.BwcReadE2eSwitches
  ${un.GetParameters} $R0
  ClearErrors
  ${un.GetOptions} $R0 "/RUNID=" $BwcRunId
  IfErrors 0 +2
  ReadEnvStr $BwcRunId "BWC_E2E_INSTALLER_RUNID"
  StrCpy $BwcMachine "0"
  ClearErrors
  ${un.GetOptions} $R0 "/MACHINE" $R1
  IfErrors +2 0
  StrCpy $BwcMachine "1"
  StrCmp $BwcRunId "" BwcE2eUn_missing 0
  StrLen $R3 $BwcRunId
  IntCmp $R3 64 BwcE2eUn_lenok BwcE2eUn_lenok BwcE2eUn_missing
  BwcE2eUn_lenok:
  !insertmacro BWC_CHARS_OK "uninstall" "$BwcRunId" "${BWC_RUNID_CHARS}" $R2
  StrCmp $R2 "1" BwcE2eUn_idok 0
  Abort "The E2E uninstaller needs /RUNID=<id> with 1 to 64 letters, digits, dash, or underscore. Nothing was changed."
  BwcE2eUn_idok:
  StrCpy $BwcUninstallKey "${BWC_E2E_ROOT}\$BwcRunId\Uninstall\BetterWindowsConfig"
  Return
  BwcE2eUn_missing:
  Abort "The E2E uninstaller needs /RUNID=<id>. Nothing was changed."
FunctionEnd
!endif

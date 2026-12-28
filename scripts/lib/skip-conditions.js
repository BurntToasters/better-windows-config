/**
 * What a computer may lack so that a test cannot run on it. An entry of a skip list names one of these conditions, and
 * the entry counts only while the condition is true. docs/failure-modes/quality-gate.md (SK-1 to SK-19) lists the cases.
 *
 * Run directly, the script prints what the temporary folder and the event log allow as JSON. The gate starts it that way with the
 * restricted token of its test steps. With --restricted the script starts itself again with that token.
 */
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { isDirectExecutionOf } from "../direct-execution.mjs";
import { localPolicyConditions } from "./local-policy-files.js";
import { runRestrictedSync, windowsPowerShell } from "./run-restricted.js";

const PROBE_TIMEOUT_MS = 60 * 1000;
const LONG_NAME = "long folder name";
const SHORT_NAME = "LONGFO~1";
/** ERROR_UNTRUSTED_MOUNT_POINT: the redirection trust policy of this process refuses a junction of a standard user. */
const UNTRUSTED_MOUNT_POINT = 448;
/** ERROR_ACCESS_DENIED, which wevtutil also has as its exit code. */
const ACCESS_DENIED = 5;

/** The names that an entry of a skip list may use after "when". */
export const SKIP_CONDITIONS = [
  "no-symbolic-links",
  "no-short-names",
  "no-junction-traversal",
  "no-registry-pol",
  "no-policy-files",
  "no-policy-folder",
  "no-event-log-access",
];

/** The temporary folder of the tests. .NET asks for TMP first, Node.js for TEMP. */
function testTempFolder() {
  return process.env.TMP || process.env.TEMP || os.tmpdir();
}

/**
 * The Windows error number of listing a folder: 0 when it can be listed, null when the number cannot be read. Node.js has
 * only UNKNOWN for a number it does not know.
 */
function listingError(folder) {
  const script =
    "try { [void][IO.Directory]::GetFileSystemEntries($env:BWC_PROBE_FOLDER); 0 } " +
    "catch { $_.Exception.GetBaseException().HResult -band 0xFFFF }";
  const run = spawnSync(windowsPowerShell(), ["-NoProfile", "-NonInteractive", "-Command", script], {
    encoding: "utf8",
    windowsHide: true,
    timeout: PROBE_TIMEOUT_MS,
    env: { ...process.env, BWC_PROBE_FOLDER: folder },
  });
  const printed = run.status === 0 ? run.stdout.trim() : "";
  return /^\d+$/.test(printed) ? Number(printed) : null;
}

/** Makes a junction and follows it. Null when that works. */
function probeJunction(folder, api, windowsErrorOf) {
  const target = path.join(folder, "junction-target");
  const junction = path.join(folder, "junction");
  try {
    api.mkdirSync(target);
    api.readdirSync(target);
    api.symlinkSync(target, junction, "junction");
  } catch (error) {
    return { windowsError: null, message: `no junction could be tried: ${error.message}` };
  }
  try {
    api.readdirSync(junction);
    return null;
  } catch (error) {
    let windowsError = null;
    try {
      windowsError = windowsErrorOf(junction);
    } catch {
      // The number stays unknown, which makes no condition true.
    }
    return { windowsError, message: error.message };
  } finally {
    // Remove the junction itself, so that nothing is deleted through it.
    fs.rmSync(junction, { force: true, recursive: false });
  }
}

/** Makes a symbolic link, a junction and a folder with a long name, as the tests do, and says how that went. */
export function probeTempFolder(parent = testTempFolder(), api = fs, windowsErrorOf = listingError) {
  const folder = api.mkdtempSync(path.join(parent, "bwc-skip-probe-"));
  try {
    // A refused link says something about links only when an ordinary file can be written beside it.
    const target = path.join(folder, "target.txt");
    api.writeFileSync(target, "");
    let linkError = null;
    try {
      api.symlinkSync(target, path.join(folder, "link.txt"), "file");
    } catch (error) {
      linkError = { code: error.code ?? null, message: error.message };
    }
    api.mkdirSync(path.join(folder, LONG_NAME));
    return {
      linkError,
      junctionError: probeJunction(folder, api, windowsErrorOf),
      shortNames: api.existsSync(path.join(folder, SHORT_NAME)),
    };
  } finally {
    api.rmSync(folder, { recursive: true, force: true });
  }
}

/** Reads one event of the System log and returns the exit code of Windows: 0 when it was read, null when nothing is known. */
export function probeEventLog(start = spawnSync) {
  const tool = path.join(process.env.SystemRoot ?? "C:\\Windows", "System32", "wevtutil.exe");
  const query = start(tool, ["qe", "System", "/c:1", "/f:text"], { stdio: "ignore", windowsHide: true, timeout: PROBE_TIMEOUT_MS });
  return query.error ? null : query.status;
}

/** Everything that is tried on this computer. */
export function probeComputer() {
  return { ...probeTempFolder(), eventLogError: probeEventLog() };
}

/** The same attempt with the restricted token that an elevated gate gives its test steps. */
export function probeRestricted(env) {
  const run = runRestrictedSync(process.execPath, [fileURLToPath(import.meta.url)], { env, timeoutMs: PROBE_TIMEOUT_MS });
  if (!run.ok || run.status !== 0) {
    throw new Error(run.detail ?? `exit ${run.status}: ${run.stderr.trim()}`);
  }
  return JSON.parse(run.stdout);
}

/**
 * The conditions of this computer. Nothing is tried before a condition is asked for, and each answer is kept in
 * `found`. An attempt that ends with an unknown error makes no condition true.
 */
export function skipConditions({ probe = probeComputer, policyFolder, api } = {}) {
  let attempt = null;
  const computer = () => (attempt ??= probe());

  const answers = {
    "no-symbolic-links": () => {
      const { linkError } = computer();
      if (linkError === null) {
        return { holds: false, detail: "a symbolic link could be made" };
      }
      return linkError.code === "EPERM"
        ? { holds: true, detail: "Windows refused a symbolic link (Developer Mode is off)" }
        : { holds: false, detail: `the attempt to make a symbolic link failed: ${linkError.message}` };
    },
    "no-short-names": () =>
      computer().shortNames
        ? { holds: false, detail: "a new folder got an 8.3 name" }
        : { holds: true, detail: "a new folder got no 8.3 name" },
    "no-junction-traversal": () => {
      const { junctionError } = computer();
      if (junctionError === null) {
        return { holds: false, detail: "a new junction could be followed" };
      }
      const { windowsError, message } = junctionError;
      return windowsError === UNTRUSTED_MOUNT_POINT
        ? { holds: true, detail: "Windows refused to follow a new junction (error 448, redirection trust policy)" }
        : { holds: false, detail: `the attempt to follow a junction failed: ${message} (Windows error ${windowsError ?? "not read"})` };
    },
    "no-event-log-access": () => {
      const { eventLogError } = computer();
      if (eventLogError === 0) {
        return { holds: false, detail: "an event of the System log could be read" };
      }
      return eventLogError === ACCESS_DENIED
        ? { holds: true, detail: "Windows refused to read the System log (error 5, no administrator and not at the desktop)" }
        : { holds: false, detail: `the attempt to read the System log failed (Windows error ${eventLogError ?? "not read"})` };
    },
    ...localPolicyConditions(policyFolder, api),
  };

  const found = {};
  return {
    found,
    of(name) {
      try {
        found[name] ??= answers[name]();
      } catch (error) {
        found[name] = { holds: false, detail: `the attempt failed: ${error.message}` };
      }
      return found[name];
    },
  };
}

if (isDirectExecutionOf(import.meta.url)) {
  console.log(JSON.stringify(process.argv.includes("--restricted") ? probeRestricted(process.env) : probeComputer()));
}

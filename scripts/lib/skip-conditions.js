/**
 * What a computer may lack so that a test cannot run on it. An entry of a skip list names one of these conditions, and
 * the entry counts only while the condition is true. docs/failure-modes/quality-gate.md (SK-1 to SK-9) lists the cases.
 *
 * Run directly, the script prints what the temporary folder allows as JSON. The gate starts it that way with the
 * restricted token of its test steps.
 */
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { isDirectExecutionOf } from "../direct-execution.mjs";
import { localPolicyConditions } from "./local-policy-files.js";
import { runRestrictedSync } from "./run-restricted.js";

const PROBE_TIMEOUT_MS = 60 * 1000;
const LONG_NAME = "long folder name";
const SHORT_NAME = "LONGFO~1";

/** The names that an entry of a skip list may use after "when". */
export const SKIP_CONDITIONS = ["no-symbolic-links", "no-short-names", "no-registry-pol", "no-policy-files", "no-policy-folder"];

/** The temporary folder of the tests. .NET asks for TMP first, Node.js for TEMP. */
function testTempFolder() {
  return process.env.TMP || process.env.TEMP || os.tmpdir();
}

/** Makes a symbolic link and a folder with a long name, as the tests do, and says how that went. */
export function probeTempFolder(parent = testTempFolder(), api = fs) {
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
    return { linkError, shortNames: api.existsSync(path.join(folder, SHORT_NAME)) };
  } finally {
    api.rmSync(folder, { recursive: true, force: true });
  }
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
export function skipConditions({ probe = probeTempFolder, policyFolder, api } = {}) {
  let attempt = null;
  const tempFolder = () => (attempt ??= probe());

  const answers = {
    "no-symbolic-links": () => {
      const { linkError } = tempFolder();
      if (linkError === null) {
        return { holds: false, detail: "a symbolic link could be made" };
      }
      return linkError.code === "EPERM"
        ? { holds: true, detail: "Windows refused a symbolic link (Developer Mode is off)" }
        : { holds: false, detail: `the attempt to make a symbolic link failed: ${linkError.message}` };
    },
    "no-short-names": () =>
      tempFolder().shortNames
        ? { holds: false, detail: "a new folder got an 8.3 name" }
        : { holds: true, detail: "a new folder got no 8.3 name" },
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
  console.log(JSON.stringify(probeTempFolder()));
}

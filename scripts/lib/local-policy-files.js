/**
 * Which files the local policy of this computer has, for the skip conditions of the gate (skip-conditions.js).
 * This file only looks. It writes nothing, so the code that makes temporary files does not know this folder.
 */
import fs from "node:fs";
import path from "node:path";

export const REGISTRY_POL = [["Machine", "Registry.pol"], ["User", "Registry.pol"]];
export const POLICY_FILES = [["gpt.ini"], ["Machine", "comment.cmtx"], ["User", "comment.cmtx"]];

function systemPolicyFolder() {
  return path.join(process.env.SystemRoot ?? "C:\\Windows", "System32", "GroupPolicy");
}

/** The answers for the conditions about the local policy, each as a function that looks when it is called. */
export function localPolicyConditions(policyFolder = systemPolicyFolder(), api = fs) {
  // Only a missing entry counts as missing. One that cannot be looked at throws.
  const existing = (files) =>
    files.map((parts) => path.join(policyFolder, ...parts)).find((file) => api.lstatSync(file, { throwIfNoEntry: false }) !== undefined);
  const noneOf = (files) => {
    const file = existing(files);
    return file === undefined
      ? { holds: true, detail: `${policyFolder} has none of ${files.map((parts) => parts.join("\\")).join(", ")}` }
      : { holds: false, detail: `${file} exists` };
  };

  return {
    "no-registry-pol": () => noneOf(REGISTRY_POL),
    "no-policy-files": () => noneOf(POLICY_FILES),
    "no-policy-folder": () => {
      const present = existing([[]]) !== undefined;
      return { holds: !present, detail: `${policyFolder} ${present ? "exists" : "does not exist"}` };
    },
  };
}

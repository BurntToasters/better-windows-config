import { createHash } from "node:crypto";
import fs from "node:fs";
import path from "node:path";

import { sha256File } from "./cli.js";

const SHA256 = /^[0-9a-f]{64}$/;

function plainInventoryPath(value) {
  return (
    typeof value === "string" && value.length > 0 &&
    !path.posix.isAbsolute(value) && !path.win32.isAbsolute(value) &&
    !value.includes("\\") && !value.split("/").some((part) => part === "" || part === "." || part === "..")
  );
}

function validInventory(inventory) {
  if (!Array.isArray(inventory) || inventory.length === 0) return false;
  const seen = new Set();
  let previous = "";
  for (const entry of inventory) {
    if (
      !entry || !plainInventoryPath(entry.path) || !Number.isSafeInteger(entry.size) || entry.size < 0 ||
      typeof entry.sha256 !== "string" || !SHA256.test(entry.sha256)
    ) return false;
    const folded = entry.path.toLocaleLowerCase("en-US");
    if (seen.has(folded) || (previous && previous > entry.path)) return false;
    seen.add(folded);
    previous = entry.path;
  }
  return true;
}

/** Lists every regular file in a publish tree. Links, special files, and case collisions are refused. */
function listFiles(directory) {
  const resolvedRoot = path.resolve(directory);
  const rootInfo = fs.lstatSync(resolvedRoot);
  if (!rootInfo.isDirectory() || rootInfo.isSymbolicLink() || rootInfo.isReparsePoint?.()) {
    throw new Error(`publish folder is not a real directory: ${resolvedRoot}`);
  }

  const files = [];
  const names = new Set();
  function walk(current, relative) {
    for (const item of fs.readdirSync(current, { withFileTypes: true })) {
      const absolute = path.join(current, item.name);
      const rel = relative ? `${relative}/${item.name}` : item.name;
      const info = fs.lstatSync(absolute);
      const folded = rel.toLocaleLowerCase("en-US");
      if (names.has(folded)) throw new Error(`${rel} collides with another publish path ignoring case`);
      names.add(folded);
      if (info.isSymbolicLink() || info.isReparsePoint?.()) {
        throw new Error(`${rel} is a symbolic link or reparse point; publish output must contain regular files only`);
      }
      if (info.isDirectory()) {
        walk(absolute, rel);
      } else if (info.isFile()) {
        files.push({ rel, absolute });
      } else {
        throw new Error(`${rel} is not a regular file or directory`);
      }
    }
  }
  walk(resolvedRoot, "");
  return files.sort((left, right) => (left.rel < right.rel ? -1 : left.rel > right.rel ? 1 : 0));
}

function hashFiles(listed) {
  return listed.map(({ rel, absolute }) => {
    const before = fs.statSync(absolute);
    const sha256 = sha256File(absolute);
    const after = fs.statSync(absolute);
    if (before.size !== after.size || before.mtimeMs !== after.mtimeMs) {
      throw new Error(`${rel} changed while its publish inventory was being computed`);
    }
    return { path: rel, size: after.size, sha256 };
  });
}

/** Lists and hashes every regular file in a publish tree. A tree without a file is refused. */
export function inventoryPublishTree(root) {
  const files = hashFiles(listFiles(root));
  if (!validInventory(files)) throw new Error(`publish folder has no valid file inventory: ${path.resolve(root)}`);
  return files;
}

/** Complete compatibility report used by the offline release dry-run. */
export async function publishInventory(directory) {
  if (fs.lstatSync(directory, { throwIfNoEntry: false }) === undefined) {
    return {
      present: false,
      directory,
      files: [],
      bytes: 0,
      treeSha256: null,
      detail: "publish folder is missing",
    };
  }

  const files = hashFiles(listFiles(directory));
  let bytes = 0;
  for (const file of files) bytes += file.size;
  const tree = createHash("sha256");
  for (const file of files) tree.update(`${file.sha256}  ${file.path}\n`, "utf8");
  return {
    present: true,
    directory,
    files,
    bytes,
    treeSha256: tree.digest("hex"),
  };
}

/** Exact ordered comparison of complete name, size, and SHA-256 inventories. */
export function samePublishInventory(expected, actual) {
  if (!validInventory(expected) || !validInventory(actual) || expected.length !== actual.length) return false;
  return expected.every((entry, index) => {
    const current = actual[index];
    return entry.path === current.path && entry.size === current.size && entry.sha256 === current.sha256;
  });
}

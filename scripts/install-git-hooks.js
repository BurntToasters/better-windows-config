import { execSync } from "node:child_process";
import { existsSync, realpathSync } from "node:fs";
import path from "node:path";

// Point git at the tracked .githooks dir so pre-commit and commit-msg run locally.
// No-op in CI or outside a git checkout. A core.hooksPath that names another folder is kept, and the script says so
// and exits 0, so npm install still works. The absolute path of .githooks becomes the relative form, because an
// absolute one would still name the old folder after the checkout is moved or copied.
if (process.env.CI) process.exit(0);
if (!existsSync(".git")) process.exit(0);

const hooksDirectory = ".githooks";

function currentHooksPath() {
  try {
    return execSync("git config --type=path --get core.hooksPath", { encoding: "utf8", stdio: ["ignore", "pipe", "ignore"] }).trim();
  } catch {
    // Exit 1 means the key is unset.
    return "";
  }
}

// The real path also evens out letter case and short names, which Windows treats as the same folder.
function realFolder(folder) {
  try {
    return realpathSync.native(folder);
  } catch {
    return path.resolve(folder);
  }
}

const current = currentHooksPath();
if (current !== "" && realFolder(current) !== realFolder(hooksDirectory)) {
  console.log(
    `install-git-hooks: core.hooksPath is already "${current}", so the repository hooks in ${hooksDirectory} are not active. ` +
      `It was left unchanged. To use the repository hooks, run: git config core.hooksPath ${hooksDirectory}`,
  );
  process.exit(0);
}

try {
  execSync(`git config core.hooksPath ${hooksDirectory}`, { stdio: "ignore" });
} catch {
  // Non-fatal: developers can run the command manually.
}

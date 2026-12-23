import { execSync } from "node:child_process";
import { existsSync } from "node:fs";

// Point git at the tracked .githooks dir so pre-commit and commit-msg run locally.
// No-op in CI or outside a git checkout. A core.hooksPath that already has another value is kept, and the
// script says so and exits 0, so npm install still works.
if (process.env.CI) process.exit(0);
if (!existsSync(".git")) process.exit(0);

const hooksDirectory = ".githooks";

function currentHooksPath() {
  try {
    return execSync("git config --get core.hooksPath", { encoding: "utf8", stdio: ["ignore", "pipe", "ignore"] }).trim();
  } catch {
    // Exit 1 means the key is unset.
    return "";
  }
}

const current = currentHooksPath();
if (current !== "" && current !== hooksDirectory) {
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

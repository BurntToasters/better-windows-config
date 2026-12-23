#!/usr/bin/env node
// Fails when a tracked text file holds an absolute user-profile path (a drive, a colon, Users, and a name segment).
// Such a path carries the Windows account name of whoever wrote the file, and it makes captured output depend on
// the machine that produced it. docs/failure-modes/quality-gate.md (PRIV-1) lists the cases.
//
// Allowed name segments: a placeholder (starts with <, % or $), Public, Default, All Users, and the neutral example
// names in exampleNames. The check never prints file content, only path:line.
import { spawnSync } from "node:child_process";
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const scriptPath = fileURLToPath(import.meta.url);
const repoRoot = path.resolve(path.dirname(scriptPath), "..");

const exampleNames = new Set(["user", "x", "someone", "test"]);
const systemNames = new Set(["public", "default"]);
const BINARY_SAMPLE_BYTES = 8000;
const MAX_BUFFER = 256 * 1024 * 1024;

const usage = `Usage: node scripts/check-tracked-paths.js [options]

Lists the files git tracks, skips binary files, and fails when a text file holds an absolute user-profile path:
a drive letter, a colon, Users, and a name segment, with \\, \\\\ (JSON-escaped), or / separators, in any case.
Allowed name segments: a placeholder that starts with <, %, or $, Public, Default, All Users, and the neutral
example names user, x, someone, and test. Each hit prints as path:line.

Options:
  --root <repo>   Repository root (default: the script's parent folder)
  --self-test     Plant a profile path in each separator style in a temporary tree, require the scan to fail on
                  each, and require the allowed forms to pass.
  --help          Show this help

Exit codes: 0 no hit, 1 a hit or a failed self-test, 2 usage error.
`;

function parseArgs(argv) {
  const options = { root: repoRoot, selfTest: false, help: false };
  for (let index = 0; index < argv.length; index += 1) {
    const arg = argv[index];
    if (arg === "--help" || arg === "-h") {
      options.help = true;
    } else if (arg === "--self-test") {
      options.selfTest = true;
    } else if (arg === "--root") {
      const value = argv[index + 1];
      if (value === undefined || value.startsWith("--")) {
        throw new Error("Missing value for --root.");
      }
      options.root = path.resolve(value);
      index += 1;
    } else {
      throw new Error(`Unknown argument: ${arg}`);
    }
  }
  return options;
}

// Returns the 1-based line numbers of text that hold a profile path with a name that is not allowed.
function findProfilePathLines(text) {
  const lines = [];
  text.split(/\r?\n/).forEach((line, index) => {
    for (const match of line.matchAll(profilePathPattern)) {
      if (!isAllowedName(match[1], match[2] !== undefined)) {
        lines.push(index + 1);
      }
    }
  });
  return lines;
}

// Captures the name segment after Users. A separator is one or more of \, \\ (JSON-escaped), or /. The second group
// holds the " Users" of "All Users", whose name segment has a space.
const profilePathPattern =
  /(?<![A-Za-z0-9])[A-Za-z]:(?:\\|\/)+users(?:\\|\/)+([^\\/"'`\s,;)\]}]+)(\s+users(?![A-Za-z0-9]))?/gi;

function isAllowedName(name, followedByUsers) {
  const lower = name.toLowerCase();
  return (
    /^[<%$]/.test(name) ||
    systemNames.has(lower) ||
    exampleNames.has(lower) ||
    (lower === "all" && followedByUsers)
  );
}

// Returns the text of a file, or null when it is binary. UTF-16 text is decoded: with a byte order mark (either order),
// or little-endian without one, where every other byte of ASCII text is NUL.
function decodeText(buffer) {
  if (buffer.length >= 2 && buffer[0] === 0xff && buffer[1] === 0xfe) {
    return buffer.subarray(2).toString("utf16le");
  }
  if (buffer.length >= 2 && buffer[0] === 0xfe && buffer[1] === 0xff) {
    const body = buffer.subarray(2, buffer.length - ((buffer.length - 2) % 2));
    const swapped = Buffer.from(body);
    swapped.swap16();
    return swapped.toString("utf16le");
  }
  const sample = buffer.subarray(0, BINARY_SAMPLE_BYTES);
  if (!sample.includes(0)) {
    return buffer.toString("utf8");
  }
  return looksLikeUtf16Le(sample) ? buffer.toString("utf16le") : null;
}

function looksLikeUtf16Le(sample) {
  const pairs = Math.floor(sample.length / 2);
  let oddNul = 0;
  let evenNul = 0;
  for (let index = 0; index < sample.length; index += 1) {
    if (sample[index] === 0) {
      if (index % 2 === 1) oddNul += 1;
      else evenNul += 1;
    }
  }
  return pairs > 0 && oddNul >= pairs * 0.3 && evenNul <= pairs * 0.05;
}

// Returns { hits: [{ file, line }], scanned, missing } for the relative paths under root. A binary file is skipped.
// A tracked file that is missing from the working tree is listed in missing, not skipped silently.
function scanFiles(root, relatives) {
  const hits = [];
  const missing = [];
  let scanned = 0;
  for (const relative of relatives) {
    let buffer;
    try {
      buffer = readFileSync(path.join(root, ...relative.split("/")));
    } catch (error) {
      if (error?.code === "ENOENT") {
        missing.push(relative);
        continue;
      }
      throw error;
    }
    const text = decodeText(buffer);
    if (text === null) {
      continue;
    }
    scanned += 1;
    for (const line of findProfilePathLines(text)) {
      hits.push({ file: relative, line });
    }
  }
  return { hits, scanned, missing };
}

function trackedFiles(root) {
  const result = spawnSync("git", ["ls-files", "-z"], {
    cwd: root,
    encoding: "utf8",
    shell: false,
    windowsHide: true,
    maxBuffer: MAX_BUFFER,
  });
  if (result.error) {
    throw result.error;
  }
  if (result.status !== 0) {
    throw new Error(`git ls-files exited with ${result.status}: ${String(result.stderr).trim()}`);
  }
  return String(result.stdout).split("\0").filter((entry) => entry.length > 0);
}

// Builds a profile path from parts so this file never holds one itself.
function profilePath(separator, name, drive = "C") {
  return `${drive}:${separator}Users${separator}${name}${separator}Documents`;
}

function runSelfTest() {
  const temporaryRoot = mkdtempSync(path.join(tmpdir(), "bwc-tracked-paths-"));
  try {
    const failing = {
      "fail/backslash.txt": ["ok line", `see ${profilePath("\\", "alice")}\\file.txt`],
      "fail/escaped.json": [`{ "path": "${profilePath("\\\\", "alice")}\\\\file.txt" }`],
      "fail/forward.md": ["a", "b", `open ${profilePath("/", "alice")}/file.txt`],
      "fail/lowercase.txt": [`${profilePath("\\", "alice", "d").replace("Users", "users")}`],
      "fail/uppercase.txt": [`${profilePath("/", "alice").replace("Users", "USERS")}`],
      "fail/quoted.cs": [`var p = "${profilePath("\\\\", "bob")}";`],
      "fail/twice.txt": [`${profilePath("\\", "alice")} and ${profilePath("/", "bob")}`],
      // A name outside the example list still fails, including a short 8.3 form.
      "fail/short.txt": [`${profilePath("\\", "ABCDEF~1")}`],
    };
    const expectedLines = new Map([
      ["fail/backslash.txt", [2]],
      ["fail/escaped.json", [1]],
      ["fail/forward.md", [3]],
      ["fail/lowercase.txt", [1]],
      ["fail/uppercase.txt", [1]],
      ["fail/quoted.cs", [1]],
      ["fail/twice.txt", [1, 1]],
      ["fail/short.txt", [1]],
    ]);
    const passing = {
      "pass/repo.txt": ["<repo>\\artifacts\\oracle\\export-range\\x.reg", "<repo>/artifacts/oracle"],
      "pass/placeholder.txt": [
        "%USERPROFILE%\\Documents",
        "%USERNAME%",
        `${profilePath("\\", "<user>")}`,
        `${profilePath("\\\\", "<user>")}`,
        `${profilePath("/", "$env:USERNAME")}`,
        `${profilePath("\\", "%USERNAME%")}`,
      ],
      "pass/system.txt": [
        `${profilePath("\\", "Public")}`,
        `${profilePath("\\", "Default")}`,
        `${profilePath("/", "public")}`,
        `${profilePath("\\", "All Users")}`,
        `${profilePath("\\\\", "all users")}`,
      ],
      "pass/example.txt": [
        `${profilePath("\\", "user")}`,
        `${profilePath("/", "User")}`,
        `${profilePath("\\", "x")}`,
        `${profilePath("\\\\", "someone")}`,
        `${profilePath("/", "test")}`,
      ],
      "pass/bare.txt": ["C:\\Users\\", "C:\\Users", "Users\\alice is not rooted at a drive", "Users"],
    };

    const relatives = [];
    const write = (relative, lines) => {
      const filePath = path.join(temporaryRoot, ...relative.split("/"));
      mkdirSync(path.dirname(filePath), { recursive: true });
      writeFileSync(filePath, lines.join("\n") + "\n", "utf8");
      relatives.push(relative);
    };
    for (const [relative, lines] of Object.entries({ ...failing, ...passing })) {
      write(relative, lines);
    }
    // A binary file with a profile path in it is skipped.
    const binaryRelative = "pass/binary.bin";
    mkdirSync(path.join(temporaryRoot, "pass"), { recursive: true });
    writeFileSync(
      path.join(temporaryRoot, "pass", "binary.bin"),
      Buffer.concat([Buffer.from([0, 1, 2]), Buffer.from(profilePath("\\", "alice"))]),
    );
    relatives.push(binaryRelative);

    // UTF-16 text is scanned: with a byte order mark, and little-endian without one.
    writeFileSync(
      path.join(temporaryRoot, "fail", "utf16-bom.txt"),
      Buffer.concat([
        Buffer.from([0xff, 0xfe]),
        Buffer.from(`ok line\r\n${profilePath("\\", "alice")}\r\n`, "utf16le"),
      ]),
    );
    writeFileSync(
      path.join(temporaryRoot, "fail", "utf16-nobom.txt"),
      Buffer.from(`${profilePath("/", "alice")}\n`, "utf16le"),
    );
    relatives.push("fail/utf16-bom.txt", "fail/utf16-nobom.txt");
    expectedLines.set("fail/utf16-bom.txt", [2]);
    expectedLines.set("fail/utf16-nobom.txt", [1]);

    // A tracked file that is missing from the working tree is reported by name, not skipped.
    const missingRelative = "fail/deleted.txt";
    relatives.push(missingRelative);

    const { hits, scanned, missing } = scanFiles(temporaryRoot, relatives);
    const problems = [];
    const expectedScanned = relatives.length - 2;
    if (scanned !== expectedScanned) {
      problems.push(`expected ${expectedScanned} text files scanned, got ${scanned}`);
    }
    if (JSON.stringify(missing) !== JSON.stringify([missingRelative])) {
      problems.push(`expected missing [${missingRelative}], got [${missing}]`);
    }
    const byFile = new Map();
    for (const hit of hits) {
      byFile.set(hit.file, [...(byFile.get(hit.file) ?? []), hit.line]);
    }
    for (const [relative, lines] of expectedLines) {
      const actual = byFile.get(relative) ?? [];
      if (JSON.stringify(actual) !== JSON.stringify(lines)) {
        problems.push(`${relative}: expected hit lines [${lines}], got [${actual}]`);
      }
    }
    for (const relative of Object.keys(passing).concat([binaryRelative])) {
      if (byFile.has(relative)) {
        problems.push(`${relative}: expected no hit, got line(s) [${byFile.get(relative)}]`);
      }
    }
    if (problems.length > 0) {
      for (const problem of problems) {
        console.error(`check-tracked-paths self-test: ${problem}`);
      }
      return 1;
    }

    console.log(
      `check-tracked-paths self-test: ${Object.keys(failing).length} planted profile paths detected in backslash, JSON-escaped, and slash styles; UTF-16 files (with and without a byte order mark) scanned; a missing tracked file reported; placeholders, Public, Default, All Users, the example name, and a binary file passed.`,
    );
    return 0;
  } finally {
    rmSync(temporaryRoot, { recursive: true, force: true });
  }
}

function main() {
  let options;
  try {
    options = parseArgs(process.argv.slice(2));
  } catch (error) {
    console.error(error.message);
    console.error(usage);
    return 2;
  }

  if (options.help) {
    console.log(usage);
    return 0;
  }

  if (options.selfTest) {
    try {
      return runSelfTest();
    } catch (error) {
      console.error(`check-tracked-paths self-test failed: ${error.message}`);
      return 1;
    }
  }

  let result;
  try {
    result = scanFiles(options.root, trackedFiles(options.root));
  } catch (error) {
    console.error(`check-tracked-paths: ${error.message}`);
    return 1;
  }

  // A deletion that is not yet staged leaves the file tracked but absent. Its content cannot be scanned here, so it
  // is named, and the scan of the other files goes on.
  for (const relative of result.missing) {
    console.error(
      `check-tracked-paths: ${relative} is tracked but missing from the working tree, so it was not scanned. Restore it, or stage its deletion with git add.`,
    );
  }

  if (result.hits.length > 0) {
    for (const hit of result.hits) {
      console.error(`${hit.file}:${hit.line}`);
    }
    console.error(
      `check-tracked-paths: ${result.hits.length} absolute user-profile path(s) in tracked files. Use <repo>, %USERPROFILE%, or <user> instead.`,
    );
    return 1;
  }

  const missingNote = result.missing.length > 0 ? ` ${result.missing.length} missing file(s) were not scanned (named above).` : "";
  console.log(`check-tracked-paths: ok (${result.scanned} tracked text file(s), no absolute user-profile path).${missingNote}`);
  return 0;
}

process.exitCode = main();

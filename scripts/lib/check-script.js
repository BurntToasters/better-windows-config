/**
 * The frame of the checks that scan the repository: their common options and their exit codes.
 * Exit codes: 0 pass, 1 a finding, a failed self-test or an error, 2 usage error.
 */

import path from "node:path";

/**
 * Reads --root <dir>, --self-test and --help. flags names further options without a value, for example ["complete"].
 * Returns { root, rootGiven, selfTest, help, <flag>: boolean }.
 */
export function parseCheckArgs(argv, defaultRoot, flags = []) {
  const options = { root: defaultRoot, rootGiven: false, selfTest: false, help: false };
  for (const flag of flags) {
    options[flag] = false;
  }
  for (let index = 0; index < argv.length; index += 1) {
    const arg = argv[index];
    if (arg === "--help" || arg === "-h") {
      options.help = true;
    } else if (arg === "--self-test") {
      options.selfTest = true;
    } else if (arg === "--root" || arg.startsWith("--root=")) {
      const value = arg === "--root" ? argv[++index] : arg.slice("--root=".length);
      if (!value || value.startsWith("--")) {
        throw new Error("--root requires a directory.");
      }
      options.root = path.resolve(value);
      options.rootGiven = true;
    } else if (flags.some((flag) => arg === `--${flag}`)) {
      options[arg.slice(2)] = true;
    } else {
      throw new Error(`Unknown argument: ${arg}`);
    }
  }
  return options;
}

/**
 * Runs a check script and returns its exit code.
 * check: { name, usage, defaultRoot, flags, selfTest(), run(options) }. run returns the exit code. selfTest throws or
 * returns 1 when a case fails.
 */
export function runCheckScript(check) {
  let options;
  try {
    options = parseCheckArgs(process.argv.slice(2), check.defaultRoot, check.flags);
  } catch (error) {
    console.error(`${check.name}: ${error.message}\n${check.usage}`);
    return 2;
  }
  if (options.help) {
    console.log(check.usage);
    return 0;
  }
  try {
    if (options.selfTest) {
      return check.selfTest() ?? 0;
    }
    return check.run(options);
  } catch (error) {
    console.error(`${check.name}${options.selfTest ? " self-test failed" : ""}: ${error.message}`);
    return 1;
  }
}

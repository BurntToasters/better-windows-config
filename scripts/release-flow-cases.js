/**
 * End-to-end cases for draft, verify, publish, and discard with --apply, run by scripts/release-selftest.js. Each case
 * runs the real scripts in a temporary git repository against a gh stand-in (lib/fake-gh.cjs) whose state is a file. No
 * network, no real gh, no real key. The failure cases are G26 to G33, D18 to D20, and P11 in
 * docs/failure-modes/release.md.
 */
import fs from "node:fs";
import path from "node:path";

import { EXIT } from "./lib/cli.js";
import { generateKeyPair } from "./lib/minisign.js";
import {
  commitAll,
  createFakeGitHub,
  createRepository,
  expectCheck,
  expectPass,
  expectRefusal,
  run,
  setupBytes,
  write,
  writeGate,
  writeSetupRecord,
} from "./lib/selftest-support.js";

const RIDS = ["win-x64", "win-arm64"];
const REPOSITORY = "BurntToasters/better-windows-config";
const OTHER_COMMIT = "f".repeat(40);
const TAG_OBJECT = "a".repeat(40);
const PLAIN_ERROR_LIMIT = 300;

function text(result) {
  return `exit ${result.status}: ${result.stderr.split(/\r?\n/).filter(Boolean).slice(0, 4).join(" | ").slice(0, PLAIN_ERROR_LIMIT)}`;
}

/** One release checkout: a clean commit, a gate, a session, both signed installers, the bundle, and its .asc files. */
class ReleaseCheckout {
  constructor(temp, name, { version, key, github }) {
    this.root = path.join(temp, "flow", name);
    this.version = version;
    this.channel = version.includes("-") ? "beta" : "stable";
    this.tag = `v${version}`;
    this.key = key;
    this.github = github;
    this.keyFile = path.join(temp, "flow", `${name}.key`);
    write(this.keyFile, key.secretKeyText);
    this.head = createRepository(this.root, {
      version,
      embedded: [key.publicKeyText],
      branch: this.channel === "stable" ? "main" : "experimental",
    });
    this.dir = path.join(this.root, "artifacts", "release", version, this.channel);
    this.inventory = path.join(this.root, "artifacts", "release", version, `${this.channel}-upload-inventory.json`);
    this.common = ["--root", this.root, "--version", version];
  }

  session(extra = []) {
    writeGate(this.root);
    return run("scripts/release-session.js", ["create", ...this.common, "--force", ...extra]);
  }

  installer(rid) {
    return path.join(this.root, "artifacts", "installer", `BetterWindowsConfig-${this.version}-${rid}-setup.exe`);
  }

  buildInstallers(fields = {}, seed = 7) {
    RIDS.forEach((rid, index) => {
      write(this.installer(rid), setupBytes(seed + index));
      writeSetupRecord(this.installer(rid), { rid, version: this.version, commit: this.head, ...fields });
    });
  }

  assemble(extra = [], { env = {}, out = path.dirname(this.dir) } = {}) {
    return run(
      "scripts/assemble-bundle.js",
      [
        ...this.common,
        ...RIDS.flatMap((rid) => [`--installer-${rid}`, this.installer(rid)]),
        "--secret-key", this.keyFile,
        "--expires-hours", "8760",
        "--out", out,
        ...extra,
      ],
      { env },
    );
  }

  /** Stands in for release:sign:gpg. The release scripts require a nonempty .asc beside every public file. */
  signDetached() {
    for (const name of fs.readdirSync(this.dir)) {
      if (name === "assembly.json" || !/^(?:bwc-|BetterWindowsConfig-)/.test(name) || name.endsWith(".asc")) continue;
      write(path.join(this.dir, `${name}.asc`), `detached signature for ${name}\n`);
    }
  }

  prepare() {
    const session = this.session();
    if (session.status !== 0) return session;
    this.buildInstallers();
    const assembled = this.assemble();
    if (assembled.status === 0) this.signDetached();
    return assembled;
  }

  editAssembly(change) {
    const file = path.join(this.dir, "assembly.json");
    const assembly = JSON.parse(fs.readFileSync(file, "utf8"));
    change(assembly);
    write(file, `${JSON.stringify(assembly, null, 2)}\n`);
  }

  script(name, extra = [], env = {}) {
    return run(`scripts/release-${name}.js`, [...this.common, ...extra], { env: { ...this.github.env, ...env } });
  }

  apply(name, extra = [], env = {}) {
    return this.script(name, ["--apply", ...extra], env);
  }
}

function writeCalls(github) {
  return github.read().calls.filter((call) => !call.startsWith("GET "));
}

/** The whole path for a stable release, then the tag that GitHub made and the rerun of publish. */
function runHappyPathCases(checkout, github, cases) {
  github.reset();
  expectPass("flow: a signed stable bundle of HEAD is drafted", checkout.apply("draft"), cases, "draft created and assets uploaded");
  const drafted = github.read().releases[0];
  expectCheck(
    "flow: the draft targets HEAD and holds every public file with its detached signature",
    drafted?.target_commitish === checkout.head && drafted.draft === true && drafted.assets.length === 18,
    JSON.stringify({ target: drafted?.target_commitish, assets: drafted?.assets?.length }),
    cases,
  );
  const verified = checkout.apply("verify");
  expectPass("flow: the draft is verified against the local files", verified, cases, "every asset downloaded and compared");
  const published = checkout.apply("publish");
  expectPass("G28 a release with no tag on GitHub is published", published, cases, "tag created by the publish");
  expectCheck(
    "G29 publish reads the tag back after the PATCH",
    published.status === 0 && github.read().calls.at(-1) === `GET ${REPOSITORY} git/matching-refs/tags/${checkout.tag}`,
    github.read().calls.slice(-3).join(" | "),
    cases,
  );
  const rerun = checkout.apply("publish");
  expectCheck("F9 a publish rerun with the tag at HEAD is a no-op", rerun.status === 0 && rerun.stdout.includes("no-op"), text(rerun), cases);

  const resultFile = path.join(checkout.dir, "publish-result.json");
  fs.rmSync(resultFile, { force: true });
  github.update((state) => { state.refs[0].object.sha = OTHER_COMMIT; });
  const moved = checkout.apply("publish");
  expectRefusal("G29 a publish rerun is refused when the tag is at another commit", moved, ["tag-commit-mismatch"], cases);
  expectCheck("G29 the refused rerun writes no publish record", !fs.existsSync(resultFile), "publish-result.json exists", cases);
}

/** An existing tag, in each form GitHub can return it (G28, G29). */
function runTagCases(checkout, github, cases) {
  const ref = (sha, type = "commit", name = checkout.tag) => ({ ref: `refs/tags/${name}`, object: { type, sha } });
  const annotated = (sha) => ({ refs: [ref(TAG_OBJECT, "tag")], tags: { [TAG_OBJECT]: { sha: TAG_OBJECT, object: { type: "commit", sha } } } });

  github.reset({ refs: [ref(OTHER_COMMIT)] });
  const refused = checkout.apply("draft");
  expectRefusal("G28 a draft is refused when the tag is at another commit", refused, ["tag-commit-mismatch"], cases);
  expectCheck(
    "G28 the refusal names both commits, and nothing is written to GitHub",
    refused.stderr.includes(OTHER_COMMIT) && refused.stderr.includes(checkout.head) && writeCalls(github).length === 0,
    `${text(refused)}; ${writeCalls(github).join(" | ")}`,
    cases,
  );
  github.reset(annotated(OTHER_COMMIT));
  expectRefusal("G28 an annotated tag for another commit is refused", checkout.apply("draft"), ["tag-commit-mismatch"], cases);
  github.reset({ failRefs: true });
  const failed = checkout.apply("draft");
  expectCheck(
    "G28 a tag lookup that fails refuses gh-failed with exit 4 and writes nothing",
    failed.status === EXIT.EXTERNAL && failed.stderr.includes("[gh-failed]") && writeCalls(github).length === 0,
    text(failed),
    cases,
  );

  github.reset({ refs: [ref(OTHER_COMMIT, "commit", `${checkout.tag}0`)] });
  expectPass("G28 a longer tag with the same start does not count", checkout.apply("draft"), cases, "draft created");
  github.update((state) => { state.refs = [ref(OTHER_COMMIT)]; });
  expectRefusal("G28 verify refuses a draft whose tag is at another commit", checkout.apply("verify"), ["tag-commit-mismatch"], cases);
  const publishRefused = checkout.apply("publish");
  expectRefusal("G28 publish refuses a draft whose tag is at another commit", publishRefused, ["tag-commit-mismatch", "verification-failed"], cases);
  expectCheck("G28 the refused publish leaves the release a draft", github.read().releases[0].draft === true, "the release was published", cases);

  github.update((state) => Object.assign(state, annotated(checkout.head)));
  expectPass("G28 an annotated tag at HEAD is accepted by publish", checkout.apply("publish"), cases, "published");

  github.reset({ tagOnPublish: OTHER_COMMIT });
  expectPass("flow: the release is drafted again for the tag check after publish", checkout.apply("draft"), cases, "draft created");
  const resultFile = path.join(checkout.dir, "publish-result.json");
  fs.rmSync(resultFile, { force: true });
  expectRefusal("G29 a tag at another commit after the PATCH is refused", checkout.apply("publish"), ["tag-commit-mismatch"], cases);
  expectCheck("G29 no publish record is written for that release", !fs.existsSync(resultFile), "publish-result.json exists", cases);
  github.reset({ tagOnPublish: "none" });
  checkout.apply("draft");
  expectRefusal("G29 a tag that is missing after the PATCH is refused", checkout.apply("publish"), ["tag-missing"], cases);
}

/** What the assembled bundle records about its source, compared again before anything leaves the computer (G26, G27). */
function runAssemblyRecordCases(checkout, github, cases) {
  const file = path.join(checkout.dir, "assembly.json");
  const original = fs.readFileSync(file, "utf8");
  const variants = [
    ["G26 a bundle with no commit in assembly.json is not drafted", "assembly-commit-mismatch", (value) => { delete value.commit; }],
    ["G26 a bundle of another commit is not drafted", "assembly-commit-mismatch", (value) => { value.commit = OTHER_COMMIT; }],
    ["G27 a bundle that is not recorded as signed is not drafted", "assembly-not-signed", (value) => { delete value.signed; }],
    ["G27 a bundle recorded as unsigned is not drafted", "assembly-not-signed", (value) => { value.signed = false; }],
  ];
  for (const [name, reason, change] of variants) {
    github.reset();
    fs.rmSync(checkout.inventory, { force: true });
    checkout.editAssembly(change);
    expectRefusal(name, checkout.apply("draft"), [reason], cases);
    expectCheck(`${name}: no gh call was made`, github.read().calls.length === 0, github.read().calls.join(" | "), cases);
    write(file, original);
  }
  github.reset();
  fs.rmSync(checkout.inventory, { force: true });
  const skipped = (value) => { value.signed = false; };
  checkout.editAssembly(skipped);
  expectRefusal(
    "G27 SKIP_WIN_CODESIGN does not open the unsigned path for a stable release",
    checkout.apply("draft", [], { SKIP_WIN_CODESIGN: "1" }),
    ["stable-override"],
    cases,
  );
  write(file, original);
}

/** D18 and D19: the installer's own record decides whether it may be assembled for this HEAD. */
function runSourceRecordCases(checkout, cases) {
  const out = path.join(checkout.root, "artifacts", "refused");
  const refusals = [
    ["D18 an installer built from another commit is refused", { commit: OTHER_COMMIT }, "setup-record-mismatch"],
    ["D18 an installer whose record names no commit is refused", { commit: undefined }, "setup-record-mismatch"],
    ["D18 an installer built from a tree that was not clean is refused", { clean: false }, "setup-record-mismatch"],
    ["D18 an installer whose record does not say clean is refused", { clean: undefined }, "setup-record-mismatch"],
    ["D19 an installer whose record says it is not signed is refused", { signed: false }, "setup-not-signed"],
    ["D19 an installer whose record does not say signed is refused", { signed: undefined }, "setup-not-signed"],
  ];
  for (const [name, fields, reason] of refusals) {
    checkout.buildInstallers(fields);
    expectRefusal(name, checkout.assemble([], { out }), [reason], cases);
  }
  const channelFolder = path.join(out, checkout.channel);
  expectCheck(
    "D18 D19 a refused installer is neither copied nor signed",
    !fs.existsSync(channelFolder) || fs.readdirSync(channelFolder).length === 0,
    fs.existsSync(channelFolder) ? fs.readdirSync(channelFolder).join(", ") : "",
    cases,
  );
  checkout.buildInstallers({ signed: false });
  expectRefusal(
    "D19 SKIP_WIN_CODESIGN does not allow an unsigned stable installer",
    checkout.assemble([], { out, env: { SKIP_WIN_CODESIGN: "1" } }),
    ["setup-not-signed"],
    cases,
  );
  // The resume of the finding: the installers were built, the source then changed, and the version stayed the same.
  checkout.buildInstallers();
  const oldHead = checkout.head;
  write(path.join(checkout.root, "later.txt"), "a later commit with the same version\n");
  checkout.head = commitAll(checkout.root, "later commit");
  const resumed = checkout.assemble([], { out });
  expectRefusal("D18 installers of the commit before HEAD are refused on a resume", resumed, ["setup-record-mismatch"], cases);
  expectCheck(
    "D18 the refusal names the commit of the installer and HEAD",
    resumed.stderr.includes(oldHead) && resumed.stderr.includes(checkout.head),
    text(resumed),
    cases,
  );
}

/** The beta recovery path (S7, D19): an unsigned beta needs SKIP_WIN_CODESIGN=1 in every step that handles it. */
function runUnsignedBetaCases(checkout, github, cases) {
  const skip = { SKIP_WIN_CODESIGN: "1" };
  checkout.session();
  checkout.buildInstallers({ signed: false });
  expectRefusal("D19 an unsigned beta installer is refused without SKIP_WIN_CODESIGN", checkout.assemble(), ["setup-not-signed"], cases);
  expectRefusal(
    "D19 another value of SKIP_WIN_CODESIGN does not allow an unsigned beta",
    checkout.assemble([], { env: { SKIP_WIN_CODESIGN: "true" } }),
    ["setup-not-signed"],
    cases,
  );
  expectPass("D19 an unsigned beta is assembled while SKIP_WIN_CODESIGN is 1", checkout.assemble([], { env: skip }), cases, "beta recovery path");
  const assembly = JSON.parse(fs.readFileSync(path.join(checkout.dir, "assembly.json"), "utf8"));
  expectCheck(
    "D18 D19 assembly.json records the commit and that the installers are not signed",
    assembly.commit === checkout.head && assembly.signed === false,
    JSON.stringify({ commit: assembly.commit, signed: assembly.signed }),
    cases,
  );
  checkout.signDetached();
  github.reset();
  expectRefusal("G27 an unsigned beta is not drafted without SKIP_WIN_CODESIGN", checkout.apply("draft"), ["assembly-not-signed"], cases);
  expectPass("G27 an unsigned beta is drafted while SKIP_WIN_CODESIGN is 1", checkout.apply("draft", [], skip), cases, "draft created");
}

/** G32: the message for a draft asset with other bytes names an option that the channel accepts. */
function runConflictMessageCases(stable, beta, github, cases) {
  const conflict = (checkout, env = {}) => {
    github.reset();
    checkout.apply("draft", [], env);
    github.update((state) => {
      const asset = state.releases[0].assets.find((entry) => entry.name.endsWith("-win-x64-setup.exe"));
      write(path.join(path.dirname(github.env.BWC_FAKE_GH_STATE), "assets", String(asset.id)), "other bytes");
    });
    return checkout.apply("draft", [], env);
  };
  const stableResult = conflict(stable);
  expectRefusal("G32 a stable draft with other bytes is refused asset-conflict", stableResult, ["asset-conflict"], cases);
  expectCheck(
    "G32 the stable message names --discard-draft --apply and not --replace-assets",
    stableResult.stderr.includes("--discard-draft --apply") && !stableResult.stderr.includes("--replace-assets"),
    stableResult.stderr,
    cases,
  );
  const betaResult = conflict(beta, { SKIP_WIN_CODESIGN: "1" });
  expectCheck(
    "G32 the beta message keeps the --replace-assets advice",
    betaResult.stderr.includes("[asset-conflict]") && betaResult.stderr.includes("--replace-assets"),
    betaResult.stderr,
    cases,
  );
  const plan = stable.script("draft");
  expectCheck(
    "G32 the draft plan says that assets are compared by SHA-256",
    plan.status === 0 && plan.stdout.includes("SHA-256") && !plan.stdout.includes("another size"),
    `exit ${plan.status}: ${plan.stdout.split(/\r?\n/).find((line) => line.includes("upload only")) ?? "no upload line"}`,
    cases,
  );
}

/** G30 and G31: the installer URLs and the target repository. */
function runTargetCases(checkout, github, cases) {
  github.reset();
  const other = ["--repo", "someone/other-repo"];
  for (const name of ["draft", "verify", "publish"]) {
    expectRefusal(`G31 ${name} --repo for another repository is refused for a stable version`, checkout.apply(name, other), ["stable-override"], cases);
  }
  expectRefusal(
    "G31 --discard-draft --repo for another repository is refused for a stable version",
    checkout.apply("draft", ["--discard-draft", ...other]),
    ["stable-override"],
    cases,
  );
  expectCheck("G31 the refused target got no gh call", github.read().calls.length === 0, github.read().calls.join(" | "), cases);

  checkout.buildInstallers();
  fs.rmSync(checkout.inventory, { force: true });
  expectPass(
    "G30 a bundle can be assembled with another download folder",
    checkout.assemble(["--download-base-url", "https://example.invalid/other/v1.0.0"]),
    cases,
    "the assembler takes any https folder",
  );
  checkout.signDetached();
  for (const name of ["draft", "verify", "publish"]) {
    expectRefusal(`G30 ${name} refuses installer URLs outside this release`, checkout.apply(name), ["installer-url-mismatch"], cases);
  }
  expectCheck("G30 the refused bundle got no gh call", github.read().calls.length === 0, github.read().calls.join(" | "), cases);
}

/** D20: a second assembly removes the detached signatures of the first one. */
function runStaleSignatureCases(checkout, github, cases) {
  const ascFiles = () => fs.readdirSync(checkout.dir).filter((name) => name.endsWith(".asc"));
  checkout.buildInstallers();
  checkout.assemble();
  checkout.signDetached();
  write(path.join(checkout.dir, "notes.txt.asc"), "a signature of a file the assembler does not write\n");
  const before = ascFiles().length;
  fs.rmSync(checkout.inventory, { force: true });
  expectPass("D20 the bundle is assembled a second time", checkout.assemble(), cases, "same folder");
  expectCheck(
    "D20 the second assembly leaves only the .asc of a file it did not write",
    before === 10 && ascFiles().join(",") === "notes.txt.asc",
    `before: ${before}, after: ${ascFiles().join(", ")}`,
    cases,
  );
  fs.rmSync(path.join(checkout.dir, "notes.txt.asc"));
  github.reset();
  expectRefusal("D20 the draft waits for new detached signatures", checkout.apply("draft"), ["asset-missing"], cases);
  checkout.signDetached();
}

/** G33: a refused draft or publish leaves no prepared output. */
function runRefusedOutputCases(checkout, github, cases) {
  github.reset();
  const requests = path.join(path.dirname(checkout.dir), "gh-requests");
  const notes = path.join(checkout.dir, "release-notes.md");
  const missing = path.join(checkout.root, "artifacts", "release", "never-assembled", checkout.channel);
  for (const name of ["draft", "publish"]) {
    for (const mode of [[], ["--apply"]]) {
      fs.rmSync(requests, { recursive: true, force: true });
      fs.rmSync(notes, { force: true });
      const label = `${name}${mode.length > 0 ? " --apply" : " dry run"}`;
      const refused = checkout.script(name, [...mode, "--dir", missing]);
      expectCheck(
        `G33 a refused ${label} creates no release folder and writes no request body`,
        refused.status !== 0 && !fs.existsSync(path.dirname(missing)) && !fs.existsSync(requests) && !fs.existsSync(notes),
        text(refused),
        cases,
      );
      fs.rmSync(path.dirname(missing), { recursive: true, force: true });
    }
  }
  const planned = checkout.script("draft");
  expectCheck(
    "G33 a dry run with no refusal writes the bodies that its plan names",
    planned.status === 0 && fs.existsSync(path.join(requests, checkout.channel, "create-draft.json")) && fs.existsSync(notes),
    text(planned),
    cases,
  );
}

/** P11: the lifetime given to release-session.js create is the one that every later step uses. */
function runSessionLimitCases(checkout, github, cases) {
  const file = path.join(checkout.root, "artifacts", "release", "session.json");
  const startedHoursAgo = (hours, fields = {}) => {
    const session = JSON.parse(fs.readFileSync(file, "utf8"));
    write(file, JSON.stringify({ ...session, startedUtc: new Date(Date.now() - hours * 3600 * 1000).toISOString(), ...fields }));
  };
  github.reset();
  const verify = (extra = []) => run("scripts/release-session.js", ["verify", ...checkout.common, ...extra]);
  expectPass("P11 a session with a limit of one hour is created", checkout.session(["--max-age-hours", "1"]), cases, "limit stored");
  startedHoursAgo(2);
  expectRefusal("P11 session verify refuses a session past its own limit", verify(), ["session-expired"], cases);
  expectRefusal("P11 draft refuses a session past its own limit", checkout.apply("draft"), ["session-expired"], cases);
  expectRefusal("P11 a longer --max-age-hours does not extend the session", verify(["--max-age-hours", "20"]), ["session-expired"], cases);
  startedHoursAgo(2, { maxAgeHours: 24 });
  expectRefusal("P11 a shorter --max-age-hours still applies", verify(["--max-age-hours", "1"]), ["session-expired"], cases);
  expectPass("P11 a session inside its limit passes", verify(), cases, "two hours old, limit 24");
  startedHoursAgo(25, { maxAgeHours: "never" });
  expectRefusal("P11 a stored limit that is not a number counts as 24 hours", verify(), ["session-expired"], cases);
}

export function runReleaseFlowCases(temp, cases) {
  const github = createFakeGitHub(path.join(temp, "fake-github"));
  const key = generateKeyPair({ comment: "untrusted comment: BWC selftest flow key" });
  const stable = new ReleaseCheckout(temp, "stable", { version: "0.1.2", key, github });
  const prepared = stable.prepare();
  if (!expectPass("flow: a stable session and a signed bundle are prepared", prepared, cases, "fixture ready")) return;
  runHappyPathCases(stable, github, cases);
  runTagCases(stable, github, cases);
  runAssemblyRecordCases(stable, github, cases);
  const beta = new ReleaseCheckout(temp, "beta", { version: "0.1.2-beta.1", key, github });
  runUnsignedBetaCases(beta, github, cases);
  runConflictMessageCases(stable, beta, github, cases);
  runRefusedOutputCases(stable, github, cases);
  runTargetCases(stable, github, cases);
  runStaleSignatureCases(stable, github, cases);
  runSessionLimitCases(stable, github, cases);
  runSourceRecordCases(stable, cases);
}

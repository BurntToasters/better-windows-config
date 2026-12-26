// A stand-in for gh in the release self-tests. createFakeGitHub (selftest-support.js) loads it into every node process of
// a case. It acts only when the program is named gh, and it answers from a JSON file. It never opens a socket.
const { createHash } = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");

if (/^gh(\.exe)?$/i.test(path.basename(process.execPath))) {
  // Node turned the first argument into a script path, so only its last part is the gh command.
  const args = [path.basename(process.argv[1] ?? ""), ...process.argv.slice(2)];
  if (args[0] === "probe") {
    process.stdout.write("fake-gh\n");
    process.exit(0);
  }
  main(args);
}

function fail(text) {
  process.stderr.write(`${text}\n`);
  process.exit(1);
}

function main(args) {
  const statePath = process.env.BWC_FAKE_GH_STATE;
  const state = JSON.parse(fs.readFileSync(statePath, "utf8"));
  const files = path.join(path.dirname(statePath), "assets");
  let method = "GET";
  let input = null;
  let target = null;
  for (let index = 1; index < args.length; index += 1) {
    const arg = args[index];
    if (arg === "--method") method = args[(index += 1)];
    else if (arg === "--input") input = args[(index += 1)];
    else if (arg === "-H") index += 1;
    else if (!arg.startsWith("--")) target = arg;
  }
  if (args[0] !== "api" || !target) fail(`fake-gh: unexpected command ${args.join(" ")}`);
  const url = new URL(target, "https://api.github.com");
  const repo = url.pathname.match(/^\/repos\/([^/]+\/[^/]+)\/(.*)$/);
  if (!repo) fail(`fake-gh: unexpected path ${url.pathname}`);
  const rest = decodeURIComponent(repo[2]);
  state.calls.push(`${method} ${repo[1]} ${rest}`);
  const save = () => fs.writeFileSync(statePath, `${JSON.stringify(state, null, 2)}\n`);
  const answer = (value) => {
    save();
    process.stdout.write(value === null ? "" : JSON.stringify(value));
    process.exit(0);
  };
  const notFound = () => {
    save();
    fail("gh: Not Found (HTTP 404)");
  };
  const body = () => JSON.parse(fs.readFileSync(input, "utf8"));
  const release = (id) => state.releases.find((entry) => String(entry.id) === String(id));
  let match;

  if (rest === "releases" && method === "GET") answer([state.releases]);
  if (rest === "releases" && method === "POST") {
    const id = (state.nextId += 1);
    const created = { id, assets: [], html_url: `https://github.com/${repo[1]}/releases/${id}`, ...body() };
    state.releases.push(created);
    answer(created);
  }
  if ((match = rest.match(/^releases\/(\d+)$/))) {
    const found = release(match[1]);
    if (!found) notFound();
    if (method === "DELETE") {
      state.releases = state.releases.filter((entry) => entry !== found);
      answer(null);
    }
    if (method === "PATCH") {
      const wasDraft = found.draft;
      Object.assign(found, body());
      const ref = `refs/tags/${found.tag_name}`;
      // GitHub creates the tag at the target commit when a draft is published, and leaves an existing tag alone.
      if (wasDraft && !found.draft && !state.refs.some((entry) => entry.ref === ref) && state.tagOnPublish !== "none") {
        const sha = state.tagOnPublish === "target" ? found.target_commitish : state.tagOnPublish;
        state.refs.push({ ref, object: { type: "commit", sha } });
      }
    }
    answer(found);
  }
  if ((match = rest.match(/^releases\/(\d+)\/assets$/)) && method === "POST" && url.hostname === "uploads.github.com") {
    const id = (state.nextId += 1);
    const bytes = fs.readFileSync(input);
    fs.mkdirSync(files, { recursive: true });
    fs.writeFileSync(path.join(files, String(id)), bytes);
    const digest = `sha256:${createHash("sha256").update(bytes).digest("hex")}`;
    const asset = { id, name: url.searchParams.get("name"), size: bytes.length, state: "uploaded", digest };
    release(match[1]).assets.push(asset);
    answer(asset);
  }
  if ((match = rest.match(/^releases\/assets\/(\d+)$/))) {
    if (method === "DELETE") {
      for (const entry of state.releases) entry.assets = entry.assets.filter((asset) => String(asset.id) !== match[1]);
      answer(null);
    }
    save();
    fs.writeSync(1, fs.readFileSync(path.join(files, match[1])));
    process.exit(0);
  }
  if ((match = rest.match(/^git\/matching-refs\/(.+)$/))) {
    if (state.failRefs) {
      save();
      fail("gh: Server Error (HTTP 500)");
    }
    answer(state.refs.filter((entry) => entry.ref.startsWith(`refs/${match[1]}`)));
  }
  if ((match = rest.match(/^git\/tags\/([0-9a-f]+)$/))) answer(state.tags[match[1]] ?? notFound());
  notFound();
}

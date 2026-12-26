/** The options that name a publish folder. scripts/dotnet-build.js and scripts/run-app.js take them. */
export const PUBLISH_RIDS = ["win-x64", "win-arm64"];
export const PUBLISH_FLAVORS = ["ship", "e2e"];

/**
 * Reads --rid or --flavor at args[index] into options, as "--rid win-x64" or as "--rid=win-x64". Returns the index of the
 * last argument it used, or -1 when the argument is another one.
 */
export function readPublishArg(args, index, options) {
  const match = /^--(rid|flavor)(=[\s\S]*)?$/.exec(args[index]);
  if (match === null) {
    return -1;
  }
  const [, name, joined] = match;
  const value = joined === undefined ? args[index + 1] : joined.slice(1);
  if (value === undefined || joined === "=") {
    throw new Error(`--${name} requires a value`);
  }
  options[name] = value;
  return joined === undefined ? index + 1 : index;
}

/** Throws when --rid or --flavor names nothing that is published. */
export function validatePublishArgs(options) {
  if (!PUBLISH_RIDS.includes(options.rid)) {
    throw new Error(`--rid must be one of ${PUBLISH_RIDS.join(", ")}; received ${options.rid ?? "(none)"}`);
  }
  if (!PUBLISH_FLAVORS.includes(options.flavor)) {
    throw new Error(`--flavor must be one of ${PUBLISH_FLAVORS.join(", ")}; received ${options.flavor}`);
  }
}

# Publish flavor isolation failure modes

The Registry Editor, Group Policy Editor and Services apphosts select different embedded manifests for ship and E2E
builds. Their manifest outputs and apphosts must stay isolated even when the flavors build at the same time or
alternate without cleaning the project tree. Shared product dependencies, Hub and updater outputs must stay isolated
as well because both flavors compile through those projects.

## Ways flavor isolation can fail

- An E2E apphost can be written after a ship build records the shared flavor stamp. The next serial ship publish then
  reuses the E2E apphost even though the stamp says `ship`. The current tree has this state: the apphost timestamp is
  newer than `bwc-flavor.txt`, and the failed ship artifact reports `BwcGpedit.exe` as `asInvoker`.
- Separating only the apphost intermediate leaves the shared `bin` output able to receive the other flavor's host
  before Publish copies it to the destination.
- Separating the apphost but leaving the merged `Manifests` folder shared lets simultaneous builds pair one flavor's
  manifest with the other flavor's host.
- Cleaning the old shared `obj` or `bin` tree during a new flavor build can destroy a still-running flavor's input.
  Legacy shared outputs must not be used or removed as part of the new isolated build paths.
- A clean flavor-specific root can fail its first restore if `project.assets.json` remains at the old path or is not
  generated where PackageReference resolution expects it.
- The license generator can continue reading the old `obj/project.assets.json` after app restores move under each
  flavor root.
- Stale-output cleanup can continue scanning only the legacy path, or can delete another flavor's active R2R/copy-local
  outputs.
- Project output path changes can leave publish scripts or E2E scripts reading a legacy `bin` folder.
- The ship app manifest can regress to `asInvoker`, the E2E app manifest can regress to an elevated level, or the Hub
  and updater manifests can change while fixing the manifest-bearing apphosts.
- An alternating sequence can pass only on its first build and reuse a bad cached host on later builds.
- A publish can read a mixed dependency graph even when each exe head has its own `obj` and `bin` roots. Shared
  libraries (including `Bwc.UI` and `Bwc.Core`) compile into the same output folders, so simultaneous ship and E2E
  builds can copy a library with the other flavor's metadata or compile symbols into either publish.
- `Bwc.Hub` and the NativeAOT `Bwc.Update` project can race with an app publish through shared dependencies even though
  their destinations differ. The updater's intermediate manifest stamp and file list must be flavor-specific too.
- A cleanup helper can remove legacy output or the other flavor's R2R/copy-local files if its selected root is not
  passed through to every path calculation. Old `obj/<platform>` and `bin/<platform>` data is evidence to preserve,
  not a cache to migrate or clean.
- Notice generation can silently combine shared `obj/project.assets.json` with one flavor's app assets after all
  product restores move under `obj/<flavor>`.
- A regression check can report a false pass if it runs the two builds serially, checks only the executable manifest,
  or records hashes without verifying each publish's embedded flavor metadata.

## Regression proof

No gate step runs this check, because it publishes both flavors several times. Run it, also with `--concurrent`, after a
change to the output folders in `Directory.Build.props`, to `scripts/dotnet-build.js` or to a manifest, and before a
release that has such a change.

The default `node scripts/check-publish-flavor-isolation.js --rid win-x64` run publishes E2E, ship, E2E, then ship
without deleting pre-existing `obj` or `bin` data. After each publish, it inspects every executable's embedded manifest,
all managed assembly flavor metadata, and the NativeAOT updater marker. It records the output executable hashes and
proves the legacy shared apphost/stamp were unchanged. Repeat with `win-arm64` when that RID is available.

`node scripts/check-publish-flavor-isolation.js --rid win-x64 --concurrent` is the race regression. It launches the
ship and E2E publish commands together, then checks both complete publish folders independently. Its JSON artifact
records both exit codes, hashes for every output executable, the requested manifest levels and flavor metadata for
each folder, plus the legacy apphost/stamp fingerprints. The concurrent mode is optional; the default alternating
serial run remains unchanged. This check writes only to its two flavor-specific publish destinations and build
artifacts; it does not run the installer or launch a GUI.

Before changing the product output roots, the concurrent proof reproduced the collision: both publishes exited 1.
E2E failed with CS2012 opening `src/Bwc.Core/obj/x64/Release/net10.0-windows/Bwc.Core.dll` for writing while ship
was copying that same shared output; ship also reported a locked-file retry warning. After the root change, the same
command passed and wrote the current green artifact at `artifacts/build/flavor-concurrent-win-x64.json`.

The x64 sequence passed on 2026-11-28. `artifacts/build/flavor-isolation-win-x64.json` records all four publish results,
the embedded manifest checks and executable hashes, and confirms the legacy shared apphosts were unchanged. The ARM64
sequence remains a separate run.

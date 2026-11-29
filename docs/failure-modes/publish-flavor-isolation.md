# Publish flavor isolation failure modes

The Registry Editor and Group Policy Editor select different embedded manifests for ship and E2E builds. Their
manifest outputs and apphosts must stay isolated even when the flavors build at the same time or alternate without
cleaning the project tree.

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
  and updater manifests can change while fixing the two apphosts.
- An alternating sequence can pass only on its first build and reuse a bad cached host on later builds.

## Regression proof

Without deleting pre-existing `obj` or `bin` data, publish E2E, ship, E2E, then ship for win-x64. After each publish,
inspect the embedded manifests in all published executables and require the selected heads to be `asInvoker` for E2E
and `highestAvailable` for ship; Hub and updater remain `asInvoker`. Record the result in a JSON artifact with hashes
of the four output executables and the untouched legacy apphost. Repeat the same sequence with `win-arm64` when that
RID is available.

The x64 sequence passed on 2026-11-28. `artifacts/build/flavor-isolation-win-x64.json` records all four publish results,
the embedded manifest checks and executable hashes, and confirms the legacy shared apphosts were unchanged. The ARM64
sequence remains a separate run.

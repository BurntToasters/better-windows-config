# Services Properties: Dependencies failure modes

| Case | Failure | Required behavior | Evidence |
| --- | --- | --- | --- |
| DP-01 | The service has no dependencies in one or both directions. | Show the localized `<No Dependencies>` empty text for each empty tree and leave the page navigable. | Fake E2E checks the empty state and both DenseTree controls. |
| DP-02 | A service has one or more transitive dependencies or dependents. | Display direct nodes first, load descendants on expansion, cache the result, and keep each tree rooted at the captured service. | Fake E2E expands both trees and checks names/row counts and lazy load evidence. |
| DP-03 | A direct or expanded child configuration/dependent query fails. | Keep the tree stable, show an owned error, do not install a partial child list, and allow later page navigation. | Fake E2E fails the second direct configuration read and checks no partial nodes, continued navigation, and no writes. |
| DP-04 | Dependencies is shown for an explicitly read-only remote target. | Keep both trees available for inspection, with no editing or write path. | Remote-mode E2E is supplied when the V8 remote target is integrated. |
| DP-05 | A direct dependency read fails while the Dependencies page is inactive. | Do not query dependency data or show an error before the page is activated; when opened, show the owned error without installing partial nodes and keep navigation usable. | Fake E2E checks the journal before page selection, then verifies the owned error and atomic tree state. |
| DP-06 | The Dependencies overview is longer than one line at the desktop DPI. | Wrap the complete overview and keep the empty-state text and trees below its reserved height. | Fake E2E checks the overview and next-control bounds and saves a settled screenshot at the desktop DPI. |

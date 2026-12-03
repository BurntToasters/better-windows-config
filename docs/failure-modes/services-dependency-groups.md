# Services dependency load-order groups

| Case | Failure | Required behavior | Evidence |
| --- | --- | --- | --- |
| V7-01 | A service's `lpDependencies` contains a load-order group identifier such as `+NetworkProvider`, either directly or while expanding a prerequisite. Treating it as a service name sends it to `QueryServiceConfig`; that lookup fails with service-not-found and can hide valid sibling dependencies. | Preserve the dependency's order and full `+`-prefixed identifier as a visible, non-expandable leaf. Never query a group identifier as a service, enumerate its members, or change SCM state. Continue to show ordinary service siblings and their normal lazy expansion and error behavior. | Fake GUI E2E seeds a direct group and sibling plus a nested group and sibling, verifies row order and leaf state, checks the journal has no `QueryServiceConfig` for either group and no writes, then dismisses Properties with Cancel. |

## Source semantics

Microsoft documents [`QUERY_SERVICE_CONFIGW.lpDependencies`](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/ns-winsvc-query_service_configw) as a multi-string containing service names or load-order group names. A group name begins with `SC_GROUP_IDENTIFIER` (`+`) so it can be distinguished from a service name. This UI displays the identifier as a leaf; it does not enumerate group membership.

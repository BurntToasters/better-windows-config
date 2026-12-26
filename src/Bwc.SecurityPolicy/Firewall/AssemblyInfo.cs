using System.Runtime.CompilerServices;

// The engine tests replace the native firewall store (NetSecuritySession) with an in-memory one.
[assembly: InternalsVisibleTo("Bwc.E2E")]

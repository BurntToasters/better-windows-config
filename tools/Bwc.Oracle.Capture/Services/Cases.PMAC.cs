namespace Bwc.Oracle.Capture.Services;

internal static class ServicesCasesPMAC
{
    internal static readonly string[] ListCases =
    [
        "P/PageLayouts: generic read-only page observation; record fixed allowlisted tab/control labels and active control structure, including whether the exact four classic pages appear; no fixture effect is measured",
        "M/StartFailure: UNMEASURED; an already-open MMC dialog may be recorded, but no service start or failure is triggered",
        "M/Timeout: UNMEASURED; no hung service is created and no wait or process is forced",
        "M/Dependents: UNMEASURED; no removal is attempted against a running parent or dependent",
        "M/AccessDenied: UNMEASURED; no ACL or account rights are changed to produce a denial",
        "A/ApplyFlows: UNMEASURED; an already-open MMC dialog may be recorded, but no service configuration is changed or applied",
        "C/ConnectDialog: UNMEASURED; an already-open dialog may be observed with values withheld; no target, credentials, or network connection is accepted",
    ];

    internal static readonly string[] UnmeasuredGroups = ["M", "A", "C"];
}

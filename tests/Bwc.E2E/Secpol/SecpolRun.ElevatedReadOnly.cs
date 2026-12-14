using Bwc.E2E.Controls;
using Bwc.E2E.Harness;

namespace Bwc.E2E.Secpol;

internal sealed partial class SecpolRun
{
    internal static SecpolRun OpenShipping(string exePath, string dataRoot)
    {
        ControlTestSupport.PrepareDpi();
        E2EConfig config = GuiGate.Config;
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
        };
        var session = new AppSession(config, exePath, environment: environment);
        var run = new SecpolRun(session);
        try
        {
            _ = session.WaitForElement(RootId, TimeSpan.FromSeconds(20));
            _ = session.WaitForElement(TreeId, TimeSpan.FromSeconds(5));
            _ = session.WaitForElement(ListId, TimeSpan.FromSeconds(5));
            return run;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    internal bool OpenLockoutPolicy()
    {
        return SelectTreeItem("Account Policies")
            && WaitForRows(["Password Policy", "Account Lockout Policy"], TimeSpan.FromSeconds(8))
            && ActivateListRow("Account Lockout Policy")
            && WaitForPageTitle("Account Lockout Policy", TimeSpan.FromSeconds(10));
    }

    internal bool OpenPasswordPolicyFromTree()
    {
        return SelectTreeItem("Account Policies")
            && WaitForRows(["Password Policy", "Account Lockout Policy"], TimeSpan.FromSeconds(8))
            && ActivateListRow("Password Policy")
            && WaitForPageTitle("Password Policy", TimeSpan.FromSeconds(10));
    }
}

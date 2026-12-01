using System.Security.Principal;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Scm.Tests;

/// <summary>
/// Runs the shared SCM contract against services owned by the elevated fixture. The inherited
/// contract is deliberately identical to the fake-backed contract suite.
/// </summary>
[TestClass]
[DoNotParallelize]
[TestCategory("Elevated")]
[TestCategory("E2EOnly")]
public sealed class RealScmContractTests : ScmContractTests
{
    [TestInitialize]
    public void RequireE2EFlavorAndElevation()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        if (!principal.IsInRole(WindowsBuiltInRole.Administrator))
        {
            Assert.Fail("The real SCM fixture requires the elevated E2E runner. No SCM operation was issued.");
        }
    }

    protected override IScmContractFixture CreateFixture() =>
        RealScmSandbox.Create(GuiGate.Config.RunId, GuiGate.Config.Rid);
}

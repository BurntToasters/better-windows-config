using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Core.Tests;

/// <summary>
/// Pins the tool registry and the AppUserModelIDs the exe heads and the installer shortcuts share
/// (docs/failure-modes/gpedit-scaffold.md: Hub row order, Missing AUMID).
/// </summary>
[TestClass]
public sealed class ToolCatalogTests
{
    [TestMethod]
    public void Tools_AreInCatalogOrder()
    {
        string[] ids = ToolCatalog.Tools.Select(tool => tool.Id).ToArray();

        CollectionAssert.AreEqual(new[] { "regedit", "gpedit", "services", "secpol", "taskschd" }, ids);
    }

    [TestMethod]
    public void Gpedit_HasTheFixedIdentity()
    {
        ToolCatalog.Tool tool = ToolCatalog.Tools.Single(entry => entry.Id == "gpedit");

        Assert.AreEqual("Local Group Policy Editor", tool.DisplayName);
        Assert.AreEqual("BwcGpedit.exe", tool.ExeName);
        Assert.AreEqual("Browse and edit local group policy.", tool.Description);
        Assert.AreEqual("BetterWindowsConfig.Gpedit", AppIdentity.GpeditAppUserModelId);
    }

    [TestMethod]
    public void Services_HasTheFixedIdentity()
    {
        ToolCatalog.Tool tool = ToolCatalog.Tools.Single(entry => entry.Id == "services");

        Assert.AreEqual("Services", tool.DisplayName);
        Assert.AreEqual("BwcServices.exe", tool.ExeName);
        Assert.AreEqual("Manage Windows services.", tool.Description);
        Assert.AreEqual("bwc-services.ico", tool.IconFile);
        Assert.AreEqual("BetterWindowsConfig.Services", AppIdentity.ServicesAppUserModelId);
    }

    [TestMethod]
    public void Secpol_HasTheFixedIdentity()
    {
        ToolCatalog.Tool tool = ToolCatalog.Tools.Single(entry => entry.Id == "secpol");

        Assert.AreEqual("Local Security Policy", tool.DisplayName);
        Assert.AreEqual("BwcSecpol.exe", tool.ExeName);
        Assert.AreEqual("View and edit local security policy.", tool.Description);
        Assert.AreEqual("bwc-secpol.ico", tool.IconFile);
        Assert.AreEqual("BetterWindowsConfig.Secpol", AppIdentity.SecpolAppUserModelId);
    }

    [TestMethod]
    public void Tools_HaveDistinctIdsExeNamesAndAppUserModelIds()
    {
        Assert.AreEqual(ToolCatalog.Tools.Count, ToolCatalog.Tools.Select(tool => tool.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.AreEqual(
            ToolCatalog.Tools.Count,
            ToolCatalog.Tools.Select(tool => tool.ExeName).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        string[] aumids =
        {
            AppIdentity.HubAppUserModelId,
            AppIdentity.RegeditAppUserModelId,
            AppIdentity.GpeditAppUserModelId,
            AppIdentity.ServicesAppUserModelId,
            AppIdentity.SecpolAppUserModelId,
            AppIdentity.TaskschdAppUserModelId,
        };
        Assert.AreEqual(aumids.Length, aumids.Distinct(StringComparer.Ordinal).Count());
    }
}

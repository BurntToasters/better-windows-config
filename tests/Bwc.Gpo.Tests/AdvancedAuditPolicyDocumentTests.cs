using System.Text;
using Bwc.Gpo.AuditPolicies;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Gpo.Tests;

[TestClass]
public sealed class AdvancedAuditPolicyDocumentTests
{
    private const string Header = "Machine Name,Policy Target,Subcategory,Subcategory GUID,Inclusion Setting,Exclusion Setting,Setting Value";

    private static byte[] Csv(string machineField, AdvancedAuditSettingKey key, string inclusion, string value) =>
        Encoding.UTF8.GetBytes(Header + "\r\n" + machineField + ",System," + key.DisplayName + "," + key.SubcategoryGuid + "," + inclusion + ",," + value + "\r\n");

    [TestMethod]
    public void SetSystem_KeepsANonAsciiMachineName()
    {
        var key = AdvancedAuditSettingKey.SupportedSystemSettings[0];
        var document = AdvancedAuditPolicyDocument.Parse(Csv("Zoé", key, "Success", "1"));

        document.SetSystem(key, new AdvancedAuditSystemValue(AdvancedAuditSystemSetting.Failure));
        var reread = AdvancedAuditPolicyDocument.Parse(document.ToBytes());

        Assert.IsTrue(reread.RawRows[0].StartsWith("Zoé,", StringComparison.Ordinal), reread.RawRows[0]);
        var entry = reread.ReadEntries(null).Single(candidate => candidate.Key.EntryId == key.EntryId);
        Assert.IsInstanceOfType<AdvancedAuditSystemValue>(entry.Value);
        Assert.AreEqual(AdvancedAuditSystemSetting.Failure, ((AdvancedAuditSystemValue)entry.Value).Setting);
    }

    [TestMethod]
    public void SetSystem_QuotesAMachineNameThatStartsWithACommentCharacter()
    {
        var key = AdvancedAuditSettingKey.SupportedSystemSettings[0];
        var document = AdvancedAuditPolicyDocument.Parse(Csv("\"#PC\"", key, "Success", "1"));

        document.SetSystem(key, new AdvancedAuditSystemValue(AdvancedAuditSystemSetting.Failure));
        var reread = AdvancedAuditPolicyDocument.Parse(document.ToBytes());

        var entry = reread.ReadEntries(null).Single(candidate => candidate.Key.EntryId == key.EntryId);
        Assert.IsInstanceOfType<AdvancedAuditSystemValue>(entry.Value, "an unquoted '#' row would be read as a comment");
        Assert.AreEqual(AdvancedAuditSystemSetting.Failure, ((AdvancedAuditSystemValue)entry.Value).Setting);
    }
}

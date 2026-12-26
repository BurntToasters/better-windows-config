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
        var entry = reread.ReadEntries().Single(candidate => candidate.Key.EntryId == key.EntryId);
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

        var entry = reread.ReadEntries().Single(candidate => candidate.Key.EntryId == key.EntryId);
        Assert.IsInstanceOfType<AdvancedAuditSystemValue>(entry.Value, "an unquoted '#' row would be read as a comment");
        Assert.AreEqual(AdvancedAuditSystemSetting.Failure, ((AdvancedAuditSystemValue)entry.Value).Setting);
    }

    private const string Lockout = "{0CCE9217-69AE-11D9-BED3-505054503030}";

    // The header, target, name and inclusion text as a Windows in another language could write them.
    private const string TranslatedHeader = "Computername,Richtlinienziel,Unterkategorie,GUID,Einschluss,Ausschluss,Wert";
    private const string TranslatedRow = ",Système,Kontosperrung überwachen,{0cce9217-69ae-11d9-bed3-505054503030},Erfolg,,1";

    private const string ConditionalSacl = "S:(XU;SA;FA;;;WD;(@USER.Team Any_of {\"HR\",\"IT\"}))";

    private static byte[] Utf8(params string[] lines) => Encoding.UTF8.GetBytes(string.Join("\r\n", lines) + "\r\n");

    private static byte[] Utf16(params string[] lines) =>
        [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(string.Join("\r\n", lines) + "\r\n")];

    private static AdvancedAuditEntry Entry(AdvancedAuditPolicyDocument document, AdvancedAuditSettingKey key) =>
        document.ReadEntries().Single(candidate => candidate.Key.EntryId == key.EntryId);

    private static AdvancedAuditSystemSetting? Setting(AdvancedAuditPolicyDocument document, AdvancedAuditSettingKey key) =>
        (Entry(document, key).Value as AdvancedAuditSystemValue)?.Setting;

    // F3, F3a
    [TestMethod]
    [DataRow("No Auditing", "0", AdvancedAuditSystemSetting.None, DisplayName = "0 from classic")]
    [DataRow("Not Specified", "0", AdvancedAuditSystemSetting.None, DisplayName = "0 from BWC 0.4.1")]
    [DataRow("No Auditing", "4", AdvancedAuditSystemSetting.Unchanged, DisplayName = "4 from BWC 0.4.1")]
    public void Read_GivesTheMeaningThatClassicShows(string inclusion, string number, AdvancedAuditSystemSetting expected)
    {
        var key = AdvancedAuditSettingKey.System(Lockout);
        var document = AdvancedAuditPolicyDocument.Parse(Csv("PC", key, inclusion, number));

        Assert.IsTrue(Entry(document, key).OverridePresent);
        Assert.AreEqual(expected, Setting(document, key));
    }

    // F3a
    [TestMethod]
    public void SetSystem_NoAuditing_WritesTheRowThatClassicWrites()
    {
        var key = AdvancedAuditSettingKey.System(Lockout);
        var document = AdvancedAuditPolicyDocument.CreateEmpty();

        document.SetSystem(key, new AdvancedAuditSystemValue(AdvancedAuditSystemSetting.None));

        StringAssert.EndsWith(document.RawRows.Single(), ",System,Account Lockout," + Lockout + ",No Auditing,,0");
    }

    // F3b
    [TestMethod]
    public void SetSystem_NotConfigured_IsRefused()
    {
        var key = AdvancedAuditSettingKey.System(Lockout);
        var document = AdvancedAuditPolicyDocument.Parse(Csv("PC", key, "Success", "1"));

        Assert.ThrowsExactly<ArgumentException>(
            () => document.SetSystem(key, new AdvancedAuditSystemValue(AdvancedAuditSystemSetting.Unchanged)));
        Assert.IsFalse(document.HasChanges);
    }

    // F5b
    [TestMethod]
    public void ATranslatedFile_IsReadAndEditedInPlace()
    {
        var key = AdvancedAuditSettingKey.System(Lockout);
        var document = AdvancedAuditPolicyDocument.Parse(Utf8(TranslatedHeader, TranslatedRow));
        Assert.AreEqual(AdvancedAuditSystemSetting.Success, Setting(document, key));

        document.SetSystem(key, new AdvancedAuditSystemValue(AdvancedAuditSystemSetting.SuccessAndFailure));

        CollectionAssert.AreEqual(
            Utf8(TranslatedHeader, ",Système,Kontosperrung überwachen,{0cce9217-69ae-11d9-bed3-505054503030},Success and Failure,,3"),
            document.ToBytes());
        Assert.AreEqual(AdvancedAuditSystemSetting.SuccessAndFailure, Setting(AdvancedAuditPolicyDocument.Parse(document.ToBytes()), key));
    }

    // F5b, F8
    [TestMethod]
    public void ARowOfOneUser_IsNotTheSystemSetting()
    {
        var key = AdvancedAuditSettingKey.System(Lockout);
        const string userRow = "PC,S-1-5-21-1-2-3-1001,Account Lockout," + Lockout + ",Success,Failure,9";
        var document = AdvancedAuditPolicyDocument.Parse(Utf8(Header, userRow));
        Assert.IsFalse(Entry(document, key).OverridePresent);

        document.SetSystem(key, new AdvancedAuditSystemValue(AdvancedAuditSystemSetting.Failure));

        Assert.AreEqual(userRow, document.RawRows[0]);
        Assert.HasCount(2, document.RawRows);
    }

    // F6
    [TestMethod]
    [DataRow("PC,System,Account Lockout," + Lockout + ",Success,,1", DisplayName = "a setting row in place of the header")]
    [DataRow("Machine Name,Policy Target,Subcategory", DisplayName = "three columns")]
    public void AFileWithoutAHeader_IsRefused(string firstLine) =>
        Assert.ThrowsExactly<AdvancedAuditPolicyFormatException>(() => AdvancedAuditPolicyDocument.Parse(Utf8(firstLine)));

    // F6a, F18
    [TestMethod]
    public void AUtf16FileWithAConditionalGlobalSacl_IsReadAndKeepsItsEncoding()
    {
        var key = AdvancedAuditSettingKey.System(Lockout);
        const string saclRow = ",,FileGlobalSacl,,,," + ConditionalSacl;
        var bytes = Utf16(TranslatedHeader, TranslatedRow, saclRow);
        var document = AdvancedAuditPolicyDocument.Parse(bytes);

        var sacl = Entry(document, AdvancedAuditSettingKey.FileGlobalSacl);
        Assert.AreEqual(AdvancedAuditReadStatus.Read, sacl.ReadStatus, sacl.Error?.Message);
        Assert.AreEqual(ConditionalSacl, ((AdvancedAuditSddlValue)sacl.Value!).Sddl);
        Assert.IsFalse(document.HasChanges);
        CollectionAssert.AreEqual(bytes, document.ToBytes());

        document.SetSystem(key, new AdvancedAuditSystemValue(AdvancedAuditSystemSetting.None));

        CollectionAssert.AreEqual(
            Utf16(TranslatedHeader, ",Système,Kontosperrung überwachen,{0cce9217-69ae-11d9-bed3-505054503030},No Auditing,,0", saclRow),
            document.ToBytes());
    }

    // F6a
    [TestMethod]
    public void AConditionalGlobalSacl_IsWrittenAsPlainTextAndReadBack()
    {
        var document = AdvancedAuditPolicyDocument.CreateEmpty();
        document.SetSddl(AdvancedAuditSettingKey.RegistryGlobalSacl, new AdvancedAuditSddlValue(ConditionalSacl));

        StringAssert.EndsWith(document.RawRows.Single(), ",,RegistryGlobalSacl,,,," + ConditionalSacl);
        var reread = Entry(AdvancedAuditPolicyDocument.Parse(document.ToBytes()), AdvancedAuditSettingKey.RegistryGlobalSacl);
        Assert.AreEqual(ConditionalSacl, (reread.Value as AdvancedAuditSddlValue)?.Sddl, reread.Error?.Message);
    }

    // F6a
    [TestMethod]
    public void AQuotedGlobalSaclFromAnOlderVersion_IsStillRead()
    {
        var quoted = "\"" + ConditionalSacl.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        var document = AdvancedAuditPolicyDocument.Parse(Utf8(Header, "PC,,FileGlobalSacl,,,," + quoted));

        var entry = Entry(document, AdvancedAuditSettingKey.FileGlobalSacl);
        Assert.AreEqual(ConditionalSacl, (entry.Value as AdvancedAuditSddlValue)?.Sddl, entry.Error?.Message);
    }

    // F6a
    [TestMethod]
    public void OtherUtf16Forms_AreRefused()
    {
        var marked = Utf16(Header);
        byte[][] refused =
        [
            marked[2..],
            [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(Header + "\r\n")],
            marked[..^1],
            [.. marked, 0x00, 0xD8, 0x0D, 0x00, 0x0A, 0x00],
        ];
        foreach (var bytes in refused)
        {
            Assert.ThrowsExactly<AdvancedAuditPolicyFormatException>(() => AdvancedAuditPolicyDocument.Parse(bytes));
        }
    }
}

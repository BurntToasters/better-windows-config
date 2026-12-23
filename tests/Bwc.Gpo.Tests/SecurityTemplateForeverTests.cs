using System.Text;
using Bwc.Gpo.SecurityTemplates;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Gpo.Tests;

[TestClass]
public sealed class SecurityTemplateForeverTests
{
    private static byte[] Template(params string[] systemAccessLines)
    {
        var text = "[Unicode]\r\nUnicode=yes\r\n[Version]\r\nsignature=\"$CHICAGO$\"\r\nRevision=1\r\n[System Access]\r\n" +
            string.Concat(systemAccessLines.Select(line => line + "\r\n"));
        return [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)];
    }

    [TestMethod]
    [DataRow("MaximumPasswordAge")]
    [DataRow("LockoutDuration")]
    public void MinusOne_IsTheForeverValue_ForTheTwoAccountKeys(string nativeName)
    {
        var document = SecurityTemplateDocument.Parse(Template(nativeName + " = -1"));

        var entry = document.ReadEntry(SecurityTemplateSettingKey.SystemAccess(nativeName));

        Assert.AreEqual(SecurityTemplateReadStatus.Read, entry.ReadStatus);
        Assert.IsInstanceOfType<SecurityTemplateForeverValue>(entry.Value);
    }

    [TestMethod]
    public void MinusOne_StaysMalformedForOtherKeys()
    {
        var document = SecurityTemplateDocument.Parse(Template("LockoutBadCount = -1"));

        var entry = document.ReadEntry(SecurityTemplateSettingKey.SystemAccess("LockoutBadCount"));

        Assert.AreEqual(SecurityTemplateReadStatus.Unsupported, entry.ReadStatus);
        Assert.IsNull(entry.Value);
    }

    [TestMethod]
    public void ZeroStillParsesAsTheInteger_AndTheMaximumDwordIsNotForever()
    {
        var zero = SecurityTemplateDocument.Parse(Template("MaximumPasswordAge = 0")).ReadEntry(SecurityTemplateSettingKey.SystemAccess("MaximumPasswordAge"));
        Assert.IsInstanceOfType<SecurityTemplateIntegerValue>(zero.Value);
        Assert.AreEqual(0UL, ((SecurityTemplateIntegerValue)zero.Value).Value);

        var maximum = SecurityTemplateDocument.Parse(Template("LockoutDuration = 4294967295")).ReadEntry(SecurityTemplateSettingKey.SystemAccess("LockoutDuration"));
        Assert.IsInstanceOfType<SecurityTemplateIntegerValue>(maximum.Value);
        Assert.AreEqual(4294967295UL, ((SecurityTemplateIntegerValue)maximum.Value).Value);
    }

    [TestMethod]
    public void Forever_WritesMinusOne_AndReadsBackAsForever()
    {
        var key = SecurityTemplateSettingKey.SystemAccess("MaximumPasswordAge");
        var document = SecurityTemplateDocument.Parse(Template("MaximumPasswordAge = 0"));

        document.Set(key, new SecurityTemplateForeverValue());
        var reread = SecurityTemplateDocument.Parse(document.ToBytes());

        Assert.IsInstanceOfType<SecurityTemplateForeverValue>(reread.ReadEntry(key).Value);
    }

    [TestMethod]
    public void Forever_IsRefusedForAKeyThatDoesNotAcceptIt_AndChangesNothing()
    {
        var document = SecurityTemplateDocument.Parse(Template("PasswordHistorySize = 1"));

        Assert.ThrowsExactly<ArgumentException>(() => document.Set(SecurityTemplateSettingKey.SystemAccess("PasswordHistorySize"), new SecurityTemplateForeverValue()));
        Assert.ThrowsExactly<ArgumentException>(() => document.Set(SecurityTemplateSettingKey.SystemAccess("LockoutBadCount"), new SecurityTemplateForeverValue()));
        Assert.IsFalse(document.HasChanges);
    }

    [TestMethod]
    public void Forever_IsEqualToAnExistingMinusOne_AndNotToZero()
    {
        var key = SecurityTemplateSettingKey.SystemAccess("LockoutDuration");
        var forever = SecurityTemplateDocument.Parse(Template("LockoutDuration = -1"));
        forever.Set(key, new SecurityTemplateForeverValue());
        Assert.IsFalse(forever.HasChanges, "a forever value that is already -1 is a no-op");

        var zero = SecurityTemplateDocument.Parse(Template("LockoutDuration = 0"));
        zero.Set(key, new SecurityTemplateForeverValue());
        Assert.IsTrue(zero.HasChanges, "0 is not forever, so writing forever changes the file");
    }
}

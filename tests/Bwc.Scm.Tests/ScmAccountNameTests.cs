using Bwc.Scm.Native;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Scm.Tests;

[TestClass]
public sealed class ScmAccountNameTests
{
    [TestMethod]
    public void LeadingLocalMachinePrefix_ResolvesToMachineNameBeforeLookup()
    {
        Assert.AreEqual(@"HOST\user", ScmAccountNames.ResolveLookupName(@".\user", "HOST"));
        Assert.AreEqual(@"HOST\Service Account", ScmAccountNames.ResolveLookupName(@".\Service Account", "HOST"));
    }

    [TestMethod]
    public void OtherAccountSpellingsReachLookupUnchanged()
    {
        Assert.AreEqual(@"DOMAIN\user", ScmAccountNames.ResolveLookupName(@"DOMAIN\user", "HOST"));
        Assert.AreEqual(
            @"NT AUTHORITY\LocalService",
            ScmAccountNames.ResolveLookupName(@"NT AUTHORITY\LocalService", "HOST"));
        Assert.AreEqual("user", ScmAccountNames.ResolveLookupName("user", "HOST"));
        Assert.AreEqual(@"..\user", ScmAccountNames.ResolveLookupName(@"..\user", "HOST"));
        Assert.AreEqual(@"user\.\name", ScmAccountNames.ResolveLookupName(@"user\.\name", "HOST"));
    }
}

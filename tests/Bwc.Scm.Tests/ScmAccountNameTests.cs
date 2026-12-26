using System.Security.Principal;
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

    [TestMethod]
    public void LocalPrefixWithoutAMachineName_LeavesTheBareNameForTheAskedComputer()
    {
        Assert.AreEqual("user", ScmAccountNames.ResolveLookupName(@".\user", machineName: null));
    }

    [TestMethod]
    [DataRow(@"HOST\Guest", @".\Guest")]
    [DataRow(@".\guest", @"host\Guest")]
    [DataRow(@".\LocalSystem", "LocalSystem")]
    [DataRow(@"HOST\LocalSystem", "LocalSystem")]
    [DataRow(@"DOMAIN\user", @"domain\USER")]
    public void OtherSpellingOfTheSameAccount_NeedsNoLookupOfUnknownNames(string requested, string stored)
    {
        Assert.IsTrue(ScmAccountNames.IsSameAccount(requested, stored, "HOST", _ => null));
    }

    [TestMethod]
    public void EqualNames_AreNotLookedUp()
    {
        Assert.IsTrue(ScmAccountNames.IsSameAccount(@"HOST\Guest", @".\Guest", "HOST", Refuse));

        static string? Refuse(string name) => throw new InvalidOperationException("The lookup is not needed for " + name);
    }

    [TestMethod]
    public void DifferentText_IsDecidedBySid()
    {
        Assert.IsTrue(Same(@"user@domain.example", @"DOMAIN\user"));
        Assert.IsTrue(Same(@"NT AUTHORITY\SYSTEM", "LocalSystem"));
        Assert.IsTrue(Same(@"NT-AUTORITAET\Lokaler Dienst", @"NT AUTHORITY\LocalService"));
        Assert.IsFalse(Same(@"DOMAIN\user", @".\user"));
        Assert.IsFalse(Same(@"NT AUTHORITY\LocalService", "LocalSystem"));
        Assert.IsFalse(Same(@"DOMAIN\unknown", @"DOMAIN\unknown2"));

        static bool Same(string requested, string stored) =>
            ScmAccountNames.IsSameAccount(requested, stored, "HOST", FindSid);
    }

    [TestMethod]
    public void RemoteComputer_ResolvesTheLocalPrefixItself()
    {
        var asked = new List<string>();

        Assert.IsTrue(ScmAccountNames.IsSameAccount(@"SERVER\service", @".\service", machineName: null, name =>
        {
            asked.Add(name);
            return "S-1-5-21-1-2-3-1001";
        }));

        CollectionAssert.AreEqual(new[] { @"SERVER\service", "service" }, asked);
    }

    [TestMethod]
    [DataRow("LocalSystem", false)]
    [DataRow(@".\LocalSystem", false)]
    [DataRow(@"NT AUTHORITY\SYSTEM", false)]
    [DataRow(@"NT AUTHORITY\LocalService", false)]
    [DataRow(@"NT-AUTORITAET\Lokaler Dienst", false)]
    [DataRow(@"nt service\NotCreatedYet", false)]
    [DataRow(@"NT SERVICE\ALL SERVICES", false)]
    [DataRow("VirtualByAnotherName", false)]
    [DataRow(@"DOMAIN\user", true)]
    [DataRow(@".\user", true)]
    [DataRow(@"DOMAIN\managed$", true)]
    [DataRow(@"DOMAIN\unknown", true)]
    public void LogonRight_IsNeededOnlyByOrdinaryAccounts(string account, bool expected)
    {
        Assert.AreEqual(expected, ScmAccountNames.NeedsLogonRight(account, "HOST", FindSid));
    }

    [TestMethod]
    public void WindowsLookup_FindsTheBuiltInAccountsInTheLanguageOfThisComputer()
    {
        foreach (string expected in new[] { "S-1-5-18", "S-1-5-19", "S-1-5-20" })
        {
            string name = new SecurityIdentifier(expected).Translate(typeof(NTAccount)).Value;

            Assert.AreEqual(expected, ScmAccountNames.FindSid(name, systemName: null), name);
            Assert.IsFalse(ServiceAccounts.NeedsLogonRight(name), name);
        }

        string missing = Environment.MachineName + @"\BwcE2E-no-such-account";
        Assert.IsNull(ScmAccountNames.FindSid(missing, systemName: null));
        Assert.AreEqual(
            1332,
            Assert.ThrowsExactly<ScmException>(() => ScmAccountNames.LookUpSid(missing, systemName: null)).NativeErrorCode);
        Assert.IsTrue(ServiceAccounts.NeedsLogonRight(missing));
    }

    private static string? FindSid(string name) => name.ToUpperInvariant() switch
    {
        @"NT AUTHORITY\SYSTEM" => "S-1-5-18",
        @"NT AUTHORITY\LOCALSERVICE" or @"NT-AUTORITAET\LOKALER DIENST" => "S-1-5-19",
        "VIRTUALBYANOTHERNAME" => "S-1-5-80-1-2-3-4-5",
        @"DOMAIN\USER" or "USER@DOMAIN.EXAMPLE" => "S-1-5-21-1-2-3-1001",
        @"HOST\USER" => "S-1-5-21-4-5-6-1001",
        @"DOMAIN\MANAGED$" => "S-1-5-21-1-2-3-1002",
        _ => null,
    };
}

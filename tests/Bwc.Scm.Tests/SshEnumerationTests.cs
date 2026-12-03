using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Scm.Tests;

[TestClass]
public sealed class SshEnumerationTests
{
    [TestMethod]
    public void OnlyMatchingManagerDenialCanReplaceLiveEnumeration()
    {
        static void Denied() => throw new ScmException("OpenSCManager", 5);

        Assert.IsFalse(SshEnumeration.VerifyDenial(0, () => { }));
        Assert.IsTrue(SshEnumeration.VerifyDenial(5, Denied));
        Assert.ThrowsExactly<ScmException>(() => SshEnumeration.VerifyDenial(0, Denied));
        Assert.ThrowsExactly<InvalidOperationException>(() => SshEnumeration.VerifyDenial(5, () => { }));
        Assert.ThrowsExactly<InvalidOperationException>(() => SshEnumeration.VerifyDenial(1722, Denied));
        Assert.ThrowsExactly<ScmException>(() => SshEnumeration.VerifyDenial(5,
            () => throw new ScmException("EnumServicesStatusEx", 5)));
        Assert.ThrowsExactly<ScmException>(() => SshEnumeration.VerifyDenial(5,
            () => throw new ScmException("OpenSCManager", 1722)));
    }
}

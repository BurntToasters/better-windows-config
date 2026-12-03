#if !BWC_E2E
using System.Reflection;
using System.Text;
using Bwc.Scm;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Scm.Tests;

[TestClass]
public sealed class ShipScmFlavorTests
{
    [TestMethod]
    public void ShippingAssembly_ContainsNoFakeTypesOrEnvironmentSeams()
    {
        Assembly assembly = typeof(IServiceManager).Assembly;
        string[] typeNames = assembly.GetTypes().Select(type => type.FullName ?? type.Name).ToArray();

        Assert.IsFalse(typeNames.Any(name => name.Contains("FakeScm", StringComparison.Ordinal)));
        Assert.IsFalse(typeNames.Any(name => name.Contains("SandboxScmWritePolicy", StringComparison.Ordinal)));
        Assert.IsFalse(typeNames.Any(name => name.StartsWith("Bwc.Scm.Fake", StringComparison.Ordinal)));

        byte[] image = File.ReadAllBytes(assembly.Location);
        string utf8Metadata = Encoding.UTF8.GetString(image);
        string utf16LeMetadata = Encoding.Unicode.GetString(image);
        Assert.IsFalse(utf8Metadata.Contains("BWC_E2E_SCM_FAKE", StringComparison.Ordinal));
        Assert.IsFalse(utf8Metadata.Contains("BWC_E2E_SCM_JOURNAL", StringComparison.Ordinal));
        Assert.IsFalse(utf16LeMetadata.Contains("BWC_E2E_SCM_FAKE", StringComparison.Ordinal));
        Assert.IsFalse(utf16LeMetadata.Contains("BWC_E2E_SCM_JOURNAL", StringComparison.Ordinal));
    }
}
#endif

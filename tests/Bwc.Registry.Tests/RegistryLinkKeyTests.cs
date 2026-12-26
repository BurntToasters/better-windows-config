#if BWC_E2E
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Registry.Tests;

/// <summary>
/// Delete, rename, and security walks over symbolic link keys with the link behavior of the shipping policy.
/// docs/failure-modes/registry-writer.md section L. Every key lies under HKCU\Software\BWC-E2E\&lt;run-id&gt;.
/// </summary>
[TestClass]
public sealed class RegistryLinkKeyTests
{
    private const int ErrorFileNotFound = 2;
    private const int ErrorAccessDenied = 5;
    private const int ErrorNotSupported = 50;

    private static readonly RegistryReader Reader = new();

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void DeleteOfALinkRemovesOnlyTheLink(bool recursive) => Run((top, writer) =>
    {
        Seed(writer, top, @"Target\Child");
        Seed(writer, top, "Empty");
        RegistryLinkFixture.WriteValue(top + @"\Target", "v", 1, Utf16("kept\0"));
        RegistryLinkFixture.CreateLink(top, "Link", top + @"\Target");
        RegistryLinkFixture.CreateLink(top, "ToEmpty", top + @"\Empty");
        RegistryLinkFixture.CreateLink(top, "Broken", top + @"\Gone");

        writer.DeleteKey(Hkcu(top + @"\Link"), recursive);
        writer.DeleteKey(Hkcu(top + @"\ToEmpty"), recursive);
        writer.DeleteKey(Hkcu(top + @"\Broken"), recursive);

        CollectionAssert.AreEquivalent(new[] { "Target", "Empty" }, Names(top));
        CollectionAssert.AreEqual(new[] { "Child" }, Names(top + @"\Target"));
        Assert.IsNotNull(Reader.ReadValue(Hkcu(top + @"\Target"), "v"));

        RegistryOperationException missing = Assert.ThrowsExactly<RegistryOperationException>(
            () => writer.DeleteKey(Hkcu(top + @"\Link"), recursive));
        Assert.AreEqual(ErrorFileNotFound, missing.Win32Error);
        Assert.IsFalse(missing.IsSymbolicLinkRefusal);
    });

    [TestMethod]
    public void DeleteOfABranchRemovesItsLinksAndKeepsTheirTargets() => Run((top, writer) =>
    {
        Seed(writer, top, @"Target\Child");
        Seed(writer, top, @"Branch\A\B");
        Seed(writer, top, @"Branch\Z");
        RegistryLinkFixture.CreateLink(top + @"\Branch", "Link", top + @"\Target");
        RegistryLinkFixture.CreateLink(top + @"\Branch\A\B", "Deep", top + @"\Target");
        RegistryLinkFixture.CreateLink(top + @"\Branch\A", "Up", top + @"\Branch");

        writer.DeleteKey(Hkcu(top + @"\Branch"), recursive: true);

        CollectionAssert.AreEqual(new[] { "Target" }, Names(top));
        CollectionAssert.AreEqual(new[] { "Child" }, Names(top + @"\Target"));
    });

    [TestMethod]
    public void DeleteOfABranchWithAnUnreadableKeyChangesNothing() => Run((top, writer) =>
    {
        Seed(writer, top, @"Target\Child");
        Seed(writer, top, @"Branch\A");
        Seed(writer, top, @"Branch\Locked");
        RegistryLinkFixture.CreateLink(top + @"\Branch", "Link", top + @"\Target");
        writer.SetKeySecurity(
            Hkcu(top + @"\Branch\Locked"),
            RegistrySecurityInformation.Dacl | RegistrySecurityInformation.ProtectedDacl,
            Sddl($"D:P(A;;SDWDRC;;;{UserSid()})"));

        RegistryOperationException error = Assert.ThrowsExactly<RegistryOperationException>(
            () => writer.DeleteKey(Hkcu(top + @"\Branch"), recursive: true));

        Assert.AreEqual(ErrorAccessDenied, error.Win32Error);
        CollectionAssert.AreEquivalent(new[] { "A", "Link", "Locked" }, Names(top + @"\Branch"));
        CollectionAssert.AreEqual(new[] { "Child" }, Names(top + @"\Target"));
    });

    [TestMethod]
    public void RenameOfALinkIsRefused() => Run((top, writer) =>
    {
        Seed(writer, top, @"Target\Child");
        RegistryLinkFixture.CreateLink(top, "Link", top + @"\Target");

        RegistryOperationException error = Assert.ThrowsExactly<RegistryOperationException>(
            () => writer.RenameKey(Hkcu(top + @"\Link"), "Renamed"));

        Assert.AreEqual(ErrorNotSupported, error.Win32Error);
        Assert.IsTrue(error.IsSymbolicLinkRefusal);
        CollectionAssert.AreEquivalent(new[] { "Link", "Target" }, Names(top));
        CollectionAssert.AreEqual(new[] { "Child" }, Names(top + @"\Link"));

        // A branch that holds a link is renamed as one key, and its link stays as it is.
        Seed(writer, top, "Branch");
        RegistryLinkFixture.CreateLink(top + @"\Branch", "Inner", top + @"\Target");
        writer.RenameKey(Hkcu(top + @"\Branch"), "Moved");
        Assert.IsTrue(RegistryLinkFixture.IsLink(top + @"\Moved", "Inner"));
        CollectionAssert.AreEqual(new[] { "Child" }, Names(top + @"\Moved\Inner"));
    });

    [TestMethod]
    public void RenameByCopyRefusesABranchWithALink() => Run((top, writer) =>
    {
        // The rename of a remote key copies the branch. A copy follows links, so it would turn the target into a copy.
        Seed(writer, top, @"Target\Child");
        Seed(writer, top, @"Branch\A");
        RegistryLinkFixture.CreateLink(top + @"\Branch\A", "Link", top + @"\Target");

        RegistryOperationException error = Assert.ThrowsExactly<RegistryOperationException>(
            () => writer.RenameKeyByCopy(Hkcu(top + @"\Branch"), "Moved"));

        Assert.AreEqual(ErrorNotSupported, error.Win32Error);
        Assert.IsTrue(error.IsSymbolicLinkRefusal);
        CollectionAssert.AreEquivalent(new[] { "Branch", "Target" }, Names(top));
        Assert.IsTrue(RegistryLinkFixture.IsLink(top + @"\Branch\A", "Link"));
    });

    [TestMethod]
    public void ImportDeleteLineOnALinkRemovesOnlyTheLink() => Run((top, writer) =>
    {
        Seed(writer, top, @"Target\Child");
        RegistryLinkFixture.CreateLink(top, "Link", top + @"\Target");
        string file = Path.Combine(Path.GetTempPath(), "bwc-link-" + Guid.NewGuid().ToString("N") + ".reg");

        try
        {
            File.WriteAllText(
                file,
                "Windows Registry Editor Version 5.00\r\n\r\n[-HKEY_CURRENT_USER\\" + top + "\\Link]\r\n",
                Encoding.Unicode);
            RegFileImportResult result = RegFileImporter.ApplyFile(new RegistryStore(writer), file, CancellationToken.None);

            Assert.AreEqual(RegFileRefusal.None, result.Refusal);
            Assert.IsEmpty(result.Failures);
        }
        finally
        {
            File.Delete(file);
        }

        CollectionAssert.AreEqual(new[] { "Target" }, Names(top));
        CollectionAssert.AreEqual(new[] { "Child" }, Names(top + @"\Target"));
    });

    [TestMethod]
    public void SecurityWalksDoNotFollowLinks() => Run((top, writer) =>
    {
        Seed(writer, top, @"Target\Child");
        Seed(writer, top, @"Branch\A");
        RegistryLinkFixture.CreateLink(top + @"\Branch", "Link", top + @"\Target");
        string targetBefore = Dacl(top + @"\Target");
        string childBefore = Dacl(top + @"\Target\Child");
        byte[] descriptor = Sddl($"O:{UserSid()}D:(A;CI;KA;;;{UserSid()})(A;CI;KR;;;WD)");
        var visited = new List<string>();
        var progress = new SynchronousProgress(value => visited.Add(value.Path.Components[^1]));

        writer.SetKeySecurity(
            Hkcu(top + @"\Branch"),
            descriptor,
            RegistrySecurityInformation.Dacl,
            propagateToSubkeys: true,
            progress);
        writer.SetKeyOwnerTree(Hkcu(top + @"\Branch"), descriptor, progress);
        writer.ApplyKeySecurity(
            Hkcu(top + @"\Branch"),
            RegistrySecurityInformation.Dacl,
            Sddl($"D:AR(A;CI;KA;;;{UserSid()})(A;CI;KR;;;SY)"),
            progress: progress);

        CollectionAssert.AreEqual(
            new[] { "Branch", "A", "Link", "Branch", "A", "Link", "Branch", "A", "Link" },
            visited);
        StringAssert.Contains(Dacl(top + @"\Branch\A"), "(A;CIID;KR;;;SY)", StringComparison.Ordinal);
        Assert.AreEqual(targetBefore, Dacl(top + @"\Target"));
        Assert.AreEqual(childBefore, Dacl(top + @"\Target\Child"));
    });

    [TestMethod]
    public void DeleteReportsANameWithANulAsBefore() => Run((top, writer) =>
    {
        const string Name = "Bad\0Name";
        Seed(writer, top, @"Target\Child");
        Seed(writer, top, @"Branch\A");
        RegistryLinkFixture.CreateLink(top + @"\Branch", "Link", top + @"\Target");
        RegistryLinkFixture.CreateKeyWithCountedName(top + @"\Branch", Name);
        try
        {
            RegistryOperationException error = Assert.ThrowsExactly<RegistryOperationException>(
                () => writer.DeleteKey(Hkcu(top + @"\Branch"), recursive: true));

            Assert.AreEqual(2, error.Win32Error);
            CollectionAssert.AreEqual(new[] { Name }, Names(top + @"\Branch"));
            CollectionAssert.AreEqual(new[] { "Child" }, Names(top + @"\Target"));
        }
        finally
        {
            RegistryLinkFixture.RemoveKeyWithCountedName(top + @"\Branch", Name);
        }
    });

    [TestMethod]
    public void DeleteOfAWideBranchStaysFast() => Run((top, writer) =>
    {
        Seed(writer, top, "Wide");
        for (int index = 0; index < 4000; index += 1)
        {
            writer.CreateKey(Hkcu($@"{top}\Wide\Key{index:D4}"));
        }

        Stopwatch elapsed = Stopwatch.StartNew();
        writer.DeleteKey(Hkcu(top + @"\Wide"), recursive: true);
        elapsed.Stop();
        TestContext.WriteLine($"Delete of 4000 subkeys: {elapsed.ElapsedMilliseconds} ms");

        Assert.IsEmpty(Names(top));
        Assert.IsLessThan(5000, elapsed.ElapsedMilliseconds);
    });

    private static void Run(Action<string, RegistryWriter> body)
    {
        string runId = "links-" + Guid.NewGuid().ToString("N");
        string top = SandboxRunCleanup.SandboxBase + @"\" + runId;

        try
        {
            var sandbox = new RegistryWriter(new SandboxWritePolicy(Hkcu(SandboxRunCleanup.SandboxBase)));
            sandbox.CreateKey(Hkcu(SandboxRunCleanup.SandboxBase));
            sandbox.CreateKey(Hkcu(top));
            body(top, new RegistryWriter(new FollowLinksSandboxPolicy(Hkcu(top))));
        }
        finally
        {
            SandboxRunCleanup.RemoveRunTree(runId);
        }
    }

    private static void Seed(RegistryWriter writer, string top, string relative)
    {
        string path = top;
        foreach (string name in relative.Split('\\'))
        {
            path += @"\" + name;
            writer.CreateKey(Hkcu(path));
        }
    }

    private static string[] Names(string relative) => Reader.EnumerateSubKeyNames(Hkcu(relative)).ToArray();

    private static string Dacl(string relative) =>
        new RawSecurityDescriptor(Reader.GetKeySecurity(Hkcu(relative), RegistrySecurityInformation.Dacl), 0)
            .GetSddlForm(AccessControlSections.Access);

    private static byte[] Sddl(string text)
    {
        var descriptor = new RawSecurityDescriptor(text);
        byte[] binary = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(binary, 0);
        return binary;
    }

    private static string UserSid()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User!.Value;
    }

    private static byte[] Utf16(string text) => Encoding.Unicode.GetBytes(text);

    private static RegistryPath Hkcu(string relative) => RegistryPath.Parse(@"HKCU\" + relative);

    private sealed class SynchronousProgress(Action<KeySecurityProgress> report) : IProgress<KeySecurityProgress>
    {
        public void Report(KeySecurityProgress value) => report(value);
    }
}
#endif

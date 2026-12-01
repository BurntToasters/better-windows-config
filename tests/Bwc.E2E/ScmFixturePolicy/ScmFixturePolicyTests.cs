using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using Bwc.Scm.Tests;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.ScmFixturePolicy;

/// <summary>
/// Exercises the fixture's path and descriptor policy entirely in memory. These cases do not
/// create directories, change ACLs, contact SCM, launch a process, or require elevation.
/// </summary>
[TestClass]
[TestCategory("ScmFixturePolicy")]
public sealed class ScmFixturePolicyTests
{
    [TestMethod]
    public void FixtureDirectories_AreSiblingsUnderTheDedicatedOwnedRoot()
    {
        Type layoutType = RequireType("Bwc.Scm.Tests.ScmFixtureLayout");
        MethodInfo factory = RequireMethod(layoutType, "FromSystemProfile");
        string systemProfile = Path.Combine(Path.GetTempPath(), "BwcScmFixturePolicy", "SystemProfile");
        object layout = factory.Invoke(null, [systemProfile])
            ?? throw new AssertFailedException("The fixture layout factory returned null.");

        string ownedRoot = ReadPath(layout, "OwnedRoot");
        string manifests = ReadPath(layout, "ManifestDirectory");
        string runs = ReadPath(layout, "RunsDirectory");
        string expectedRoot = Path.GetFullPath(Path.Combine(systemProfile, "AppData", "Local", "BwcE2E", "Scm"));

        Assert.AreEqual(expectedRoot, ownedRoot);
        Assert.AreEqual(Path.Combine(ownedRoot, "manifests"), manifests);
        Assert.AreEqual(Path.Combine(ownedRoot, "runs"), runs);
        Assert.AreEqual(ownedRoot, Path.GetDirectoryName(manifests));
        Assert.AreEqual(ownedRoot, Path.GetDirectoryName(runs));
        Assert.AreNotEqual(Path.Combine(manifests, "runs"), runs);
    }

    [TestMethod]
    public void ManagedDirectoryAndFileDescriptors_ExcludeInteractiveUserWriters()
    {
        Type policyType = RequireType("Bwc.Scm.Tests.ScmFixtureSecurityPolicy");
        DirectorySecurity directory = (DirectorySecurity)InvokeFactory(
            RequireMethod(policyType, "CreateManagedDirectoryDescriptor"));
        FileSecurity file = (FileSecurity)InvokeFactory(
            RequireMethod(policyType, "CreateManagedFileDescriptor"));

        AssertManagedDescriptor(directory, directory.GetAccessRules(
            includeExplicit: true,
            includeInherited: true,
            targetType: typeof(SecurityIdentifier)), isDirectory: true);
        AssertManagedDescriptor(file, file.GetAccessRules(
            includeExplicit: true,
            includeInherited: true,
            targetType: typeof(SecurityIdentifier)), isDirectory: false);
    }

    [TestMethod]
    public void SecurityVerifier_RejectsInteractiveUserWriterAndAcceptsTrustedInstallerAncestor()
    {
        MethodInfo verifier = RequireMethod(
            RequireType("Bwc.Scm.Tests.RealScmContractFixture"),
            "VerifySecurity");
        SecurityIdentifier administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
        SecurityIdentifier system = new(WellKnownSidType.LocalSystemSid, null);
        SecurityIdentifier currentUser = WindowsIdentity.GetCurrent().User
            ?? throw new AssertFailedException("The current process has no user SID.");
        SecurityIdentifier trustedInstaller = GetTrustedInstallerSid();

        DirectorySecurity trustedAncestor = NewDescriptor(trustedInstaller);
        AddDirectoryRule(trustedAncestor, administrators, FileSystemRights.FullControl);
        AddDirectoryRule(trustedAncestor, system, FileSystemRights.FullControl);
        AddDirectoryRule(trustedAncestor, trustedInstaller, FileSystemRights.FullControl);
        InvokeVerifier(verifier, trustedAncestor, requireProtected: false, requireAdminOwner: false, rejectChildCreation: true);

        DirectorySecurity userWritableAncestor = NewDescriptor(trustedInstaller);
        AddDirectoryRule(userWritableAncestor, administrators, FileSystemRights.FullControl);
        AddDirectoryRule(userWritableAncestor, system, FileSystemRights.FullControl);
        AddDirectoryRule(userWritableAncestor, trustedInstaller, FileSystemRights.FullControl);
        AddDirectoryRule(userWritableAncestor, currentUser, FileSystemRights.CreateDirectories);
        AssertVerifierRejects(
            verifier,
            userWritableAncestor,
            requireProtected: false,
            requireAdminOwner: false,
            rejectChildCreation: true);

        DirectorySecurity userOwnedAncestor = NewDescriptor(currentUser);
        AddDirectoryRule(userOwnedAncestor, administrators, FileSystemRights.FullControl);
        AddDirectoryRule(userOwnedAncestor, system, FileSystemRights.FullControl);
        AssertVerifierRejects(
            verifier,
            userOwnedAncestor,
            requireProtected: false,
            requireAdminOwner: false,
            rejectChildCreation: true);
    }

    [TestMethod]
    public void SecurityVerifier_InterpretsWindowsDirectoryTemplateAcesForTheCurrentObject()
    {
        MethodInfo verifier = RequireMethod(
            RequireType("Bwc.Scm.Tests.RealScmContractFixture"),
            "VerifySecurity");
        SecurityIdentifier authenticatedUsers = new(WellKnownSidType.AuthenticatedUserSid, null);
        SecurityIdentifier trustedInstaller = GetTrustedInstallerSid();
        DirectorySecurity windowsTemplate = CreateWindowsRootTemplateDescriptor();

        InvokeVerifier(
            verifier,
            windowsTemplate,
            requireProtected: false,
            requireAdminOwner: false,
            rejectChildCreation: false);

        AssertVerifierRejects(
            verifier,
            windowsTemplate,
            requireProtected: false,
            requireAdminOwner: false,
            rejectChildCreation: true);

        DirectorySecurity directlyWritable = NewDescriptor(trustedInstaller);
        AddDirectoryRule(directlyWritable, authenticatedUsers, FileSystemRights.Modify, InheritanceFlags.None, PropagationFlags.None);
        AssertVerifierRejects(
            verifier,
            directlyWritable,
            requireProtected: false,
            requireAdminOwner: false,
            rejectChildCreation: false);
    }

    [TestMethod]
    public void ExistingSystemDirectories_AreInspectedReadOnlyAndCheckedIndividually()
    {
        MethodInfo verifier = RequireMethod(
            RequireType("Bwc.Scm.Tests.RealScmContractFixture"),
            "VerifySecurity");
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string[] paths =
        [
            Path.GetPathRoot(Environment.SystemDirectory)
                ?? throw new AssertFailedException("Windows did not report the system drive."),
            windows,
            Path.Combine(windows, "System32"),
        ];

        foreach (string path in paths)
        {
            DirectorySecurity security = new DirectoryInfo(path).GetAccessControl(
                AccessControlSections.Owner | AccessControlSections.Access);
            AuthorizationRuleCollection rules = security.GetAccessRules(
                includeExplicit: true,
                includeInherited: true,
                targetType: typeof(SecurityIdentifier));
            try
            {
                verifier.Invoke(null, [path, security, rules, false, false, false]);
            }
            catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException)
            {
                Assert.Fail($"Read-only ancestor policy refused '{path}': {error.InnerException.Message}");
            }
        }
    }

    [TestMethod]
    public void ManagedDescriptorVerifier_RequiresLocalServiceReadAndExecute()
    {
        MethodInfo verifier = RequireMethod(
            RequireType("Bwc.Scm.Tests.RealScmContractFixture"),
            "VerifySecurity");
        SecurityIdentifier administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
        SecurityIdentifier system = new(WellKnownSidType.LocalSystemSid, null);
        SecurityIdentifier localService = new(WellKnownSidType.LocalServiceSid, null);

        DirectorySecurity missingLocalService = new();
        missingLocalService.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        missingLocalService.SetOwner(administrators);
        AddDirectoryRule(missingLocalService, administrators, FileSystemRights.FullControl);
        AddDirectoryRule(missingLocalService, system, FileSystemRights.FullControl);
        AssertVerifierRejects(
            verifier,
            missingLocalService,
            requireProtected: true,
            requireAdminOwner: true,
            rejectChildCreation: true);

        AddDirectoryRule(missingLocalService, localService, FileSystemRights.ReadAndExecute);
        InvokeVerifier(
            verifier,
            missingLocalService,
            requireProtected: true,
            requireAdminOwner: true,
            rejectChildCreation: true);
    }

    private static void AssertManagedDescriptor(
        ObjectSecurity descriptor,
        AuthorizationRuleCollection rules,
        bool isDirectory)
    {
        SecurityIdentifier administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
        SecurityIdentifier system = new(WellKnownSidType.LocalSystemSid, null);
        SecurityIdentifier localService = new(WellKnownSidType.LocalServiceSid, null);
        SecurityIdentifier currentUser = WindowsIdentity.GetCurrent().User
            ?? throw new AssertFailedException("The current process has no user SID.");
        IdentityReference? owner = descriptor.GetOwner(typeof(SecurityIdentifier));
        Assert.AreEqual(administrators, owner);
        Assert.IsTrue(descriptor.AreAccessRulesProtected, "Managed descriptors must not inherit their DACL.");

        Assert.IsTrue(rules.Count >= 3, "The managed descriptor must grant the three fixed principals.");
        bool sawAdminWrite = false;
        bool sawSystemWrite = false;
        bool sawLocalServiceReadExecute = false;
        const int GenericWrite = unchecked((int)0x40000000);
        const int GenericAll = 0x10000000;
        FileSystemRights writeRights = FileSystemRights.CreateFiles
            | FileSystemRights.CreateDirectories
            | FileSystemRights.AppendData
            | FileSystemRights.WriteAttributes
            | FileSystemRights.WriteExtendedAttributes
            | FileSystemRights.Delete
            | FileSystemRights.DeleteSubdirectoriesAndFiles
            | FileSystemRights.ChangePermissions
            | FileSystemRights.TakeOwnership;

        foreach (FileSystemAccessRule rule in rules)
        {
            Assert.AreEqual(AccessControlType.Allow, rule.AccessControlType, "Managed ACLs use only explicit allow rules.");
            var sid = (SecurityIdentifier)rule.IdentityReference;
            Assert.IsTrue(
                sid.Equals(administrators) || sid.Equals(system) || sid.Equals(localService),
                $"Unexpected principal in managed ACL: {sid}.");
            Assert.IsFalse(sid.Equals(currentUser), "The interactive user SID must not appear in the managed ACL.");

            int rights = (int)rule.FileSystemRights;
            bool grantsWrite = (rule.FileSystemRights & writeRights) != 0
                || (rights & (GenericWrite | GenericAll)) != 0;
            if (grantsWrite)
            {
                Assert.IsTrue(sid.Equals(administrators) || sid.Equals(system), $"Unexpected writer in managed ACL: {sid}.");
            }

            sawAdminWrite |= sid.Equals(administrators) && (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl;
            sawSystemWrite |= sid.Equals(system) && (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl;
            sawLocalServiceReadExecute |= sid.Equals(localService)
                && (rule.FileSystemRights & FileSystemRights.ReadAndExecute) == FileSystemRights.ReadAndExecute
                && !grantsWrite;
            if (!isDirectory)
            {
                Assert.AreEqual(InheritanceFlags.None, rule.InheritanceFlags);
            }
        }

        Assert.IsTrue(sawAdminWrite, "Administrators need full control of the managed item.");
        Assert.IsTrue(sawSystemWrite, "SYSTEM needs full control of the managed item.");
        Assert.IsTrue(sawLocalServiceReadExecute, "LocalService needs read and execute without write access.");
    }

    private static DirectorySecurity NewDescriptor(SecurityIdentifier owner)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
        security.SetOwner(owner);
        return security;
    }

    private static DirectorySecurity CreateWindowsRootTemplateDescriptor()
    {
        string trustedInstallerSid = GetTrustedInstallerSid().Value;
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm(
            $"O:{trustedInstallerSid}D:(A;OICI;0x001F01FF;;;BA)(A;OICI;0x001F01FF;;;SY)(A;;0x00000004;;;AU)(A;OICIIO;0xE0010000;;;AU)(A;OICIIO;0x10000000;;;CO)",
            AccessControlSections.Owner | AccessControlSections.Access);
        return security;
    }

    private static SecurityIdentifier GetTrustedInstallerSid() =>
        (SecurityIdentifier)new NTAccount(@"NT SERVICE\TrustedInstaller").Translate(typeof(SecurityIdentifier));

    private static void AddDirectoryRule(
        DirectorySecurity security,
        SecurityIdentifier sid,
        FileSystemRights rights,
        InheritanceFlags inheritanceFlags = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
        PropagationFlags propagationFlags = PropagationFlags.None) =>
        security.AddAccessRule(new FileSystemAccessRule(
            sid,
            rights,
            inheritanceFlags,
            propagationFlags,
            AccessControlType.Allow));

    private static void InvokeVerifier(
        MethodInfo verifier,
        DirectorySecurity security,
        bool requireProtected,
        bool requireAdminOwner,
        bool rejectChildCreation)
    {
        AuthorizationRuleCollection rules = security.GetAccessRules(
            includeExplicit: true,
            includeInherited: true,
            targetType: typeof(SecurityIdentifier));
        verifier.Invoke(null, ["in-memory fixture descriptor", security, rules, requireProtected, requireAdminOwner, rejectChildCreation]);
    }

    private static void AssertVerifierRejects(
        MethodInfo verifier,
        DirectorySecurity security,
        bool requireProtected,
        bool requireAdminOwner,
        bool rejectChildCreation)
    {
        try
        {
            InvokeVerifier(verifier, security, requireProtected, requireAdminOwner, rejectChildCreation);
        }
        catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException)
        {
            return;
        }

        Assert.Fail("The fixture descriptor verifier accepted a weak owner or writer.");
    }

    private static object InvokeFactory(MethodInfo factory) =>
        factory.Invoke(null, null) ?? throw new AssertFailedException($"{factory.Name} returned null.");

    private static Type RequireType(string fullName) =>
        typeof(RealScmSandbox).Assembly.GetType(fullName)
        ?? throw new AssertFailedException($"Expected fixture policy type '{fullName}' was not found.");

    private static MethodInfo RequireMethod(Type type, string methodName) =>
        type.GetMethod(methodName, BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        ?? throw new AssertFailedException($"Expected fixture policy method '{type.FullName}.{methodName}' was not found.");

    private static string ReadPath(object instance, string propertyName) =>
        instance.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(instance)?.ToString()
        ?? throw new AssertFailedException($"Expected fixture layout property '{propertyName}' was missing.");
}

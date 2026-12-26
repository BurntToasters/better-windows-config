#if BWC_E2E
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Registry.Tests;

/// <summary>
/// RegistryWriter.ApplyKeySecurity: a change made in the permission editor and the subkeys that exist already.
/// docs/failure-modes/permissions.md sections 46 and 47. Every key lies under HKCU\Software\BWC-E2E\&lt;run-id&gt;.
/// </summary>
[TestClass]
public sealed partial class RegistrySecurityApplyTests
{
    private const int ErrorAccessDenied = 5;
    private const RegistrySecurityInformation Dacl = RegistrySecurityInformation.Dacl;
    private const RegistrySecurityInformation ProtectedDacl =
        RegistrySecurityInformation.Dacl | RegistrySecurityInformation.ProtectedDacl;
    private const RegistrySecurityInformation UnprotectedDacl =
        RegistrySecurityInformation.Dacl | RegistrySecurityInformation.UnprotectedDacl;

    // The parent of every tested key. ME stands for the current user.
    private const string BaseDacl = "D:P(A;CI;KA;;;ME)(A;CI;KR;;;BU)";

    private static readonly RegistryReader Reader = new();

    /// <summary>
    /// A case: the DACLs of K, K\C and K\C\G before the change (null leaves what the key inherited when it was
    /// created), and the changes that the editor sends for K, one after the other.
    /// </summary>
    private sealed record ApplyCase(
        string? Key,
        string? Child,
        string? Grandchild,
        params (RegistrySecurityInformation Information, string Sddl)[] Requests);

    private static readonly Dictionary<string, ApplyCase> Cases = new(StringComparer.Ordinal)
    {
        ["add"] = new(null, null, null, (Dacl, "D:AR(A;CI;KR;;;WD)")),
        ["add and remove"] = new(null, null, null, (Dacl, "D:AR(A;CI;KR;;;WD)"), (Dacl, "D:AR")),
        ["change the rights"] = new(null, null, null, (Dacl, "D:AR(A;CI;KR;;;WD)"), (Dacl, "D:AR(A;CI;KW;;;WD)")),
        ["this key only"] = new(null, null, null, (Dacl, "D:AR(A;;KR;;;WD)")),
        ["subkeys only"] = new(null, null, null, (Dacl, "D:AR(A;CIIO;KR;;;WD)"), (Dacl, "D:AR")),
        ["one level"] = new(null, null, null, (Dacl, "D:AR(A;CINP;KR;;;WD)")),
        ["one level removed"] = new(null, null, null, (Dacl, "D:AR(A;CINP;KR;;;WD)"), (Dacl, "D:AR")),
        ["deny"] = new(null, "D:(A;CI;KR;;;SY)(A;CI;KA;;;ME)(A;CI;KR;;;BU)", null, (Dacl, "D:AR(D;CI;KW;;;WD)")),
        ["creator"] = new(null, null, null, (Dacl, "D:AR(A;CIIO;GA;;;CO)(A;CIIO;GR;;;CG)")),
        ["creator removed"] = new(null, null, null, (Dacl, "D:AR(A;CIIO;GA;;;CO)"), (Dacl, "D:AR")),
        ["generic rights"] = new(null, null, null, (Dacl, "D:AR(A;CIIO;GR;;;WD)")),
        ["generic rights that the subkeys have already"] = new(
            "D:P(A;CI;KA;;;ME)(A;CIIO;GR;;;WD)", null, null, (ProtectedDacl, "D:PAR(A;CI;KA;;;ME)(A;CI;KR;;;SY)")),
        ["own entries in unmarked lists"] = new(
            null,
            "D:(A;;KR;;;SY)(A;CI;KW;;;WD)(A;CI;KA;;;ME)(A;CI;KR;;;BU)",
            "D:(A;;KW;;;SY)(A;CI;KW;;;WD)(A;CI;KA;;;ME)(A;CI;KR;;;BU)",
            (Dacl, "D:AR(A;CI;KR;;;WD)"),
            (Dacl, "D:AR")),
        ["own entry equal to an inherited one"] = new(
            null,
            "D:AI(A;CI;KR;;;WD)(A;CIID;KA;;;ME)(A;CIID;KR;;;BU)",
            null,
            (Dacl, "D:AR(A;CI;KR;;;WD)"),
            (Dacl, "D:AR")),
        ["protected subkey"] = new(null, "D:P(A;CI;KA;;;ME)", null, (Dacl, "D:AR(A;CI;KR;;;WD)")),
        ["protected grandchild"] = new(null, null, "D:P(A;CI;KA;;;ME)", (Dacl, "D:AR(A;CI;KR;;;WD)")),
        ["inheritance off with a copy"] = new(
            null, null, null, (ProtectedDacl, "D:PAR(A;CI;KA;;;ME)(A;CI;KR;;;BU)")),
        ["inheritance off without a copy"] = new(null, null, null, (ProtectedDacl, "D:PAR(A;CI;KA;;;ME)")),
        ["inheritance on again"] = new(
            "D:P(A;CI;KA;;;ME)(A;CI;KR;;;WD)", null, null, (UnprotectedDacl, "D:AR(A;CI;KR;;;SY)")),
        ["no inheritable entry at all"] = new(null, null, null, (ProtectedDacl, "D:PAR(A;;KA;;;ME)")),
    };

    public static IEnumerable<object[]> CaseNames() => Cases.Keys.Select(name => new object[] { name });

    /// <summary>
    /// The same change through the engine and through SetSecurityInfo, on two equal trees. Each list is compared in the
    /// form the editor shows, so a key that kept its entries needs no marks, and without the repeated parts that only
    /// SetSecurityInfo leaves out.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(CaseNames))]
    public void ApplyMatchesTheSystemSecurityApi(string caseName) => Run((top, writer) =>
    {
        ApplyCase test = Cases[caseName];
        string[] keys = { "K", @"K\C", @"K\C\G" };

        foreach (string side in new[] { "Engine", "Windows" })
        {
            string tree = top + @"\" + side;
            writer.CreateKey(Hkcu(tree));
            writer.SetKeySecurity(Hkcu(tree), ProtectedDacl, Sddl(BaseDacl));

            // Each key gets its list before its subkey is made, so the subkey starts with what it inherits.
            foreach ((string key, string? sddl) in keys.Zip(new[] { test.Key, test.Child, test.Grandchild }))
            {
                writer.CreateKey(Hkcu(tree + @"\" + key));
                if (sddl is not null)
                {
                    writer.SetKeySecurity(Hkcu(tree + @"\" + key), Dacl, Sddl(sddl));
                }
            }
        }

        foreach ((RegistrySecurityInformation information, string sddl) in test.Requests)
        {
            writer.ApplyKeySecurity(Hkcu(top + @"\Engine\K"), information, Sddl(sddl));
            RegistryLinkFixture.SetDaclThroughWindows(top + @"\Windows\K", (uint)information, DaclOf(sddl));

            foreach (string key in keys)
            {
                Assert.AreEqual(
                    WithoutRepeats(Presented(top + @"\Windows", key)),
                    WithoutRepeats(Presented(top + @"\Engine", key)),
                    $"{caseName}: {key} after {sddl}");
            }
        }
    });

    [TestMethod]
    public void ApplyThatPassesNothingDownWritesNoSubkey() => Run((top, writer) =>
    {
        string key = SeedTree(top, writer, @"K\C\G", @"K\Locked");

        // Nobody but the owner can read this one, and OWNER RIGHTS takes the implicit right away from the owner.
        writer.SetKeySecurity(Hkcu(key + @"\Locked"), Dacl, Sddl("D:(A;;SDWD;;;ME)(A;;SD;;;OW)"));
        string before = Stored(key + @"\C");
        var written = new List<string>();

        writer.ApplyKeySecurity(Hkcu(key), Dacl, Sddl("D:AR(A;;KR;;;WD)"), progress: Collect(written));

        CollectionAssert.AreEqual(new[] { "K" }, written);
        Assert.AreEqual(before, Stored(key + @"\C"));
    });

    [TestMethod]
    public void ApplyRemovesALeftoverInheritedEntry() => Run((top, writer) =>
    {
        string key = SeedTree(top, writer, @"K\C");
        writer.SetKeySecurity(
            Hkcu(key + @"\C"),
            Dacl,
            Sddl("D:AI(A;CIID;KR;;;WD)(A;CIID;KA;;;ME)(A;CIID;KR;;;BU)"));

        writer.ApplyKeySecurity(Hkcu(key), Dacl, Sddl("D:AR(A;;KR;;;SY)"));

        Assert.AreEqual("D:(A;CIID;KA;;;ME)(A;CIID;KR;;;BU)", Presented(key, "C"));
    });

    [TestMethod]
    public void ApplyReportsTheSubkeyThatRefusesTheChange() => Run((top, writer) =>
    {
        if (IsElevated())
        {
            Assert.Inconclusive("Elevated: the owner's override gives WRITE_DAC back, so the refusal cannot be seen.");
        }

        string key = SeedTree(top, writer, @"K\A\Below", @"K\B", @"K\C\G");
        string refusing = key + @"\B";
        try
        {
            writer.SetKeySecurity(
                Hkcu(refusing),
                Dacl,
                Sddl("D:(D;;WD;;;ME)(A;;KR;;;OW)(A;CI;KA;;;ME)(A;CI;KR;;;BU)"));
            writer.CreateKey(Hkcu(refusing + @"\Under"));
            string before = Stored(refusing);
            string underBefore = Stored(refusing + @"\Under");

            RegistrySecurityWalkException error = Assert.ThrowsExactly<RegistrySecurityWalkException>(
                () => writer.ApplyKeySecurity(Hkcu(key), Dacl, Sddl("D:AR(A;CI;KR;;;WD)")));

            Assert.HasCount(1, error.Failures);
            Assert.AreEqual(Hkcu(refusing), error.Failures[0].Path);
            Assert.AreEqual(ErrorAccessDenied, error.Failures[0].Win32Error);
            Assert.AreEqual(before, Stored(refusing));
            Assert.AreEqual(underBefore, Stored(refusing + @"\Under"));
            StringAssert.Contains(Presented(key, @"A\Below"), "(A;CIID;KR;;;WD)", StringComparison.Ordinal);
            StringAssert.Contains(Presented(key, @"C\G"), "(A;CIID;KR;;;WD)", StringComparison.Ordinal);
        }
        finally
        {
            writer.DeleteKey(Hkcu(refusing), recursive: true);
        }
    });

    [TestMethod]
    public void ApplyReachesTheKeysBelowASubkeyThatLosesTheListRight() => Run((top, writer) =>
    {
        string key = SeedTree(top, writer, @"K\C\G");

        // The entry for the user stays on the selected key, so its subkeys end without any entry for the user.
        writer.ApplyKeySecurity(Hkcu(key), ProtectedDacl, Sddl("D:PAR(A;;KA;;;ME)(A;CI;KR;;;WD)"));

        // The owner can still read the security of both keys.
        Assert.AreEqual("D:(A;CIID;KR;;;WD)", Presented(key, "C"));
        Assert.AreEqual("D:(A;CIID;KR;;;WD)", Presented(key, @"C\G"));
    });

    [TestMethod]
    public void ApplyCanBeCancelledBetweenSubkeys() => Run((top, writer) =>
    {
        string key = SeedTree(top, writer, @"K\A", @"K\B", @"K\C");
        using var cancel = new CancellationTokenSource();
        var written = new List<string>();
        var progress = new SynchronousProgress(value =>
        {
            written.Add(value.Path.Components[^1]);
            Assert.AreEqual(written.Count, value.KeysChanged);
            if (written.Count == 2)
            {
                cancel.Cancel();
            }
        });

        Assert.ThrowsExactly<OperationCanceledException>(() => writer.ApplyKeySecurity(
            Hkcu(key), Dacl, Sddl("D:AR(A;CI;KR;;;WD)"), RegistrySecurityApplyOptions.None, progress, cancel.Token));

        CollectionAssert.AreEqual(new[] { "K", "A" }, written);
        StringAssert.Contains(Presented(key, "A"), "WD", StringComparison.Ordinal);
        Assert.IsFalse(Presented(key, "B").Contains("WD", StringComparison.Ordinal));
    });

    [TestMethod]
    public void ReplaceGivesSubkeysOnlyInheritedEntries() => Run((top, writer) =>
    {
        string key = SeedTree(top, writer, @"K\C\G");
        writer.SetKeySecurity(Hkcu(key + @"\C"), ProtectedDacl, Sddl("D:P(A;CI;KA;;;ME)(A;;KR;;;SY)"));

        writer.ApplyKeySecurity(
            Hkcu(key),
            Dacl,
            Sddl("D:AR(A;CI;KR;;;WD)"),
            RegistrySecurityApplyOptions.ReplaceSubkeyPermissions);

        const string Inherited = "D:(A;CIID;KR;;;WD)(A;CIID;KA;;;ME)(A;CIID;KR;;;BU)";
        Assert.AreEqual("D:(A;CI;KR;;;WD)(A;CIID;KA;;;ME)(A;CIID;KR;;;BU)", Presented(top, "K"));
        Assert.AreEqual(Inherited, Presented(key, "C"));
        Assert.AreEqual(Inherited, Presented(key, @"C\G"));
    });

    [TestMethod]
    public void OwnerWalkGoesOnBelowASubkeyThatRefuses() => Run((top, writer) =>
    {
        if (IsElevated())
        {
            Assert.Inconclusive("Elevated: the take-ownership privilege opens the key, so the refusal cannot be seen.");
        }

        string key = SeedTree(top, writer, @"K\A\Below", @"K\C");
        string refusing = key + @"\A";
        try
        {
            writer.SetKeySecurity(Hkcu(refusing), ProtectedDacl, Sddl("D:P(D;;WDWO;;;ME)(A;;KR;;;OW)(A;;KA;;;ME)"));
            var written = new List<string>();

            RegistrySecurityWalkException error = Assert.ThrowsExactly<RegistrySecurityWalkException>(
                () => writer.ApplyKeySecurity(
                    Hkcu(key),
                    Dacl | RegistrySecurityInformation.Owner,
                    Sddl("O:MED:AR(A;CI;KR;;;WD)"),
                    RegistrySecurityApplyOptions.ReplaceSubkeyPermissions | RegistrySecurityApplyOptions.ReplaceSubkeyOwner,
                    Collect(written)));

            Assert.HasCount(1, error.Failures);
            Assert.AreEqual(Hkcu(refusing), error.Failures[0].Path);

            // The user takes the branch over, so each key gets the owner first. The key below the one that refuses both
            // parts keeps its entries, because it inherits from that one, and still gets the owner.
            CollectionAssert.AreEqual(new[] { "K", "K", "Below", "C", "C" }, written);
        }
        finally
        {
            writer.DeleteKey(Hkcu(refusing), recursive: true);
        }
    });

    [TestMethod]
    public void TakingOwnershipOpensASubkeyThatRefusedThePermissions() => Run((top, writer) =>
    {
        string key = SeedTree(top, writer, @"K\A\Below");
        writer.SetKeySecurity(
            Hkcu(key + @"\A"),
            ProtectedDacl,
            Sddl("D:P(D;;WD;;;ME)(A;;KR;;;OW)(A;;KA;;;ME)"));

        writer.ApplyKeySecurity(
            Hkcu(key),
            Dacl | RegistrySecurityInformation.Owner,
            Sddl("O:MED:AR(A;CI;KR;;;WD)"),
            RegistrySecurityApplyOptions.ReplaceSubkeyPermissions | RegistrySecurityApplyOptions.ReplaceSubkeyOwner);

        const string Inherited = "D:(A;CIID;KR;;;WD)(A;CIID;KA;;;ME)(A;CIID;KR;;;BU)";
        Assert.AreEqual(Inherited, Presented(key, "A"));
        Assert.AreEqual(Inherited, Presented(key, @"A\Below"));
    });

    [TestMethod]
    public void ConditionOfACreatorEntryIsKept()
    {
        const string Condition = "(Exists WIN://SYSAPPID)";
        InheritedEntriesUpdate? update = RegistrySecurityInheritance.UpdateInheritedEntries(
            Sddl("O:MEG:MED:(A;CI;KA;;;ME)"),
            Sddl("D:(A;CI;KA;;;ME)"),
            Sddl($"D:(XA;CIIO;GA;;;CO;{Condition})"),
            Dacl);

        Assert.AreEqual(
            $"D:(XA;ID;KA;;;ME;{Condition})(XA;CIIOID;GA;;;CO;{Condition})",
            Text(update!.Descriptor, AccessControlSections.Access));
    }

    [TestMethod]
    public void SubkeyEntriesAreNotDoubledWhenTheOldParentIsUnknown()
    {
        InheritedEntriesUpdate? update = RegistrySecurityInheritance.UpdateInheritedEntries(
            Sddl("O:MEG:MED:(A;;KR;;;SY)(A;CI;KA;;;ME)(A;CI;KR;;;BU)"),
            oldParent: null,
            Sddl("D:(A;CI;KA;;;ME)(A;CI;KR;;;BU)(A;CI;KR;;;WD)"),
            Dacl);

        Assert.AreEqual(
            "D:(A;;KR;;;SY)(A;CIID;KA;;;ME)(A;CIID;KR;;;BU)(A;CIID;KR;;;WD)",
            Text(update!.Descriptor, AccessControlSections.Access));
        Assert.AreEqual(Dacl, update.Changed);
    }

    [TestMethod]
    public void SubkeyWithoutADaclIsLeftAlone()
    {
        Assert.IsNull(RegistrySecurityInheritance.UpdateInheritedEntries(
            Sddl("O:MEG:ME"),
            Sddl("D:(A;CI;KA;;;ME)"),
            Sddl("D:(A;CI;KA;;;ME)(A;CI;KR;;;WD)"),
            Dacl));
    }

    [TestMethod]
    public void MarkingKeepsAnOwnEntryNextToAnEqualInheritedOne()
    {
        byte[] marked = RegistrySecurityPresentation.MarkInheritedEntries(
            Sddl("D:AI(A;CI;KR;;;BU)(A;CIID;KA;;;ME)(A;CIID;KR;;;BU)"),
            Sddl(BaseDacl));

        Assert.AreEqual("D:(A;CI;KR;;;BU)(A;CIID;KA;;;ME)(A;CIID;KR;;;BU)", Text(marked, AccessControlSections.Access));
    }

    [TestMethod]
    public void AuditEntriesFollowTheParent()
    {
        byte[] child = Sddl("O:MEG:MED:(A;CI;KA;;;ME)S:(AU;SA;KW;;;SY)(AU;CISAFA;KA;;;WD)");
        InheritedEntriesUpdate? added = RegistrySecurityInheritance.UpdateInheritedEntries(
            child,
            Sddl("S:(AU;CISAFA;KA;;;WD)"),
            Sddl("S:(AU;CISAFA;KA;;;WD)(AU;CIFA;KR;;;BU)(AU;CIIOSA;GW;;;CO)"),
            RegistrySecurityInformation.Sacl);

        // The audit flags stay on every copy, and the DACL is not part of the change.
        Assert.AreEqual(
            "S:(AU;SA;KW;;;SY)(AU;CIIDSAFA;KA;;;WD)(AU;CIIDFA;KR;;;BU)(AU;IDSA;KW;;;ME)(AU;CIIOIDSA;GW;;;CO)",
            Text(added!.Descriptor, AccessControlSections.Audit));
        Assert.AreEqual(RegistrySecurityInformation.Sacl, added.Changed);

        InheritedEntriesUpdate? removed = RegistrySecurityInheritance.UpdateInheritedEntries(
            added.Descriptor,
            Sddl("S:(AU;CISAFA;KA;;;WD)(AU;CIFA;KR;;;BU)(AU;CIIOSA;GW;;;CO)"),
            Sddl("S:"),
            RegistrySecurityInformation.Sacl);
        Assert.AreEqual("S:(AU;SA;KW;;;SY)", Text(removed!.Descriptor, AccessControlSections.Audit));

        // A subkey that has no audit list yet gets one.
        InheritedEntriesUpdate? first = RegistrySecurityInheritance.UpdateInheritedEntries(
            Sddl("O:MEG:MED:(A;CI;KA;;;ME)"),
            Sddl("D:"),
            Sddl("S:(AU;CISA;KA;;;WD)"),
            RegistrySecurityInformation.Sacl);
        Assert.AreEqual("S:(AU;CIIDSA;KA;;;WD)", Text(first!.Descriptor, AccessControlSections.Audit));

        // A protected audit list does not follow, and neither does a list with the same entries.
        Assert.IsNull(RegistrySecurityInheritance.UpdateInheritedEntries(
            Sddl("O:MEG:MES:P(AU;SA;KW;;;SY)"),
            Sddl("S:"),
            Sddl("S:(AU;CISA;KA;;;WD)"),
            RegistrySecurityInformation.Sacl));
        Assert.IsNull(RegistrySecurityInheritance.UpdateInheritedEntries(
            child,
            Sddl("S:(AU;CISAFA;KA;;;WD)"),
            Sddl("S:(AU;CISAFA;KA;;;WD)"),
            RegistrySecurityInformation.Sacl));
    }

    /// <summary>Elevated: audit entries through the registry. Reading and writing them needs SeSecurityPrivilege.</summary>
    [TestMethod]
    [TestCategory("Elevated")]
    public void ApplyPassesAuditEntriesDown() => Run((top, writer) =>
    {
        RequireElevation();
        string key = SeedTree(top, writer, @"K\C\G");
        const RegistrySecurityInformation Sacl = RegistrySecurityInformation.Sacl;

        writer.ApplyKeySecurity(Hkcu(key), Sacl | Dacl, Sddl("D:AR(A;CI;KR;;;WD)S:AR(AU;CISA;KW;;;WD)"));
        foreach (string relative in new[] { "C", @"C\G" })
        {
            Assert.AreEqual("S:(AU;CIIDSA;KW;;;WD)", Text(Reader.GetKeySecurity(Hkcu(key + @"\" + relative), Sacl), AccessControlSections.Audit));
            StringAssert.Contains(Presented(key, relative), "(A;CIID;KR;;;WD)", StringComparison.Ordinal);
        }

        writer.ApplyKeySecurity(Hkcu(key), Sacl, Sddl("S:AR"));
        Assert.IsFalse(Text(Reader.GetKeySecurity(Hkcu(key + @"\C\G"), Sacl), AccessControlSections.Audit).Contains("AU", StringComparison.Ordinal));
    });

    /// <summary>
    /// Elevated: keys of SYSTEM that give the user no right at all. SeTakeOwnershipPrivilege gives the right to write the
    /// owner and no other, so on each key the owner has to come before the permissions, and the permissions before the
    /// list of its subkeys.
    /// </summary>
    [TestMethod]
    [TestCategory("Elevated")]
    public void TakingOwnershipComesBeforeThePermissions() => Run((top, writer) =>
    {
        RequireElevation();
        string key = SeedTree(top, writer, @"K\C\G");
        string[] keys = { key, key + @"\C", key + @"\C\G" };
        try
        {
            foreach (string path in keys.Reverse())
            {
                writer.SetKeySecurity(Hkcu(path), ProtectedDacl, Sddl("D:P(A;;KR;;;SY)"));
                GiveToSystem(writer, path);
            }

            writer.ApplyKeySecurity(
                Hkcu(key),
                Dacl | RegistrySecurityInformation.Owner,
                Sddl("O:MED:AR(A;CI;KR;;;WD)"),
                RegistrySecurityApplyOptions.ReplaceSubkeyPermissions | RegistrySecurityApplyOptions.ReplaceSubkeyOwner);

            foreach (string path in keys)
            {
                Assert.AreEqual(UserSid(), OwnerOf(path));
                StringAssert.Contains(Stored(path), "WD", StringComparison.Ordinal);
            }
        }
        finally
        {
            foreach (string path in keys)
            {
                writer.SetKeySecurity(Hkcu(path), RegistrySecurityInformation.Owner, Sddl("O:ME"));
                writer.SetKeySecurity(Hkcu(path), UnprotectedDacl, Sddl("D:(A;CI;KA;;;ME)"));
            }
        }
    });

    /// <summary>Elevated: a foreign owner is written after the permissions, on the key and on its subkeys.</summary>
    [TestMethod]
    [TestCategory("Elevated")]
    public void ApplyWritesAForeignOwnerLast() => Run((top, writer) =>
    {
        RequireElevation();
        if (!Privileges.PrivilegeScope.TryEnable(out Privileges.PrivilegeScope? restore, out string? problem) || restore is null)
        {
            Assert.Inconclusive("The restore privilege is not held: " + problem);
            return;
        }

        using Privileges.PrivilegeScope scope = restore;
        string key = SeedTree(top, writer, @"K\C");
        var written = new List<string>();

        writer.ApplyKeySecurity(
            Hkcu(key),
            Dacl | RegistrySecurityInformation.Owner,
            Sddl("O:SYD:AR(A;CI;KR;;;WD)"),
            RegistrySecurityApplyOptions.ReplaceSubkeyOwner,
            Collect(written));

        Assert.AreEqual("S-1-5-18", OwnerOf(key));
        Assert.AreEqual("S-1-5-18", OwnerOf(key + @"\C"));
        StringAssert.Contains(Stored(key + @"\C"), "WD", StringComparison.Ordinal);
        CollectionAssert.AreEqual(new[] { "K", "C", "K", "C" }, written);
    });

    private static void Run(Action<string, RegistryWriter> body)
    {
        string runId = "apply-" + Guid.NewGuid().ToString("N");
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

    /// <summary>Makes the keys below a parent with <see cref="BaseDacl"/> and returns the path of K.</summary>
    private static string SeedTree(string top, RegistryWriter writer, params string[] leaves)
    {
        writer.SetKeySecurity(Hkcu(top), ProtectedDacl, Sddl(BaseDacl));
        foreach (string leaf in leaves)
        {
            string path = top;
            foreach (string name in leaf.Split('\\'))
            {
                path += @"\" + name;
                writer.CreateKey(Hkcu(path));
            }
        }

        return top + @"\K";
    }

    private static void GiveToSystem(RegistryWriter writer, string path)
    {
        if (!Privileges.PrivilegeScope.TryEnable(out Privileges.PrivilegeScope? restore, out string? problem) || restore is null)
        {
            Assert.Inconclusive("The restore privilege is not held: " + problem);
            return;
        }

        using Privileges.PrivilegeScope scope = restore;
        writer.SetKeySecurity(Hkcu(path), RegistrySecurityInformation.Owner, Sddl("O:SY"));
    }

    /// <summary>The DACL of one key as the editor shows it: inherited entries marked, without the auto-inherit bits.</summary>
    private static string Presented(string tree, string key)
    {
        RegistryPath path = Hkcu(tree + @"\" + key);
        const RegistrySecurityInformation Parts =
            RegistrySecurityInformation.Owner | RegistrySecurityInformation.Group | RegistrySecurityInformation.Dacl;
        return Text(
            RegistrySecurityPresentation.MarkInheritedEntries(
                Reader.GetKeySecurity(path, Parts),
                Reader.GetKeySecurity(path.Parent!, Dacl)),
            AccessControlSections.Access);
    }

    /// <summary>
    /// Takes away the part of an entry, for the key itself or for the keys below, that an earlier entry of the same kind
    /// for the same account gives already. SetSecurityInfo does that with the entries a key inherits.
    /// </summary>
    private static string WithoutRepeats(string sddl)
    {
        const AceFlags Inheritance = AceFlags.ContainerInherit | AceFlags.ObjectInherit;
        CommonAce[] entries = new RawSecurityDescriptor(sddl.Replace("ME)", UserSid() + ")", StringComparison.Ordinal))
            .DiscretionaryAcl!.Cast<CommonAce>().ToArray();
        var kept = new RawAcl(GenericAcl.AclRevision, entries.Length);

        for (int index = 0; index < entries.Length; index++)
        {
            CommonAce entry = entries[index];
            uint rights = RegistrySecurityInheritance.MapGeneric((uint)entry.AccessMask);
            AceFlags below = entry.AceFlags & Inheritance;
            CommonAce[] earlier = entries[..index]
                .Where(other => other.AceQualifier == entry.AceQualifier &&
                    other.SecurityIdentifier == entry.SecurityIdentifier &&
                    ((other.AceFlags ^ entry.AceFlags) & AceFlags.Inherited) == 0)
                .ToArray();
            bool here = (entry.AceFlags & AceFlags.InheritOnly) == 0 && !earlier.Any(other =>
                (other.AceFlags & AceFlags.InheritOnly) == 0 &&
                (rights & ~RegistrySecurityInheritance.MapGeneric((uint)other.AccessMask)) == 0);
            bool passed = below != 0 && !earlier.Any(other =>
                ((other.AceFlags | entry.AceFlags) & AceFlags.NoPropagateInherit) == 0 &&
                (below & ~other.AceFlags) == 0 &&
                (entry.AccessMask & ~other.AccessMask) == 0);
            if (!here && !passed)
            {
                continue;
            }

            AceFlags flags = passed ? entry.AceFlags : entry.AceFlags & ~(Inheritance | AceFlags.NoPropagateInherit);
            entry.AceFlags = here ? flags : flags | AceFlags.InheritOnly;
            kept.InsertAce(kept.Count, entry);
        }

        return WithMe(new RawSecurityDescriptor(ControlFlags.DiscretionaryAclPresent, null, null, null, kept)
            .GetSddlForm(AccessControlSections.Access));
    }

    private static string Stored(string path) =>
        new RawSecurityDescriptor(Reader.GetKeySecurity(Hkcu(path), Dacl), 0).GetSddlForm(AccessControlSections.Access);

    private static string OwnerOf(string path) =>
        new RawSecurityDescriptor(Reader.GetKeySecurity(Hkcu(path), RegistrySecurityInformation.Owner), 0).Owner!.Value;

    private static string Text(byte[] descriptor, AccessControlSections section) =>
        WithMe(AutoInheritBits().Replace(new RawSecurityDescriptor(descriptor, 0).GetSddlForm(section), "$1"));

    /// <summary>
    /// Writes ME for the current user in the entries. Windows has a short name for some accounts, such as LA for the
    /// built-in Administrator, so the name comes from Windows too.
    /// </summary>
    private static string WithMe(string sddl)
    {
        string user = new RawSecurityDescriptor("O:" + UserSid()).GetSddlForm(AccessControlSections.Owner)["O:".Length..];
        return sddl.Replace(";;;" + user, ";;;ME", StringComparison.Ordinal);
    }

    [GeneratedRegex("(?<=^[DS]:)(P?)(?:AR|AI)+")]
    private static partial Regex AutoInheritBits();

    private static byte[] Sddl(string text)
    {
        string sid = UserSid();
        var descriptor = new RawSecurityDescriptor(
            text.Replace(";ME)", $";{sid})", StringComparison.Ordinal)
                .Replace("O:ME", "O:" + sid, StringComparison.Ordinal)
                .Replace("G:ME", "G:" + sid, StringComparison.Ordinal));
        byte[] binary = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(binary, 0);
        return binary;
    }

    private static byte[] DaclOf(string sddl)
    {
        RawAcl dacl = new RawSecurityDescriptor(Sddl(sddl), 0).DiscretionaryAcl!;
        byte[] binary = new byte[dacl.BinaryLength];
        dacl.GetBinaryForm(binary, 0);
        return binary;
    }

    private static void RequireElevation()
    {
        if (!IsElevated())
        {
            Assert.Inconclusive("Not elevated: this test runs only through the elevated runner.");
        }
    }

    private static bool IsElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static string UserSid()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User!.Value;
    }

    private static RegistryPath Hkcu(string relative) => RegistryPath.Parse(@"HKCU\" + relative);

    private static SynchronousProgress Collect(List<string> names) => new(value => names.Add(value.Path.Components[^1]));

    private sealed class SynchronousProgress(Action<KeySecurityProgress> report) : IProgress<KeySecurityProgress>
    {
        public void Report(KeySecurityProgress value) => report(value);
    }
}
#endif

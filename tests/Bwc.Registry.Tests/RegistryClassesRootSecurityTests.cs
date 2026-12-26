using System.Runtime.InteropServices;
using System.Security.AccessControl;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Win32.Foundation;
using Windows.Win32.System.Registry;

namespace Bwc.Registry.Tests;

/// <summary>
/// Security changes on a path under HKEY_CLASSES_ROOT, the view of the classes of the user and of the computer.
/// docs/failure-modes/permissions.md section 49. The tests read the real classes and write nothing: the write policy
/// refuses every call, and it is asked before the first write.
/// </summary>
[TestClass]
public sealed partial class RegistryClassesRootSecurityTests
{
    private const string UserClasses = @"HKCU\Software\Classes";
    private const string MachineClasses = @"HKLM\Software\Classes";
    private const int KeyNameInformation = 3;

    private static readonly RegistryReader Reader = new();
    private static readonly RegistryNameComparer Names = RegistryNameComparer.Instance;

    /// <summary>The calls that write security. Each one gets the path that the user selected.</summary>
    private static readonly (string Name, Action<RegistryWriter, RegistryPath, byte[]> Run)[] Calls =
    [
        ("ApplyKeySecurity", (writer, path, descriptor) => writer.ApplyKeySecurity(
            path,
            RegistrySecurityInformation.Dacl | RegistrySecurityInformation.Owner,
            descriptor,
            RegistrySecurityApplyOptions.ReplaceSubkeyPermissions | RegistrySecurityApplyOptions.ReplaceSubkeyOwner)),
        ("SetKeySecurity with the subkeys", (writer, path, descriptor) => writer.SetKeySecurity(
            path, descriptor, RegistrySecurityInformation.Dacl, propagateToSubkeys: true)),
        ("SetKeyOwnerTree", (writer, path, descriptor) => writer.SetKeyOwnerTree(path, descriptor)),
        ("SetKeySecurity", (writer, path, descriptor) => writer.SetKeySecurity(
            path, RegistrySecurityInformation.Dacl, descriptor)),
    ];

    /// <summary>
    /// For every key that both hives have: the key that is written is the one that the view opens, and none of the subkeys
    /// that the walk lists on that path is only in the other hive. For a subkey that only the computer has, the parent
    /// is the key of the computer as well. The permission window finds the same key.
    /// </summary>
    [TestMethod]
    public void SecurityWritesStayInOneHive()
    {
        List<string> both = KeysInBothHives();
        int machineOnlySeen = 0;

        foreach (string key in both)
        {
            RegistryPath view = Path("HKCR", key);
            string[] user = SubkeyNames(Path(UserClasses, key));
            string[] machineOnly = SubkeyNames(Path(MachineClasses, key)).Except(user, Names).ToArray();
            RegistryPath written = PathThatIsWritten(view);

            Assert.AreEqual(NameOfOpenedKey(view), NameOfOpenedKey(written), $"{key} is another key than the view opens");
            Assert.AreEqual(written, Reader.FindStoredPath(view), "the permission window shows another key than it writes");
            string[] outside = machineOnly.Intersect(SubkeyNames(written), Names).ToArray();
            Assert.IsEmpty(outside, $"the walk of {key} would write {outside.Length} subkeys of the computer, {outside.FirstOrDefault()} first");

            if (machineOnly.Length == 0)
            {
                continue;
            }

            // The view lists the subkeys of both, so it is no list to walk.
            Assert.IsEmpty(machineOnly.Except(SubkeyNames(view), Names));
            machineOnlySeen += machineOnly.Length;

            RegistryPath child = PathThatIsWritten(view.AppendEnumeratedName(machineOnly[0]));
            Assert.AreEqual(NameOfOpenedKey(Path(MachineClasses, key).AppendEnumeratedName(machineOnly[0])), NameOfOpenedKey(child));
            Assert.AreEqual(
                NameOfOpenedKey(Path(MachineClasses, key)),
                NameOfOpenedKey(child.Parent!),
                $"the parent of {child} is in the other hive");
        }

        Console.WriteLine($"{both.Count} keys in both hives, {machineOnlySeen} subkeys that only the computer has.");
        if (machineOnlySeen == 0)
        {
            Assert.Inconclusive("No key of this computer is in both hives and has a subkey that only the computer has.");
        }
    }

    /// <summary>The root of the view stands for the classes of the computer, with their security and their subkeys.</summary>
    [TestMethod]
    public void SecurityWriteOfTheRootStaysInTheClassesOfTheComputer()
    {
        const RegistrySecurityInformation Parts =
            RegistrySecurityInformation.Owner | RegistrySecurityInformation.Group | RegistrySecurityInformation.Dacl;
        RegistryPath root = RegistryPath.Parse("HKCR");
        RegistryPath written = PathThatIsWritten(root);

        CollectionAssert.AreEqual(Reader.GetKeySecurity(root, Parts), Reader.GetKeySecurity(written, Parts));
        CollectionAssert.AreEquivalent(SubkeyNames(RegistryPath.Parse(MachineClasses)), SubkeyNames(written));
    }

    /// <summary>The rule itself, with answers that this computer does not give.</summary>
    [TestMethod]
    public void StoredPathFollowsTheHives()
    {
        RegistryPath userHive = RegistryPath.Parse(@"HKU\S-1-5-18_Classes");
        string oddNames = @"..\" + new string('n', RegistryPath.MaxEnumeratedNameLength) + @"\.";
        (WIN32_ERROR Answer, string Expected)[] answers =
        [
            (WIN32_ERROR.ERROR_SUCCESS, UserClasses),
            (WIN32_ERROR.ERROR_ACCESS_DENIED, UserClasses),
            (WIN32_ERROR.ERROR_KEY_DELETED, UserClasses),
            (WIN32_ERROR.ERROR_FILE_NOT_FOUND, MachineClasses),
            (WIN32_ERROR.ERROR_PATH_NOT_FOUND, MachineClasses),
        ];

        foreach (string key in new[] { "CLSID", @"CLSID\{1}\InprocServer32", @"Wow6432Node\CLSID", oddNames })
        {
            foreach ((WIN32_ERROR answer, string expected) in answers)
            {
                var asked = new List<RegistryPath>();
                RegistryPath stored = ClassesRootView.StoredPath(Path("HKCR", key), userHive, Answering(asked, answer));

                Assert.AreEqual(Path(expected, key), stored, $"{key} after {answer}");
                Assert.AreEqual(Path(@"HKU\S-1-5-18_Classes", key), asked.Single());
            }
        }

        var none = new List<RegistryPath>();
        Assert.AreEqual(
            RegistryPath.Parse(MachineClasses),
            ClassesRootView.StoredPath(RegistryPath.Parse("HKCR"), userHive, Answering(none, WIN32_ERROR.ERROR_SUCCESS)));
        Assert.IsEmpty(none);

        foreach (string path in new[]
            { @"HKU\S-1-5-18_Classes\CLSID", UserClasses + @"\CLSID", MachineClasses + @"\CLSID", "HKCC", @"HKCC\Software" })
        {
            Assert.AreEqual(RegistryPath.Parse(path), Reader.FindStoredPath(RegistryPath.Parse(path)));
        }
    }

    /// <summary>The classes of this computer say nothing about a remote one, so the path is refused as it is.</summary>
    [TestMethod]
    public void StoredPathOfARemoteReaderIsUnchanged()
    {
        RegistryPath selected = RegistryPath.Parse(@"HKCR\CLSID");
        using RemoteRegistryConnection connection = RemoteRegistryConnection.CreateForTesting(
            "127.0.0.1",
            SafeRegistryKeyHandle.FromPredefined(RegistryRoot.LocalMachine),
            SafeRegistryKeyHandle.FromPredefined(RegistryRoot.Users));
        var policy = new RefuseAndNote();

        Assert.AreEqual(selected, connection.CreateReader().FindStoredPath(selected));
        Assert.ThrowsExactly<RegistryOperationException>(
            () => connection.CreateStore(policy).Writer.ApplyKeySecurity(selected, RegistrySecurityInformation.Dacl, Descriptor()));
        Assert.AreEqual(selected, policy.Asked.Single());
    }

    /// <summary>Asks each call for its first key and expects the same one from all of them.</summary>
    private static RegistryPath PathThatIsWritten(RegistryPath selected)
    {
        byte[] descriptor = Descriptor();
        var paths = new List<RegistryPath>();
        foreach ((string name, Action<RegistryWriter, RegistryPath, byte[]> run) in Calls)
        {
            var policy = new RefuseAndNote();
            RegistryOperationException refusal = Assert.ThrowsExactly<RegistryOperationException>(
                () => run(new RegistryWriter(policy), selected, descriptor));

            Assert.AreSame(policy.Refusal, refusal, name);
            Assert.HasCount(1, policy.Asked, name);
            paths.Add(policy.Asked[0]);
            Assert.AreEqual(paths[0], policy.Asked[0], name);
        }

        return paths[0];
    }

    private static Func<RegistryPath, WIN32_ERROR> Answering(List<RegistryPath> asked, WIN32_ERROR answer) => path =>
    {
        asked.Add(path);
        return answer;
    };

    /// <summary>The paths below the two classes keys that exist in both, found from the top down.</summary>
    private static List<string> KeysInBothHives()
    {
        var found = new List<string>();
        var open = new Queue<string>([string.Empty]);
        while (open.TryDequeue(out string? parent))
        {
            foreach (string name in SubkeyNames(Path(UserClasses, parent)).Intersect(SubkeyNames(Path(MachineClasses, parent)), Names))
            {
                string key = parent.Length == 0 ? name : parent + @"\" + name;
                found.Add(key);
                open.Enqueue(key);
            }
        }

        return found;
    }

    private static string[] SubkeyNames(RegistryPath path)
    {
        try
        {
            return Reader.EnumerateSubKeyNames(path).ToArray();
        }
        catch (RegistryOperationException error) when (error.Win32Error is 2 or 5)
        {
            return [];
        }
    }

    private static RegistryPath Path(string root, string key)
    {
        RegistryPath path = RegistryPath.Parse(root);
        return key.Length == 0 ? path : key.Split('\\').Aggregate(path, (parent, name) => parent.AppendEnumeratedName(name));
    }

    /// <summary>The name that the system itself has for the key that this path opens, or the error of the open.</summary>
    private static unsafe string NameOfOpenedKey(RegistryPath path)
    {
        WIN32_ERROR error = NativeRegistry.TryOpenKey(path, REG_SAM_FLAGS.KEY_READ, null, out SafeRegistryKeyHandle? handle);
        if (error != WIN32_ERROR.ERROR_SUCCESS)
        {
            return $"error {(int)error}";
        }

        using SafeRegistryKeyHandle key = handle!;
        byte[] buffer = new byte[0x11000];
        fixed (byte* start = buffer)
        {
            Assert.AreEqual(0, NtQueryKey(key, KeyNameInformation, start, (uint)buffer.Length, out _));
            return new string((char*)(start + sizeof(uint)), 0, (int)(*(uint*)start / sizeof(char))).ToUpperInvariant();
        }
    }

    private static byte[] Descriptor()
    {
        var descriptor = new RawSecurityDescriptor("O:BAG:BAD:AR(A;CI;KR;;;WD)");
        byte[] binary = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(binary, 0);
        return binary;
    }

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQueryKey(SafeHandle key, int informationClass, byte* information, uint length, out uint resultLength);

    /// <summary>Refuses every write and keeps the path, so a test sees the key that a call is about to write.</summary>
    private sealed class RefuseAndNote : IRegistryWritePolicy
    {
        public List<RegistryPath> Asked { get; } = [];

        public RegistryOperationException? Refusal { get; private set; }

        public bool AllowsLinkValues => false;

        public void EnsureWriteAllowed(string? computerName, RegistryPath path, RegistryWriteOperation operation)
        {
            Asked.Add(path);
            Refusal = new RegistryOperationException(operation.ToString(), path, 5, "This test writes nothing.");
            throw Refusal;
        }
    }
}

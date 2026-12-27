using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Harness;

/// <summary>
/// Keeps every Gpedit, Services, Security Policy and Console test out of the ship step of the full gate, because those
/// tests drive seams that only the E2E flavor has (docs/failure-modes/e2e-harness.md, section 45). A test belongs to
/// the group when its class lives in one of the corresponding folders, carries its category or namespace, or when a
/// class in any other project file calls one of the tool run helpers. A new file in those folders cannot be missed.
/// Source files are read from the repository, nothing is started.
/// </summary>
[TestClass]
public sealed class CategoryGuardTests
{
    private const string E2EOnly = "E2EOnly";
    private static readonly Regex SeamOpenCall = new(@"\b(?:ListRun|ShellRun|GpeditRun|ServicesRun|SecpolRun|TaskschdRun)\.Open\(", RegexOptions.CultureInvariant);
    private const string GuardCall = "E2EGuards.RequireE2EOnlyFlavor(";
    private static readonly string[] GroupFolders = ["Gpedit", "Services", "Secpol", "Taskschd", "Console"];
    private static readonly string[] GroupCategories = ["Gpedit", "Services", "Secpol", "Taskschd", "Console"];
    private static readonly string[] GroupNamespaces = ["Bwc.E2E.Gpedit", "Bwc.E2E.Services", "Bwc.E2E.Secpol", "Bwc.E2E.Taskschd", "Bwc.E2E.ConsoleFrame", "Bwc.E2E.Console"];

    // Tests that were run in the ship flavor and pass there. A test that needs a seam is E2EOnly and not listed here.
    private static readonly string[] ShipAllowlist =
    [
        "Gpedit_Smoke_WindowOpens",
        "Gpedit_Tree_SystemTemplates",
        // Reads the real policy object without elevation and presses only Cancel.
        // It passed in the ship runs of arm64 and x64 (2026-11-23).
        "Gpedit_ReadOnly_Notice",
        // Reads local Win32_Service rows and cancels one General sheet without writes; passed x64 ship (2026-12-01).
        "ServicesShipReadOnly_ListMatchesLocalWin32ServiceEnumeration",
        // Checks of the support code for the live cases. They use sandbox files and keys and start no app.
        // They passed in the ship runs of x64 (2026-12-22 and 2026-12-23).
        "SecpolLiveCaseSupport_GatesStopACaseWithoutAFailedCheck",
        "SecpolLiveCaseSupport_GpoTreeSnapshotRestoresBytesAndFolders",
        "SecpolLiveCaseSupport_IncompleteSnapshotRefusesToRestore",
        "SecpolLiveCaseSupport_PolFileReaderKeepsRawRecords",
        "SecpolLiveCaseSupport_RegistryStateRepairsOnlyAnAttributedEdit",
        "SecpolLiveCaseSupport_EvidenceRefusesOutsidePathsAndWritesOnce",
        // Calls of the firewall value checks of the engine. They start no app and write nothing.
        // They passed in the ship run of x64 (2026-12-25).
        "SecpolFirewallValidator_Addresses",
        "SecpolFirewallValidator_Drafts",
        "SecpolFirewallValidator_Ports",
        "SecpolFirewallValidator_Programs",
        "SecpolFirewallValidator_Protocols",
        "SecpolFirewallValidator_SameValue",
        "SecpolFirewallValidator_Texts",
    ];

    // This elevated test compares an e2e folder with a ship folder, so it checks the flavor of both by itself
    // (check secpol.elevated.host-flavor).
    private static readonly string[] OwnFlavorCheck = ["SecpolElevated_ReadOnlyShippingAccountPolicyMatchesNative"];

    // Statements that may stand before the flavor guard, because they only read the run's settings.
    private const string ReadOnlyStart =
        @"(?:(?:E2EConfig config = GuiGate\.Config|(?:int )?_?checkStart = E2EResults\.CheckCount);\s*)*";

    [TestMethod]
    [TestCategory("Harness")]
    public void Category_ToolTests_AreE2EOnlyOrAllowlisted()
    {
        int checkStart = E2EResults.CheckCount;
        List<(MethodInfo Method, string Id)> members = GroupMethods();

        E2EResults.Record(
            "category.guard.members",
            members.Count > 0,
            $"found {members.Count} test method(s) in the group of {string.Join(", ", GroupFolders)}.");

        List<string> sources = [.. ProjectSources(GuiGate.Config.RepoRoot).Values];
        var missing = members
            .Where(m => !HasE2EOnly(m.Method) && !ShipAllowlist.Contains(m.Method.Name, StringComparer.Ordinal))
            .Where(m => SourceOf(sources, m.Method) is not { } text || !IsOnlyInTheShippingBuild(text, m.Method.Name))
            .Select(m => m.Id)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        E2EResults.Record(
            "category.guard.e2eonly",
            missing.Count == 0,
            missing.Count == 0
                ? "every test of the group is E2EOnly or allowlisted."
                : $"{missing.Count} test(s) without E2EOnly and not allowlisted: {string.Join(", ", missing)}.");

        var stale = ShipAllowlist
            .Where(name => !members.Any(m => m.Method.Name == name) || members.Any(m => m.Method.Name == name && HasE2EOnly(m.Method)))
            .ToList();
        E2EResults.Record(
            "category.guard.allowlist",
            stale.Count == 0,
            stale.Count == 0
                ? $"the allowlist names {ShipAllowlist.Length} existing ship test(s)."
                : $"allowlist entries that no longer exist or are E2EOnly already: {string.Join(", ", stale)}.");

        Finish(checkStart, "Category guard failed");
    }

    [TestMethod]
    [TestCategory("Harness")]
    public void Category_E2EOnlyTestsOfTheGroup_CallTheFlavorGuardFirst()
    {
        int checkStart = E2EResults.CheckCount;
        List<string> sources = [.. ProjectSources(GuiGate.Config.RepoRoot).Values];
        List<(MethodInfo Method, string Id)> members = GroupMethods()
            .Where(m => HasE2EOnly(m.Method) && !OwnFlavorCheck.Contains(m.Method.Name, StringComparer.Ordinal))
            .ToList();

        var unguarded = new List<string>();
        foreach ((MethodInfo method, string id) in members)
        {
            if (SourceOf(sources, method) is not { } text || !StartsWithGuard(text, method.Name))
            {
                unguarded.Add(id);
            }
        }

        unguarded.Sort(StringComparer.Ordinal);
        E2EResults.Record(
            "category.guard.flavor-call",
            unguarded.Count == 0,
            unguarded.Count == 0
                ? $"{members.Count} E2EOnly test(s) of the group start with {GuardCall}...)."
                : $"{unguarded.Count} E2EOnly test(s) do not start with the flavor guard: {string.Join(", ", unguarded)}.");

        Finish(checkStart, "Category guard (flavor call) failed");
    }

    // The file that has the class and the method. A partial class has several files.
    private static string? SourceOf(List<string> sources, MethodInfo method) =>
        sources.FirstOrDefault(text =>
            Regex.IsMatch(text, $@"\bclass\s+{Regex.Escape(method.DeclaringType!.Name)}\b") &&
            Regex.IsMatch(text, $@"\b{Regex.Escape(method.Name)}\s*\("));

    // The method stands in a part of the file that the E2E flavor of this project does not compile.
    private static bool IsOnlyInTheShippingBuild(string text, string name)
    {
        var open = new Stack<bool>();
        foreach (string line in text[..Regex.Match(text, $@"\b{Regex.Escape(name)}\s*\(").Index].Split('\n'))
        {
            string directive = line.Trim();
            if (directive.StartsWith("#if ", StringComparison.Ordinal))
            {
                open.Push(directive == "#if !BWC_E2E");
            }
            else if (directive == "#endif")
            {
                _ = open.Pop();
            }
            else if (directive == "#else")
            {
                // The other part of "#if BWC_E2E" is not used by any test, so it is judged like common code.
                _ = open.Pop();
                open.Push(false);
            }
        }

        return open.Contains(true);
    }

    // The body of the method starts with the guard, or the method is one call of a method of the same file that does.
    private static bool StartsWithGuard(string text, string name)
    {
        string start = $@"\b{Regex.Escape(name)}\s*\(";
        if (Regex.IsMatch(text, $@"{start}[^()]*\)\s*\{{\s*{ReadOnlyStart}{Regex.Escape(GuardCall)}"))
        {
            return true;
        }

        Match call = Regex.Match(text, $@"{start}\s*\)\s*=>\s*([A-Za-z_][A-Za-z0-9_]*)\(");
        return call.Success && call.Groups[1].Value != name && StartsWithGuard(text, call.Groups[1].Value);
    }

    private static void Finish(int checkStart, string title)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"{title}:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static bool HasE2EOnly(MethodInfo method) =>
        method.GetCustomAttributes<TestCategoryAttribute>(inherit: true)
            .Concat(method.DeclaringType!.GetCustomAttributes<TestCategoryAttribute>(inherit: true))
            .Any(a => a.TestCategories.Contains(E2EOnly, StringComparer.Ordinal));

    // Source text of every .cs file in the group folders, and of every other .cs file under tests/Bwc.E2E that opens a
    // console seam run, by relative path. The classes of those files belong to the group.
    private static Dictionary<string, string> GroupSources(string root)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in GroupFolders)
        {
            string path = Path.Combine(root, "tests", "Bwc.E2E", folder);
            Assert.IsTrue(Directory.Exists(path), $"The test folder '{path}' does not exist.");
            foreach (string file in Directory.EnumerateFiles(path, "*.cs", SearchOption.AllDirectories))
            {
                result[Path.GetRelativePath(root, file)] = File.ReadAllText(file);
            }
        }

        foreach ((string file, string text) in ProjectSources(root))
        {
            if (SeamOpenCall.IsMatch(text))
            {
                result[file] = text;
            }
        }

        return result;
    }

    // Source text of every .cs file of the project by relative path, without the build folders.
    private static Dictionary<string, string> ProjectSources(string root) =>
        Directory.EnumerateFiles(Path.Combine(root, "tests", "Bwc.E2E"), "*.cs", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file))
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .ToDictionary(file => file, file => File.ReadAllText(Path.Combine(root, file)), StringComparer.OrdinalIgnoreCase);

    // Every test method of the group with a readable id (Class.Method). The group is the union of the three rules.
    private static List<(MethodInfo Method, string Id)> GroupMethods()
    {
        Dictionary<string, string> sources = GroupSources(GuiGate.Config.RepoRoot);
        var folderClasses = new HashSet<string>(StringComparer.Ordinal);
        foreach (string text in sources.Values)
        {
            foreach (Match match in Regex.Matches(text, @"\bclass\s+([A-Za-z_][A-Za-z0-9_]*)"))
            {
                folderClasses.Add(match.Groups[1].Value);
            }
        }

        var list = new List<(MethodInfo, string)>();
        foreach (Type type in typeof(CategoryGuardTests).Assembly.GetTypes())
        {
            if (type.GetCustomAttribute<TestClassAttribute>(inherit: true) is null)
            {
                continue;
            }

            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (method.GetCustomAttribute<TestMethodAttribute>(inherit: true) is null)
                {
                    continue;
                }

                if (InGroup(type, method, folderClasses))
                {
                    list.Add((method, type.FullName + "." + method.Name));
                }
            }
        }

        return list;
    }

    private static bool InGroup(Type type, MethodInfo method, HashSet<string> folderClasses)
    {
        string ns = type.Namespace ?? string.Empty;
        if (GroupNamespaces.Any(g => ns == g || ns.StartsWith(g + ".", StringComparison.Ordinal)))
        {
            return true;
        }

        if (folderClasses.Contains(type.Name))
        {
            return true;
        }

        return method.GetCustomAttributes<TestCategoryAttribute>(inherit: true)
            .Concat(type.GetCustomAttributes<TestCategoryAttribute>(inherit: true))
            .Any(a => a.TestCategories.Any(c => GroupCategories.Contains(c, StringComparer.Ordinal)));
    }
}

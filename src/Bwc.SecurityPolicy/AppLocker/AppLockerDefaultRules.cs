using System.Collections.Immutable;

namespace Bwc.SecurityPolicy.AppLocker;

/// <summary>
/// The rules that "Create Default Rules" makes in the classic console. Their ids are fixed, so a second save of the same
/// rules cannot add copies. Source: "Understand AppLocker default rules" in the Microsoft documentation, and the ids
/// that the console writes.
/// </summary>
internal static class AppLockerDefaultRules
{
    private const string Everyone = "S-1-1-0";
    private const string Administrators = "S-1-5-32-544";
    private const string ProgramFiles = @"%PROGRAMFILES%\*";
    private const string Windows = @"%WINDIR%\*";

    public static ImmutableArray<AppLockerRulePolicyValue> For(AppLockerCollectionKind collection) => collection switch
    {
        AppLockerCollectionKind.Executable =>
        [
            PathRule(collection, "921cc481-6e17-4653-8f75-050b80acca20", Everyone, ProgramFiles,
                "All files located in the Program Files folder",
                "Allows members of the Everyone group to run applications that are located in the Program Files folder."),
            PathRule(collection, "a61c8b2c-a319-4cd0-9690-d2177cad7b51", Everyone, Windows,
                "All files located in the Windows folder",
                "Allows members of the Everyone group to run applications that are located in the Windows folder."),
            PathRule(collection, "fd686d83-a829-4351-8ff4-27c7de5755d2", Administrators, "*",
                "All files",
                "Allows members of the local Administrators group to run all applications."),
        ],
        AppLockerCollectionKind.WindowsInstaller =>
        [
            SignedRule(collection, "b7af7102-efde-4369-8a89-7a6a392d1473",
                "All digitally signed Windows Installer files",
                "Allows members of the Everyone group to run digitally signed Windows Installer files."),
            PathRule(collection, "5b290184-345a-4453-b184-45305f6d9a54", Everyone, @"%WINDIR%\Installer\*",
                @"All Windows Installer files in %systemdrive%\Windows\Installer",
                @"Allows members of the Everyone group to run all Windows Installer files located in %systemdrive%\Windows\Installer."),
            PathRule(collection, "64ad46ff-0d71-4fa0-a30b-3f3d30c5433d", Administrators, "*.*",
                "All Windows Installer files",
                "Allows members of the local Administrators group to run all Windows Installer files."),
        ],
        AppLockerCollectionKind.Script =>
        [
            PathRule(collection, "06dce67b-934c-454f-a263-2515c8796a5d", Everyone, ProgramFiles,
                "All scripts located in the Program Files folder",
                "Allows members of the Everyone group to run scripts that are located in the Program Files folder."),
            PathRule(collection, "9428c672-5fc3-47f4-808a-a0011f36dd2c", Everyone, Windows,
                "All scripts located in the Windows folder",
                "Allows members of the Everyone group to run scripts that are located in the Windows folder."),
            PathRule(collection, "ed97d0cb-15ff-430f-b82c-8d7832957725", Administrators, "*",
                "All scripts",
                "Allows members of the local Administrators group to run all scripts."),
        ],
        AppLockerCollectionKind.PackagedApp =>
        [
            SignedRule(collection, "a9e18c21-ff8f-43cf-b9fc-db40eed693ba",
                "All signed packaged apps",
                "Allows members of the Everyone group to run packaged apps that are signed."),
        ],
        AppLockerCollectionKind.Dll =>
        [
            PathRule(collection, "3737732c-99b7-41d4-9037-9cddfb0de0d0", Everyone, ProgramFiles,
                "All DLLs located in the Program Files folder",
                "Allows members of the Everyone group to load DLLs that are located in the Program Files folder."),
            PathRule(collection, "bac4b0bf-6f1b-40e8-8627-8545fa89c8b6", Everyone, Windows,
                "Microsoft Windows DLLs",
                "Allows members of the Everyone group to load DLLs located in the Windows folder."),
            PathRule(collection, "fe64f59f-6fca-45e5-a731-0f6715327c38", Administrators, "*",
                "All DLLs",
                "Allows members of the local Administrators group to load all DLLs."),
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(collection), collection, "Unknown AppLocker collection."),
    };

    private static AppLockerRulePolicyValue PathRule(
        AppLockerCollectionKind collection, string id, string sid, string path, string name, string description) =>
        Rule(collection, id, sid, new AppLockerPathCondition(path), name, description);

    private static AppLockerRulePolicyValue SignedRule(AppLockerCollectionKind collection, string id, string name, string description) =>
        Rule(collection, id, Everyone, new AppLockerPublisherCondition("*", "*", "*", "0.0.0.0", "*"), name, description);

    private static AppLockerRulePolicyValue Rule(
        AppLockerCollectionKind collection, string id, string sid, AppLockerRuleCondition condition, string name, string description) =>
        new(new Guid(id), collection, "(Default Rule) " + name, description, sid, AppLockerRuleAction.Allow, [condition]);
}

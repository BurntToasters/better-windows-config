using System.Text.RegularExpressions;
using Bwc.Oracle.Resources.Model;

namespace Bwc.Oracle.Resources.Managed;

/// Which managed resources belong to classic Task Scheduler. Its dialogs are in an assembly that also holds the Event
/// Viewer and the event subscriptions, so the resource streams are chosen by class name
/// (docs/failure-modes/oracle-taskschd.md, TS-2 and TS-3).
internal static partial class TaskschdForms
{
    public static readonly string[] Assemblies = ["TaskScheduler", "MIGUIControls"];

    private static readonly string[] RequiredForms =
    [
        "EditTaskDialog",
        "TriggerSwitchDialog",
        "ActionSwitchDialog",
        "CreateTaskWizard",
        "TaskHomeMainControl",
    ];

    public static void KeepTaskSchedulerForms(FormsFile forms)
    {
        foreach (ManagedResourceFile file in forms.ResourceFiles.Where(f => !IsTaskSchedulerForm(f.Name)).ToList())
        {
            forms.ResourceFiles.Remove(file);
            forms.Skipped.Add(new SkippedManagedResource { Assembly = file.Assembly, Name = file.Name, Reason = "not part of Task Scheduler" });
        }

        forms.ResourceFiles.Sort((a, b) => Compare(a.Assembly, a.Name, b.Assembly, b.Name));
        forms.Skipped.Sort((a, b) => Compare(a.Assembly, a.Name, b.Assembly, b.Name));

        List<string> problems = RequiredForms
            .Where(form => !forms.ResourceFiles.Any(f => ClassName(f.Name) == form && f.EntryCount > 0))
            .Select(form => $"the form {form} was not found")
            .ToList();
        problems.AddRange(forms.ResourceFiles.Where(f => f.Error is not null).Select(f => $"{f.Name} could not be read: {f.Error}"));
        if (problems.Count > 0)
        {
            throw new InvalidDataException("the Task Scheduler forms are incomplete: " + string.Join("; ", problems));
        }
    }

    private static bool IsTaskSchedulerForm(string resourceName) => FormName().IsMatch(ClassName(resourceName));

    /// The class name in "Microsoft.Windows.ManagementUI.CombinedControls.EditTaskDialog.en.resources".
    private static string ClassName(string resourceName)
    {
        string[] parts = resourceName.Split('.');
        int last = parts.Length - 2;
        if (last > 0 && parts[last] == "en")
        {
            last--;
        }
        return last >= 0 ? parts[last] : resourceName;
    }

    private static int Compare(string assemblyA, string nameA, string assemblyB, string nameB)
    {
        int byAssembly = string.CompareOrdinal(assemblyA, assemblyB);
        return byAssembly != 0 ? byAssembly : string.CompareOrdinal(nameA, nameB);
    }

    [GeneratedRegex(@"^(?:TaskSchedulerResource|.*Task.*|.*Trigger.*|.*Action.*|Wizard.*|ControlOn.*|BasePropertyPage|TimeSpanPicker|FullDateTimePicker|Calendar.*|CheckedListComboBox|HideDetailControl.*|FolderNameDlg|.*ComputerChooser.*|AtServiceAccountConfiguration|ConnectingToRemoteWaitForm|AddRemoveColumnsDialog|QueryFilter.*|QueryError|MIGUICommon|UIResources|EvtResources)$", RegexOptions.CultureInvariant)]
    private static partial Regex FormName();
}

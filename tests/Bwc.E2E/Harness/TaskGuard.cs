using System.Security.Cryptography;
using System.Text;
using Bwc.TaskScheduler.Tests;

namespace Bwc.E2E.Harness;

/// <summary>
/// Read-only guard for the tasks of this computer. It compares the definitions before and after the GUI tests, and it
/// fails when a test folder of this run is left. Windows changes the tasks below \Microsoft itself, for example the ones
/// of Windows Update, so a change there is only a note. No text of a task is reported.
/// </summary>
public static class TaskGuard
{
    private const string CheckId = "tasks.guard";
    private const string TestFolderPrefix = @"\BwcE2E-";
    private const string WindowsFolder = @"\Microsoft\";
    private const int IncludeHidden = 1;
    private const int MaxListed = 12;
    private static Dictionary<string, string>? _before;

    /// <summary>Takes the first snapshot. A failure shows up in <see cref="Finish"/>.</summary>
    public static void Begin()
    {
        try
        {
            _before = Capture();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _before = null;
            E2EResults.Note(CheckId, $"The first snapshot failed ({exception.GetType().Name}).");
        }
    }

    /// <summary>Compares with the first snapshot. It never throws.</summary>
    public static void Finish()
    {
        try
        {
            if (_before is null)
            {
                E2EResults.Record(CheckId, false, "The first snapshot of the tasks was never taken.");
                return;
            }

            Dictionary<string, string> after = Capture();
            string[] changed = [.. _before.Keys.Union(after.Keys, StringComparer.OrdinalIgnoreCase)
                .Where(path => _before.GetValueOrDefault(path) != after.GetValueOrDefault(path))
                .Order(StringComparer.OrdinalIgnoreCase)];
            string[] byWindows = [.. changed.Where(path => path.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase))];
            string[] others = [.. changed.Except(byWindows)];
            if (byWindows.Length > 0)
            {
                E2EResults.Note("tasks.guard.windows", $"{byWindows.Length} task(s) of Windows changed: {List(byWindows)}.");
            }

            E2EResults.Record(
                CheckId,
                others.Length == 0,
                others.Length == 0
                    ? $"All {after.Count - byWindows.Length} other tasks and test folders are as before."
                    : $"{others.Length} task(s) or test folder(s) changed: {List(others)}.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            E2EResults.Record(CheckId, false, $"The guard of the tasks failed ({exception.GetType().Name}).");
        }
    }

    private static string List(string[] paths) => string.Join("; ", paths.Take(MaxListed)) + (paths.Length > MaxListed ? $"; and {paths.Length - MaxListed} more" : string.Empty);

    /// <summary>The path of each task with the hash of its definition, and the path of each test folder.</summary>
    private static Dictionary<string, string> Capture()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Walk(RealTasks.Connect().GetFolder(@"\"));
        return found;

        void Walk(dynamic folder)
        {
            string path = folder.Path;
            if (path.StartsWith(TestFolderPrefix, StringComparison.OrdinalIgnoreCase))
            {
                found[path] = "folder";
                return;
            }

            foreach (dynamic task in folder.GetTasks(IncludeHidden))
            {
                found[(string)task.Path] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((string)task.Xml)));
            }

            foreach (dynamic child in folder.GetFolders(0))
            {
                Walk(child);
            }
        }
    }
}

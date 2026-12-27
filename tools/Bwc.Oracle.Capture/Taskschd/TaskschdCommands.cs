namespace Bwc.Oracle.Capture.Taskschd;

internal static class TaskschdCommands
{
    private const string Usage =
        "usage: Bwc.Oracle.Capture taskschd <subcommand>\n" +
        "  probe    what the Task Scheduler accepts and changes, with tasks in a folder of this run that is deleted at the end";

    internal static int Run(RepoPaths repo, string[] args)
    {
        if (args is not ["taskschd", "probe"])
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        try
        {
            return ProbeCommand.Run(repo);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"FAILED (taskschd probe): {error.GetType().Name} 0x{error.HResult:X8}: {error.Message}");
            return 1;
        }
    }
}

namespace Bwc.Oracle.Capture.Taskschd;

internal static class TaskschdCommands
{
    private const string Usage =
        "usage: Bwc.Oracle.Capture taskschd <subcommand>\n" +
        "  probe    what the Task Scheduler accepts and changes, with tasks in a folder of this run that is deleted at the end\n" +
        "  capture [step ...]  menus and dialogs of classic taskschd.msc, and two tasks that it makes in a folder of this run";

    internal static int Run(RepoPaths repo, string[] args)
    {
        if (args is not (["taskschd", "probe"] or ["taskschd", "capture", ..]))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        try
        {
            return args[1] == "probe" ? ProbeCommand.Run(repo) : CaptureCommand.Run(repo, args[2..]);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"FAILED (taskschd {args[1]}): {error.GetType().Name} 0x{error.HResult:X8}: {error.Message}");
            return 1;
        }
    }
}

using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Core.Tests;

/// <summary>Starts the logger many times on one day and checks that a start does not use up a part of its own.</summary>
internal static class LogStarts
{
    public static void AssertStartsShareParts(string logDirectory, Action initialize)
    {
        const int laterStarts = 12;
        initialize();
        Assert.IsNotNull(Log.CurrentFile, "the first start must select a file.");
        string filler = new('x', 60);
        for (int i = 0; Directory.GetFiles(logDirectory, "log-*.txt").Length < 2; i++)
        {
            Assert.IsTrue(i < 1000, "the daily file never rolled.");
            Log.Info("filler " + filler);
        }

        Log.Shutdown();
        for (int start = 1; start <= laterStarts; start++)
        {
            initialize();
            Log.Info("start " + start.ToString(CultureInfo.InvariantCulture) + ".");
            Log.Shutdown();
        }

        string[] files = Directory.GetFiles(logDirectory, "log-*.txt");
        string text = string.Concat(files.Select(File.ReadAllText));
        for (int start = 1; start <= laterStarts; start++)
        {
            Assert.IsTrue(
                text.Contains("start " + start.ToString(CultureInfo.InvariantCulture) + ".", StringComparison.Ordinal),
                "start " + start + " logged nothing; files: " + string.Join(", ", files.Select(Path.GetFileName)));
        }

        // Twelve short lines fit in the second part, so the daily file and one part are enough.
        Assert.AreEqual(2, files.Length, "a start must continue the newest part: " + string.Join(", ", files.Select(Path.GetFileName)));
    }
}

/// <summary>
/// A second copy of Bwc.Core with its own static state. Its logger shares nothing but the file with the other copy, which
/// is how two processes of one tool write one log.
/// </summary>
internal sealed class SeparateLog
{
    private readonly Assembly _core;
    private readonly Action<string> _info;
    private readonly string _name;

    public SeparateLog(string name)
    {
        _name = name;
        _core = new AssemblyLoadContext("log-" + name).LoadFromAssemblyPath(typeof(Log).Assembly.Location);
        Type log = _core.GetType("Bwc.Core.Log", throwOnError: true)!;
        Assert.AreNotEqual(typeof(Log), log, "the copy must have its own static state.");
        _info = log.GetMethod("Info")!.CreateDelegate<Action<string>>();
    }

    /// <summary>With <paramref name="elevatedRoot"/> the copy uses the checked folder path of an elevated process.</summary>
    public void Initialize(string directory, string? elevatedRoot)
    {
        Type options = _core.GetType("Bwc.Core.LogOptions", throwOnError: true)!;
        object value = Activator.CreateInstance(options)!;
        options.GetProperty("Directory")!.SetMethod!.Invoke(value, [directory]);
        options.GetProperty("MaxFileBytes")!.SetMethod!.Invoke(value, [64L * 1024 * 1024]);
        Type log = _core.GetType("Bwc.Core.Log", throwOnError: true)!;
        log.GetMethod("InitializeAs", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, ["two-writers", value, elevatedRoot is not null, elevatedRoot]);
        Assert.IsNotNull(log.GetProperty("CurrentFile")!.GetValue(null), "the logger copy did not start.");
    }

    public static void AssertNoEntryIsLost(string directory, SeparateLog[] writers, Action<SeparateLog> initialize)
    {
        const int entries = 1500;
        try
        {
            foreach (SeparateLog writer in writers)
            {
                initialize(writer);
            }

            using var start = new Barrier(writers.Length);
            Thread[] threads = [.. writers.Select(writer => new Thread(() =>
            {
                start.SignalAndWait();
                for (int i = 0; i < entries; i++)
                {
                    writer._info(writer._name + "-" + i.ToString(CultureInfo.InvariantCulture) + ";");
                }
            }))];
            foreach (Thread thread in threads)
            {
                thread.Start();
            }

            foreach (Thread thread in threads)
            {
                thread.Join();
            }

            string text = string.Concat(Directory.GetFiles(directory, "log-*.txt").Select(File.ReadAllText));
            string[] lost = [.. writers.SelectMany(writer => Enumerable.Range(0, entries)
                .Select(i => writer._name + "-" + i.ToString(CultureInfo.InvariantCulture) + ";"))
                .Where(entry => !text.Contains(" " + entry, StringComparison.Ordinal))];
            Assert.AreEqual(0, lost.Length, $"{lost.Length} of {entries * writers.Length} entries are lost, for example {lost.FirstOrDefault()}");
        }
        finally
        {
            foreach (SeparateLog writer in writers)
            {
                writer.Release();
            }
        }
    }

    /// <summary>Closes the folders the copy holds, so the test folder can be deleted.</summary>
    private void Release()
    {
        _core.GetType("Bwc.Core.Log")!.GetMethod("Shutdown")!.Invoke(null, null);
        _core.GetType("Bwc.Core.SafeDataFolder", throwOnError: true)!.GetMethod("ReleaseAll")!.Invoke(null, null);
    }
}

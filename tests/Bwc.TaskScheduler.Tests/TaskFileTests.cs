using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.TaskScheduler.Tests;

/// <summary>Files for export and import (docs/failure-modes/taskschd-engine.md, B16, B17 and D11 to D13).</summary>
[TestClass]
public sealed class TaskFileTests
{
    private const int Malformed = unchecked((int)0x8004131A);
    private const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n";
    private static readonly string Definition = RealTasks.Xml(info: "<Description>ünï 日本 &amp; &lt;x&gt;</Description>");

    // D11
    [TestMethod]
    public void Export_WritesTheStoredTextWithAMatchingEncoding()
    {
        using var folder = new TemporaryFolder();
        using RealTasks tasks = RealTasks.Create();
        tasks.Add("task", Definition);
        string stored = tasks.Get("task").Xml;
        string file = folder.File("export.xml");
        File.WriteAllText(file, new string('x', 100_000));
        TaskFile.Write(file, stored);

        byte[] bytes = File.ReadAllBytes(file);
        CollectionAssert.AreEqual(new byte[] { 0xFF, 0xFE }, bytes[..2]);
        Assert.AreEqual(stored, Encoding.Unicode.GetString(bytes[2..]));
        Assert.StartsWith(Declaration, stored);
        Assert.HasCount(1, Directory.GetFiles(folder.Path), "No temporary file stays.");
        Assert.IsEmpty(TaskComparison.Compare(stored, TaskFile.Read(file).ToXml()));

        // Windows takes the file back.
        tasks.Add("again", TaskFile.Read(file).ToXml());
        Assert.AreEqual("ünï 日本 & <x>", (string)tasks.Get("again").Definition.RegistrationInfo.Description);
    }

    // D11
    [TestMethod]
    public void Export_ThatFailsKeepsTheOldFile()
    {
        using var folder = new TemporaryFolder();
        string file = folder.File("export.xml");
        File.WriteAllText(file, "old");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            _ = Assert.Throws<IOException>(() => TaskFile.Write(file, Definition));
        }

        Assert.AreEqual("old", File.ReadAllText(file));
        Assert.HasCount(1, Directory.GetFiles(folder.Path));
        File.SetAttributes(file, FileAttributes.ReadOnly);
        _ = Assert.Throws<UnauthorizedAccessException>(() => TaskFile.Write(file, Definition));
        File.SetAttributes(file, FileAttributes.Normal);
        Assert.AreEqual("old", File.ReadAllText(file));
    }

    // B17, D13
    [TestMethod]
    public void Import_ReadsEveryEncodingThatIsInUse()
    {
        using var folder = new TemporaryFolder();
        string file = folder.File("import.xml");
        (string Name, byte[] Bytes)[] files =
        [
            ("UTF-16 with a mark", [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(Declaration + Definition)]),
            ("UTF-16 without a mark", Encoding.Unicode.GetBytes(Declaration + Definition)),
            ("UTF-16 without a mark and declaration", Encoding.Unicode.GetBytes(Definition)),
            ("UTF-16 big endian", [.. Encoding.BigEndianUnicode.Preamble, .. Encoding.BigEndianUnicode.GetBytes(Declaration + Definition)]),
            ("UTF-8", Encoding.UTF8.GetBytes(Declaration.Replace("UTF-16", "UTF-8", StringComparison.Ordinal) + Definition)),
            ("UTF-8 without a declaration", Encoding.UTF8.GetBytes(Definition)),
            ("UTF-8 that says UTF-16", Encoding.UTF8.GetBytes(Declaration + Definition)),
            ("UTF-8 with a mark that says UTF-16", [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(Declaration + Definition)]),
            ("a national code page", Encoding.Latin1.GetBytes(Declaration.Replace("UTF-16", "iso-8859-1", StringComparison.Ordinal) + Definition.Replace("日本", "", StringComparison.Ordinal))),
        ];
        foreach ((string name, byte[] bytes) in files)
        {
            File.WriteAllBytes(file, bytes);
            TaskDocument document = TaskFile.Read(file);
            Assert.StartsWith("ünï ", document.Registration.Description, name);
            Assert.IsFalse(document.ToXml().StartsWith("<?", StringComparison.Ordinal), name);
        }
    }

    // B16, D12, D13
    [TestMethod]
    public void Import_RefusesWhatIsNoDefinition()
    {
        using var folder = new TemporaryFolder();
        string file = folder.File("import.xml");
        string secret = folder.File("secret.txt");
        File.WriteAllText(secret, "secret");
        byte[][] files =
        [
            [],
            [0xFF],
            [0xFF, 0xFE],
            "text"u8.ToArray(),
            "<other/>"u8.ToArray(),
            [.. Encoding.UTF8.GetBytes(Definition.Replace("日本", "", StringComparison.Ordinal)[..40]), 0xC3, 0x28],
            Encoding.Latin1.GetBytes(Definition.Replace("日本", "", StringComparison.Ordinal)),
            Encoding.UTF8.GetBytes($"<!DOCTYPE Task [<!ENTITY x SYSTEM \"{new Uri(secret)}\">]>" + Definition.Replace("&amp;", "&x;", StringComparison.Ordinal)),
        ];
        foreach (byte[] bytes in files)
        {
            File.WriteAllBytes(file, bytes);
            TaskSchedulerException error = Assert.ThrowsExactly<TaskSchedulerException>(() => TaskFile.Read(file), Encoding.UTF8.GetString(bytes));
            Assert.AreEqual(Malformed, error.ErrorCode);
        }

        using (FileStream large = File.Create(file))
        {
            large.SetLength((32L * 1024 * 1024) + 1);
        }

        _ = Assert.ThrowsExactly<TaskSchedulerException>(() => TaskFile.Read(file));
        _ = Assert.Throws<IOException>(() => TaskFile.Read(folder.File("missing.xml")));
        _ = Assert.Throws<IOException>(() => TaskFile.Read(@"\\.\NUL"));
        _ = Assert.Throws<IOException>(() => TaskFile.Write(@"\\.\NUL", Definition));
    }

    private sealed class TemporaryFolder : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("bwc-taskfile-").FullName;

        internal string File(string name) => System.IO.Path.Combine(Path, name);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}

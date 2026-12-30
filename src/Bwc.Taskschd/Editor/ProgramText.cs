namespace Bwc.Taskschd.Editor;

/// <summary>What the text of the program box means (docs/failure-modes/taskschd-editor.md, D1).</summary>
internal sealed record ProgramText(string Program, string Arguments = "")
{
    private static readonly string[] Extensions = [".exe", ".com", ".bat", ".cmd"];

    /// <summary>
    /// Reads a text: one program, or a program and its arguments. It can look for files, so it runs on a worker thread.
    /// </summary>
    internal static ProgramText Read(string text)
    {
        if (!text.Contains(' '))
        {
            return new ProgramText(text);
        }

        if (text.StartsWith('"'))
        {
            int end = text.IndexOf('"', 1) + 1;
            return end == 0 ? new ProgramText(text) : new ProgramText(text[..end], text[end..].Trim());
        }

        int[] spaces = [.. Enumerable.Range(0, text.Length).Where(index => text[index] == ' ')];
        if (!Path.IsPathRooted(Expand(text)))
        {
            return Split(text, spaces[0]);
        }

        string[] starts = [.. spaces.Select(index => text[..index].TrimEnd()), text];
        string? program = IsFile(text) ? text : starts.FirstOrDefault(IsFile) ?? starts.FirstOrDefault(HasExtension);
        return Split(text, program?.Length ?? spaces[0]);
    }

    /// <summary>A program with a space needs quotes, or it could be taken for a program with arguments.</summary>
    internal static string Quote(string program) => program.Contains(' ') && !program.Contains('"') ? $"\"{program}\"" : program;

    private static ProgramText Split(string text, int end) => new(Quote(text[..end]), text[end..].Trim());

    private static string Expand(string text) => Environment.ExpandEnvironmentVariables(text);

    private static bool HasExtension(string path) => Extensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    // A file on the network is not looked for: a server that is off blocks for a long time, and one that is on gets a sign-in.
    private static bool IsFile(string path)
    {
        string full = Expand(path);
        return full.Length > 2 && char.IsAsciiLetter(full[0]) && full[1] == ':'
            && new DriveInfo(full[..1]).DriveType is not (DriveType.Network or DriveType.NoRootDirectory)
            && File.Exists(full);
    }
}

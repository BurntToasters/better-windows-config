namespace Bwc.TaskScheduler;

/// <summary>Paths of folders and tasks. They start with a backslash, and the root is one backslash.</summary>
public static class TaskPaths
{
    public const string Root = @"\";

    /// <summary>The characters that no name of a task or folder can have.</summary>
    public const string ForbiddenCharacters = "\\/:*?\"<>|";

    private const int MaxNameLength = 255;
    private const char UnknownMark = '?';

    /// <summary>The last part of a path. The root has no name.</summary>
    public static string NameOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path[(path.LastIndexOf('\\') + 1)..];
    }

    /// <summary>The folder of a task or folder. The root has no parent and gives itself.</summary>
    public static string ParentOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        int end = path.LastIndexOf('\\');
        return end <= 0 ? Root : path[..end];
    }

    public static string Combine(string folder, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        return folder == Root ? Root + name : folder + '\\' + name;
    }

    /// <summary>
    /// True when a task or folder can have this name. Windows has more rules, for example for the length of the whole path,
    /// and refuses such a name itself.
    /// </summary>
    public static bool IsValidName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return !string.IsNullOrWhiteSpace(name)
            && name.Length < MaxNameLength
            && name.Any(character => character != '.')
            && !name.Any(character => char.IsControl(character) || ForbiddenCharacters.Contains(character));
    }

    /// <summary>True when the name of a listed task could not be read. Its path then names no task (failure mode A2).</summary>
    public static bool IsUnknown(string path) => NameOf(path).StartsWith(UnknownMark);

    /// <summary>A path for a task without a readable name. No real name can have the mark.</summary>
    internal static string CombineUnknown(string folder, int number) =>
        Combine(folder, UnknownMark + number.ToString(System.Globalization.CultureInfo.InvariantCulture));

    internal static void Demand(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!path.StartsWith('\\') || path.Contains('\0'))
        {
            throw new ArgumentException("The path of a task or folder starts with a backslash.", nameof(path));
        }
    }
}

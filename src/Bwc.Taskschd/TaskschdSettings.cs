using System.Text.Json.Serialization;
using Bwc.UI.Console.Host;
using Bwc.UI.Shell;

namespace Bwc.Taskschd;

/// <summary>Window placement and shared console view state saved by the Task Scheduler window.</summary>
public sealed class TaskschdSettings : IConsoleViewSettings, IWindowPlacementSettings
{
    public int? WindowX { get; set; }

    public int? WindowY { get; set; }

    public int? WindowWidth { get; set; }

    public int? WindowHeight { get; set; }

    public bool WindowMaximized { get; set; }

    public double? TreePaneWidth { get; set; }

    public Dictionary<string, double> ColumnWidths { get; set; } = new(StringComparer.Ordinal);

    public string? ViewMode { get; set; }

    public string? ExtendedTab { get; set; }

    public List<string> ColumnOrder { get; set; } = [];

    public List<string> HiddenColumns { get; set; } = [];

    public bool ViewConsoleTree { get; set; } = true;

    public bool ViewStandardToolbar { get; set; } = true;

    public bool ViewSnapInToolbars { get; set; } = true;

    public bool ViewStatusBar { get; set; } = true;

    public bool ViewDescriptionBar { get; set; } = true;

    public bool AllowCustomizeViews { get; set; } = true;

    public bool ShowPreview { get; set; } = true;

    /// <summary>The part of the height that the list has above the preview, from 0 to 1.</summary>
    public double? ListShare { get; set; }

    /// <summary>On at the first start, as in classic.</summary>
    public bool ShowHiddenTasks { get; set; } = true;

    public Dictionary<string, List<string>> Sorts { get; set; } = new(StringComparer.Ordinal);
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(TaskschdSettings))]
public partial class TaskschdSettingsContext : JsonSerializerContext;

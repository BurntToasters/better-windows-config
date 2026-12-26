using System.Text.Json.Serialization;
using Bwc.UI.Console.Host;
using Bwc.UI.Shell;

namespace Bwc.Services;

/// <summary>Window placement and shared console view state saved by the Services window.</summary>
public sealed class ServicesSettings : IConsoleViewSettings, IWindowPlacementSettings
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

    public Dictionary<string, List<string>> Sorts { get; set; } = new(StringComparer.Ordinal);
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ServicesSettings))]
public partial class ServicesSettingsContext : JsonSerializerContext;

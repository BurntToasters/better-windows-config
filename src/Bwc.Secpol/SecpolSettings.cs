using System.Text.Json.Serialization;
using Bwc.UI.Shell;

namespace Bwc.Secpol;

/// <summary>Window placement and view switches saved by the standalone Security Policy window.</summary>
public sealed class SecpolSettings : IWindowPlacementSettings
{
    public int? WindowX { get; set; }

    public int? WindowY { get; set; }

    public int? WindowWidth { get; set; }

    public int? WindowHeight { get; set; }

    public bool WindowMaximized { get; set; }

    public double? TreePaneWidth { get; set; }

    public bool ViewConsoleTree { get; set; } = true;

    public bool ViewToolbar { get; set; } = true;

    public bool ViewStatusBar { get; set; } = true;

    /// <summary>The column ids in the order that the user chose. Empty for the order of the pages.</summary>
    public List<string> ColumnOrder { get; set; } = [];

    /// <summary>The ids of the columns that the user removed.</summary>
    public List<string> HiddenColumns { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(SecpolSettings))]
public partial class SecpolSettingsContext : JsonSerializerContext;

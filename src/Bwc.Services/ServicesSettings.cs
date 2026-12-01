using System.Text.Json.Serialization;

namespace Bwc.Services;

/// <summary>Placement and console-tree width saved by the Services window.</summary>
public sealed class ServicesSettings
{
    public int? WindowX { get; set; }

    public int? WindowY { get; set; }

    public int? WindowWidth { get; set; }

    public int? WindowHeight { get; set; }

    public bool WindowMaximized { get; set; }

    public double? TreePaneWidth { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ServicesSettings))]
public partial class ServicesSettingsContext : JsonSerializerContext;

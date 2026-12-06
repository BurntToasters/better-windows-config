using System.Text.Json.Serialization;

namespace Bwc.Secpol;

/// <summary>Window placement and view switches saved by the standalone Security Policy window.</summary>
public sealed class SecpolSettings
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
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(SecpolSettings))]
public partial class SecpolSettingsContext : JsonSerializerContext;

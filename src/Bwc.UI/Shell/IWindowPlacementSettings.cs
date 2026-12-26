namespace Bwc.UI.Shell;

/// <summary>
/// The window part of the saved settings of an application, in physical pixels. The rectangle is the normal (not
/// maximized) window. A null value means that no place was saved.
/// </summary>
public interface IWindowPlacementSettings
{
    int? WindowX { get; set; }

    int? WindowY { get; set; }

    int? WindowWidth { get; set; }

    int? WindowHeight { get; set; }

    bool WindowMaximized { get; set; }
}

using Bwc.Core;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace Bwc.Hub.Tools;

/// <summary>
/// The tool list the Hub shows. The registry is <see cref="ToolCatalog"/>; this class adds only what
/// the Hub displays: the description text from the resource file, the install status, and the icon
/// read from the shipped icon for each known tool.
/// </summary>
internal static class HubTools
{
    public const string RowAutomationPrefix = "ToolRow_";

    public static IReadOnlyList<ToolCatalog.Tool> All => ToolCatalog.Tools;

    public static string ExePath(ToolCatalog.Tool tool) => Path.Combine(AppContext.BaseDirectory, tool.ExeName);

    public static bool IsInstalled(ToolCatalog.Tool tool) => File.Exists(ExePath(tool));

    public static string StatusText(ToolCatalog.Tool tool) =>
        IsInstalled(tool) ? HubStrings.Get("StatusInstalled") : HubStrings.Get("StatusNotInstalled");

    /// <summary>The description from Strings/en-US/Resources.resw ("Tool" + id + "Description"), or the catalog text.</summary>
    public static string Description(ToolCatalog.Tool tool)
    {
        string key = "Tool" + PascalCase(tool.Id) + "Description";
        return HubStrings.TryGet(key) ?? tool.Description;
    }

    public static string RowAutomationId(ToolCatalog.Tool tool) => RowAutomationPrefix + tool.Id;

    /// <summary>
    /// The icon of a tool is decoded from its icon file (<see cref="ToolCatalog.Tool.IconFile"/>) beside the exe.
    /// When that file is missing, the icon comes from the shell thumbnail of the exe. The size is in DIP, and the
    /// thumbnail is requested in physical pixels: the size times the window scale. Returns null when the
    /// executable is missing or no icon is available.
    /// </summary>
    public static async Task<ImageSource?> LoadIconAsync(ToolCatalog.Tool tool, int size, double scale)
    {
        string path = ExePath(tool);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, tool.IconFile);
            if (File.Exists(iconPath))
            {
                StorageFile iconFile = await StorageFile.GetFileFromPathAsync(iconPath);
                using var stream = await iconFile.OpenReadAsync();
                var iconBitmap = new BitmapImage
                {
                    DecodePixelWidth = size,
                    DecodePixelHeight = size,
                    DecodePixelType = DecodePixelType.Logical,
                };
                await iconBitmap.SetSourceAsync(stream);
                return iconBitmap;
            }

            StorageFile file = await StorageFile.GetFileFromPathAsync(path);
            uint pixels = (uint)Math.Ceiling(size * scale);
            using StorageItemThumbnail thumbnail = await file.GetThumbnailAsync(
                ThumbnailMode.SingleItem,
                pixels,
                ThumbnailOptions.ResizeThumbnail);
            var bitmap = new BitmapImage
            {
                DecodePixelWidth = size,
                DecodePixelHeight = size,
                DecodePixelType = DecodePixelType.Logical,
            };
            await bitmap.SetSourceAsync(thumbnail);
            return bitmap;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warn("Icon for " + tool.DisplayName + " could not be read: " + ex.Message);
            return null;
        }
    }

    private static string PascalCase(string id)
    {
        var parts = id.Split('-', StringSplitOptions.RemoveEmptyEntries);
        var builder = new System.Text.StringBuilder();
        foreach (string part in parts)
        {
            builder.Append(char.ToUpperInvariant(part[0]));
            builder.Append(part, 1, part.Length - 1);
        }

        return builder.ToString();
    }
}

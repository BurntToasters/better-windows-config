using Bwc.Core;
using Bwc.Registry;

namespace Bwc.Regedit.Controllers;

/// <summary>
/// The classic outcome of a finished .reg import, shared by the window and the command line. A refused
/// file and a rejected write are failures. A skipped line is not, because classic regedit skips it
/// silently and the oracle shows no message for it.
/// </summary>
internal static class RegFileImportReport
{
    /// <summary>True when the file was refused or at least one registry write was rejected.</summary>
    public static bool IsFailure(RegFileImportResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.IsRefused || result.HasWriteFailures;
    }

    /// <summary>
    /// The resource key of the classic message. A refused file has its own text (133, 123, 129, or 130), a
    /// rejected write has string 132, and any other import has string 228.
    /// </summary>
    public static string MessageKey(RegFileImportResult result, string filePath)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Refusal switch
        {
            RegFileRefusal.NotRegistryFile => "MsgImportNotRegistryFile",
            RegFileRefusal.BinaryHive => "MsgImportBinaryFile",
            RegFileRefusal.ReadFailed => CanOpen(filePath) ? "MsgImportReadFailed" : "MsgImportOpenFailed",
            _ => result.HasWriteFailures ? "MsgImportPartial" : "MsgImportSucceeded",
        };
    }

    // The importer reports one failure for both steps. Classic names a file that opens and cannot be read differently.
    private static bool CanOpen(string filePath)
    {
        try
        {
            using FileStream stream = File.OpenRead(filePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Writes the outcome to the log: the refusal, or the counts and every skipped line and rejected
    /// write with its key, value, and Win32 error.
    /// </summary>
    public static void LogOutcome(string filePath, RegFileImportResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.IsRefused)
        {
            Log.Warn($"Registry Editor did not import '{filePath}': {result.Refusal}.");
            return;
        }

        foreach (RegFileImportFailure failure in result.Failures)
        {
            Log.Warn(
                $"Registry Editor import of '{filePath}' line {failure.Line} ({failure.Kind}): " +
                $"key '{failure.KeyPath ?? string.Empty}', value '{failure.ValueName ?? string.Empty}', " +
                $"Win32 {failure.Win32Error}: {failure.Message}");
        }

        Log.Info(
            $"Registry Editor import of '{filePath}': {result.KeysWritten} key(s) written, " +
            $"{result.KeysDeleted} deleted, {result.ValuesWritten} value(s) written, " +
            $"{result.ValuesDeleted} value(s) deleted, {result.Failures.Count} failure(s).");
    }
}

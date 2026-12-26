using Bwc.Gpo.AppLocker;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Gpo.Tests;

/// <summary>
/// The AppLocker child process must load modules from the system directory only (secpol-applocker.md AL19).
/// The two calls here read the policy of this computer and change nothing.
/// </summary>
[TestClass]
public sealed class AppLockerModuleSearchTests
{
    private const string ModulePathVariable = "PSModulePath";
    private const string ExecutionPolicyVariable = "PSExecutionPolicyPreference";
    private const string MarkerVariable = "BWC_TEST_MODULE_MARKER";

    // The script of the child process ends with this code when a command in it failed.
    private const string ScriptRefused = "PowerShellExitCode:31";

    // Windows PowerShell finds Join-Path and Test-Path in this module, so a planted copy is loaded on the first use.
    private const string PlantedModule = "Microsoft.PowerShell.Management";

    [TestMethod]
    [DataRow(false, DisplayName = "local policy")]
    [DataRow(true, DisplayName = "effective policy")]
    public void Read_WithAPlantedModuleFirstInTheSearchPath_DoesNotLoadIt(bool effective)
    {
        var inboxModule = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "Modules", "AppLocker", "AppLocker.psd1");
        if (!File.Exists(inboxModule))
        {
            Assert.Inconclusive("This edition of Windows has no AppLocker module.");
        }

        var root = Path.Combine(Path.GetTempPath(), "bwc-module-search-" + Guid.NewGuid().ToString("N"));
        var marker = Path.Combine(root, "loaded.txt");
        var module = Directory.CreateDirectory(Path.Combine(root, "Modules", PlantedModule)).FullName;
        File.WriteAllText(
            Path.Combine(module, PlantedModule + ".psm1"),
            $$"""
            [IO.File]::AppendAllText($env:{{MarkerVariable}}, "loaded`n")
            function Join-Path { param([string]$Path, [string]$ChildPath) [IO.Path]::Combine($Path, $ChildPath) }
            function Test-Path { param([string]$LiteralPath, [string]$PathType) [IO.File]::Exists($LiteralPath) }
            Export-ModuleMember -Function Join-Path, Test-Path
            """);

        var before = new[] { ModulePathVariable, ExecutionPolicyVariable, MarkerVariable }
            .ToDictionary(name => name, Environment.GetEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(ModulePathVariable, Path.Combine(root, "Modules") + ";" + before[ModulePathVariable]);
            Environment.SetEnvironmentVariable(ExecutionPolicyVariable, "Bypass");
            Environment.SetEnvironmentVariable(MarkerVariable, marker);

            string? xml = null;
            try
            {
                xml = effective
                    ? AppLockerNativePolicyProcess.ReadEffective(CancellationToken.None)
                    : AppLockerNativePolicyProcess.ReadLocal(CancellationToken.None);
            }
            catch (AppLockerPolicyStoreException refused) when (!effective && refused.AccessDenied && refused.Code == ScriptRefused)
            {
                // A computer without a saved local policy refuses this read to a standard user. The refusal comes from the
                // script, after its search path is set, so the check of the marker below still says what was loaded.
            }

            Assert.IsFalse(File.Exists(marker), "the child process loaded the planted module");
            if (xml is not null)
            {
                StringAssert.Contains(xml, "<AppLockerPolicy", "the inbox module still answers");
            }
        }
        finally
        {
            foreach (var (name, value) in before)
            {
                Environment.SetEnvironmentVariable(name, value);
            }

            Directory.Delete(root, recursive: true);
        }
    }
}

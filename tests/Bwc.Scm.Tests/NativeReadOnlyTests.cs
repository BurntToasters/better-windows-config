using Bwc.Scm;
using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Scm.Tests;

[TestClass]
public sealed class NativeReadOnlyTests
{
    [TestMethod]
    public void LocalReadOnlyManager_QueriesRealServiceSnapshots()
    {
        SshEnumeration.RequireSnapshot();
        ServiceManager manager = ServiceManager.OpenLocalReadOnly();

        IReadOnlyList<ServiceRecord> snapshot = manager.EnumerateServices();
        Assert.IsTrue(snapshot.Count > 0, "The local SCM returned no services.");
        Assert.IsTrue(snapshot.All(service => !string.IsNullOrWhiteSpace(service.ServiceName)));
        Assert.AreEqual(
            snapshot.Count,
            snapshot.Select(service => service.ServiceName).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        ServiceRecord rpc = snapshot.Single(service =>
            service.ServiceName.Equals("RpcSs", StringComparison.OrdinalIgnoreCase));
        ServiceStatusRecord status = manager.GetStatus(rpc.ServiceName);
        Assert.AreEqual(rpc.ServiceName, status.ServiceName, ignoreCase: true);
        Assert.IsTrue(Enum.IsDefined(status.State));

        ServiceConfigurationRecord configuration = manager.GetConfiguration(rpc.ServiceName);
        Assert.AreEqual(rpc.ServiceName, configuration.ServiceName, ignoreCase: true);
        Assert.IsNotNull(configuration.Dependencies);
        Assert.IsNotNull(configuration.Triggers);

        ServiceRecoveryConfiguration recovery = manager.GetRecoveryConfiguration(rpc.ServiceName);
        Assert.IsNotNull(recovery.Actions);
        try
        {
            Assert.IsNotNull(manager.GetDependents(rpc.ServiceName));
        }
        catch (ScmException error)
        {
            Assert.AreEqual(5, error.NativeErrorCode, "A denied dependent query must preserve its service-specific access error.");
            Assert.AreEqual(status.State, manager.GetStatus(rpc.ServiceName).State);
        }

        ServiceRecord? timeService = snapshot.FirstOrDefault(service =>
            service.ServiceName.Equals("W32Time", StringComparison.OrdinalIgnoreCase));
        if (timeService is not null)
        {
            ServiceConfigurationRecord timeConfiguration = manager.GetConfiguration(timeService.ServiceName);
            Assert.IsNotNull(timeConfiguration.Triggers);
        }

        ServiceRecord? schedule = snapshot.FirstOrDefault(service =>
            service.ServiceName.Equals("Schedule", StringComparison.OrdinalIgnoreCase));
        if (schedule is not null)
        {
            ServiceRecoveryConfiguration scheduleRecovery = manager.GetRecoveryConfiguration(schedule.ServiceName);
            Assert.IsNotNull(scheduleRecovery.Actions);
            Assert.IsTrue(scheduleRecovery.Actions.All(action => Enum.IsDefined(action.Kind)));
        }
    }

    [TestMethod]
    public void LocalReadOnlyManager_EnumeratesWin32ServicesOnly()
    {
        SshEnumeration.RequireSnapshot();
        ServiceManager manager = ServiceManager.OpenLocalReadOnly();
        Dictionary<string, ServiceState> before = ReadNativeStates(manager);
        string[] cimNames = ReadWin32ServiceNames();
        Dictionary<string, ServiceState> after = ReadNativeStates(manager);

        // A service that changed native state during the CIM read may legitimately differ; only the
        // services whose state was the same in both snapshots are compared.
        string[] stableNames = before
            .Where(pair => after.TryGetValue(pair.Key, out ServiceState state) && state == pair.Value)
            .Select(pair => pair.Key)
            .ToArray();
        Assert.IsTrue(stableNames.Length > 0, "No service kept the same native state across the CIM read.");

        var cim = new HashSet<string>(cimNames, StringComparer.OrdinalIgnoreCase);
        string[] missingFromCim = stableNames
            .Where(name => !cim.Contains(name))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.AreEqual(
            0,
            missingFromCim.Length,
            $"Native services missing from Win32_Service: {string.Join(", ", missingFromCim)}.");
    }

    [TestMethod]
    public void LocalReadOnlyManager_OptionalDescriptionResourcesDoNotHideConfiguration()
    {
        SshEnumeration.RequireSnapshot();
        ServiceManager manager = ServiceManager.OpenLocalReadOnly();
        IReadOnlyList<ServiceRecord> snapshot = manager.EnumerateServices();
        string[] serviceNames = ["IsolationSession", "IsoSessionCore", "WaaSMedicSvc"];
        int checkedCount = 0;
        foreach (string serviceName in serviceNames)
        {
            if (!snapshot.Any(service => service.ServiceName.Equals(serviceName, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            try
            {
                ServiceConfigurationRecord configuration = manager.GetConfiguration(serviceName);
                Assert.AreEqual(serviceName, configuration.ServiceName, ignoreCase: true);
                Assert.IsTrue(Enum.IsDefined(configuration.StartMode));
                Assert.IsNotNull(configuration.Account);
                checkedCount++;
            }
            catch (ScmException error) when (error.NativeErrorCode == 5)
            {
                // An access-specific denial remains explicit and is not an optional-MUI fallback.
            }
        }

        Assert.IsTrue(
            checkedCount > 0,
            "None of the optional-description services was present and readable, so nothing was checked.");
    }

    [TestMethod]
    public void LocalReadOnlyManager_PreservesMissingServiceError()
    {
        ServiceManager manager = ServiceManager.OpenLocalReadOnly();
        string missingService = "BwcMissing-" + Guid.NewGuid().ToString("N");

        ScmException error = Assert.ThrowsExactly<ScmException>(
            () => manager.GetConfiguration(missingService));

        Assert.AreEqual(1060, error.NativeErrorCode);
        Assert.AreEqual("QueryServiceConfig", error.Operation);
    }

    [TestMethod]
    public void LocalReadOnlyManager_ObservesPreCancelledQueries()
    {
        ServiceManager manager = ServiceManager.OpenLocalReadOnly();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsExactly<OperationCanceledException>(
            () => manager.EnumerateServices(cancellation.Token));
    }

    [TestMethod]
    public void ServiceAccountChange_DistinguishesUnchangedAndEmptyPasswordsWithoutExposure()
    {
        const string sentinel = "native-test-password-sentinel";
        ServiceAccountChange unchanged = ServiceAccountChange.WithoutPasswordChange("DOMAIN\\ManagedUser");
        ServiceAccountChange empty = new("DOMAIN\\ManagedUser", Password: ReadOnlyMemory<char>.Empty);
        ServiceAccountChange secret = new("DOMAIN\\ManagedUser", Password: sentinel.AsMemory());

        Assert.IsFalse(unchanged.PasswordIsSpecified);
        Assert.IsTrue(empty.PasswordIsSpecified);
        Assert.AreEqual(0, empty.Password.Length);
        Assert.IsTrue(secret.PasswordIsSpecified);
        Assert.IsFalse(unchanged.ToString().Contains(sentinel, StringComparison.Ordinal));
        Assert.IsFalse(empty.ToString().Contains(sentinel, StringComparison.Ordinal));
        Assert.IsFalse(secret.ToString().Contains(sentinel, StringComparison.Ordinal));
    }

    private static Dictionary<string, ServiceState> ReadNativeStates(ServiceManager manager) =>
        manager.EnumerateServices().ToDictionary(
            service => service.ServiceName,
            service => service.State,
            StringComparer.OrdinalIgnoreCase);

    private static string[] ReadWin32ServiceNames()
    {
        string powershellPath = Path.Combine(
            Environment.SystemDirectory,
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = powershellPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-Command");
        startInfo.ArgumentList.Add("Get-CimInstance -ClassName Win32_Service | Select-Object -ExpandProperty Name");

        using Process? process = Process.Start(startInfo);
        Assert.IsNotNull(process, "PowerShell could not start for the independent Win32_Service read.");
        Task<string> outputTask = process!.StandardOutput.ReadToEndAsync();
        Assert.IsTrue(process.WaitForExit(milliseconds: 30_000), "The Win32_Service read did not finish within 30 seconds.");
        Assert.AreEqual(0, process.ExitCode, "The independent Win32_Service read failed.");
        string output = outputTask.GetAwaiter().GetResult();
        return output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}

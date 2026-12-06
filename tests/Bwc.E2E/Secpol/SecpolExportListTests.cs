using System.Security.Cryptography;
using System.Text;
using Bwc.E2E.Controls;
using Bwc.E2E.ConsoleFrame;
using Bwc.E2E.Editing;
using Bwc.E2E.Gpedit.Commands;
using Bwc.E2E.Harness;
using Bwc.E2E.ImportExport;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Export List UI checks on the Security Policy root and a provider-backed result list.</summary>
[TestClass]
public sealed class SecpolExportListTests
{
    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(15);
    private static readonly string[] RootRows =
    [
        "Account Policies",
        "Local Policies",
        "Windows Defender Firewall with Advanced Security",
        "Network List Manager Policies",
        "Public Key Policies",
        "Software Restriction Policies",
        "Application Control Policies",
        "IP Security Policies on Local Computer",
        "Advanced Audit Policy Configuration",
    ];

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolExportList_UsesVisibleRowsAndCancelIsReadOnly()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-export-list");
        string fixturePath = SecpolPolicyFixture.CreateAccountNoOverride(dataRoot);
        string fixtureBefore = SecpolPolicyFixture.Hash(fixturePath);
        string rootExportPath = Path.Combine(dataRoot, "secpol-root-export.txt");
        string rootCancelPath = Path.Combine(dataRoot, "secpol-root-cancel.txt");
        string resultExportPath = Path.Combine(dataRoot, "secpol-password-export.txt");
        string resultCancelPath = Path.Combine(dataRoot, "secpol-password-cancel.txt");

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool rootLoaded = run.WaitForRows(RootRows, TimeSpan.FromSeconds(8));
            string rootText = VisibleTabText(run);
            bool rootToolbarEnabled = ExportToolbarEnabled(run);
            string rootSaveNotes = "not started";
            bool rootMenuSaved = rootLoaded && InvokeActionExport(run) &&
                SaveFromCommonDialog(run, rootExportPath, out rootSaveNotes);
            byte[]? rootBytes = WaitForFile(rootExportPath);
            bool rootMatches = rootBytes is not null && rootBytes.SequenceEqual(EncodeUnicodeTab(rootText));
            E2EResults.Record(
                "secpol.export.root-action-writes-visible-list",
                rootMenuSaved && rootMatches,
                $"Root rows={run.ListRows().Count}; headers=[{string.Join(" | ", run.HeaderNames())}]; Action route={rootMenuSaved}; saved bytes={rootBytes?.Length ?? 0}; expected bytes={EncodeUnicodeTab(rootText).Length}; SHA256={Hash(rootBytes)}; {rootSaveNotes}.");

            string[] entriesBeforeRootCancel = Directory.GetFileSystemEntries(dataRoot).Order(StringComparer.Ordinal).ToArray();
            string rootCancelNotes = "not started";
            bool rootToolbarCanceled = rootToolbarEnabled && InvokeToolbarExport(run) &&
                CancelCommonDialog(run, rootCancelPath, out rootCancelNotes);
            bool rootOwnerRestored = ControlTestSupport.WaitUntil(() => run.Session.IsEnabled, TimeSpan.FromSeconds(5));
            bool rootCancelNoWrite = !File.Exists(rootCancelPath) && entriesBeforeRootCancel.SequenceEqual(
                Directory.GetFileSystemEntries(dataRoot).Order(StringComparer.Ordinal), StringComparer.Ordinal);
            E2EResults.Record(
                "secpol.export.root-toolbar-cancel-restores-owner",
                rootToolbarCanceled && rootOwnerRestored && rootCancelNoWrite,
                $"Toolbar enabled={rootToolbarEnabled}; canceled={rootToolbarCanceled}; owner restored={rootOwnerRestored}; no file/filesystem change={rootCancelNoWrite}; {rootCancelNotes}.");

            bool passwordPage = run.OpenPasswordPolicy() && run.WaitForRows(["Enforce password history"], TimeSpan.FromSeconds(8));
            const string expectedPasswordExport =
                "Policy\tLocal GPO override\tEffective\tStatus\r\n" +
                "Enforce password history\tNo local GPO override\t24\tRead\r\n";
            bool resultToolbarEnabled = ExportToolbarEnabled(run);
            string resultSaveNotes = "not started";
            bool resultToolbarSaved = passwordPage && resultToolbarEnabled && InvokeToolbarExport(run) &&
                SaveFromCommonDialog(run, resultExportPath, out resultSaveNotes);
            byte[]? resultBytes = WaitForFile(resultExportPath);
            bool resultMatches = resultBytes is not null && resultBytes.SequenceEqual(EncodeUnicodeTab(expectedPasswordExport));
            E2EResults.Record(
                "secpol.export.result-toolbar-writes-visible-list",
                resultToolbarSaved && resultMatches,
                $"Password page={passwordPage}; rows={run.ListRows().Count}; UIA-realized headers=[{string.Join(" | ", run.HeaderNames())}]; expected logical headers=[Policy | Local GPO override | Effective | Status]; saved bytes={resultBytes?.Length ?? 0}; expected bytes={EncodeUnicodeTab(expectedPasswordExport).Length}; SHA256={Hash(resultBytes)}; {resultSaveNotes}.");

            string[] entriesBeforeResultCancel = Directory.GetFileSystemEntries(dataRoot).Order(StringComparer.Ordinal).ToArray();
            string resultCancelNotes = "not started";
            bool resultActionCanceled = passwordPage && InvokeActionExport(run) &&
                CancelCommonDialog(run, resultCancelPath, out resultCancelNotes);
            bool resultOwnerRestored = ControlTestSupport.WaitUntil(() => run.Session.IsEnabled, TimeSpan.FromSeconds(5));
            bool resultCancelNoWrite = !File.Exists(resultCancelPath) && entriesBeforeResultCancel.SequenceEqual(
                Directory.GetFileSystemEntries(dataRoot).Order(StringComparer.Ordinal), StringComparer.Ordinal);
            bool fixtureUntouched = string.Equals(fixtureBefore, SecpolPolicyFixture.Hash(fixturePath), StringComparison.Ordinal);
            E2EResults.Record(
                "secpol.export.result-action-cancel-and-policy-read-only",
                resultActionCanceled && resultOwnerRestored && resultCancelNoWrite && fixtureUntouched,
                $"Action canceled={resultActionCanceled}; owner restored={resultOwnerRestored}; no output change={resultCancelNoWrite}; provider fixture unchanged={fixtureUntouched}; {resultCancelNotes}.");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Security Policy Export List failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static bool ExportToolbarEnabled(SecpolRun run) =>
        run.Session.Find("ConsoleToolbar_ExportList") is { IsEnabled: true };

    private static bool InvokeToolbarExport(SecpolRun run)
    {
        try
        {
            _ = ControlTestSupport.EnsureForeground(run.Session);
            AutomationElement? button = run.Session.Find("ConsoleToolbar_ExportList");
            if (button is not { IsEnabled: true } || !button.Patterns.Invoke.IsSupported)
            {
                return false;
            }

            button.Patterns.Invoke.Pattern.Invoke();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool InvokeActionExport(SecpolRun run)
    {
        try
        {
            using var driver = new EditingDriver(run.Session);
            driver.OpenMenu(GpeditCommandIds.ActionMenu, FrameIds.ExportCommand);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static bool SaveFromCommonDialog(SecpolRun run, string path, out string notes)
    {
        using var dialogs = new SystemFileDialogDriver(run.Session);
        IntPtr window = dialogs.WaitForDialog(DialogTimeout);
        if (window == IntPtr.Zero)
        {
            notes = "Save dialog did not open";
            return false;
        }

        bool ownerDisabled = !run.Session.IsEnabled;
        bool fileType = dialogs.SelectFileType(window, 3, "Unicode", out string typeNotes);
        string nameNotes = "not attempted";
        bool named = fileType && dialogs.TrySetFileName(window, path, out nameNotes);
        string acceptNotes = "not attempted";
        bool saved = named && dialogs.TryAccept(window, "Save", out acceptNotes);
        bool closed = saved && dialogs.WaitGone(window, TimeSpan.FromSeconds(10));
        bool ownerRestored = closed && ControlTestSupport.WaitUntil(() => run.Session.IsEnabled, TimeSpan.FromSeconds(5));
        notes = $"owner disabled during modal={ownerDisabled}; file type={typeNotes}; filename={nameNotes}; save={acceptNotes}; closed={closed}; owner restored={ownerRestored}";
        return ownerDisabled && fileType && named && saved && closed && ownerRestored;
    }

    private static bool CancelCommonDialog(SecpolRun run, string cancelPath, out string notes)
    {
        using var dialogs = new SystemFileDialogDriver(run.Session);
        IntPtr window = dialogs.WaitForDialog(DialogTimeout);
        if (window == IntPtr.Zero)
        {
            notes = "Save dialog did not open";
            return false;
        }

        bool ownerDisabled = !run.Session.IsEnabled;
        bool canceled = dialogs.TryCancel(window) && dialogs.WaitGone(window, TimeSpan.FromSeconds(5));
        bool noFile = !File.Exists(cancelPath);
        notes = $"owner disabled during modal={ownerDisabled}; Escape canceled={canceled}; canceled path absent={noFile}";
        return ownerDisabled && canceled && noFile;
    }

    private static string VisibleTabText(SecpolRun run)
    {
        string[] headers = run.HeaderNames().ToArray();
        IReadOnlyList<string> names = run.ListRows();
        var lines = new List<string>(names.Count + 1) { string.Join('\t', headers.Select(TabCell)) };
        foreach (string name in names)
        {
            string[] cells = Enumerable.Range(0, headers.Length)
                .Select(column => TabCell(column == 0 ? name : run.ListCellValue(name, column)))
                .ToArray();
            lines.Add(string.Join('\t', cells));
        }

        return string.Join("\r\n", lines) + "\r\n";
    }

    private static string TabCell(string value) =>
        string.Concat(value.Select(character => character is '\t' or '\r' or '\n' ? ' ' : character));

    private static byte[] EncodeUnicodeTab(string text)
    {
        byte[] body = Encoding.Unicode.GetBytes(text);
        var output = new byte[body.Length + 2];
        output[0] = 0xFF;
        output[1] = 0xFE;
        Buffer.BlockCopy(body, 0, output, 2, body.Length);
        return output;
    }

    private static byte[]? WaitForFile(string path)
    {
        if (!ControlTestSupport.WaitUntil(() => File.Exists(path), TimeSpan.FromSeconds(5)))
        {
            return null;
        }

        return File.ReadAllBytes(path);
    }

    private static string Hash(byte[]? bytes) =>
        bytes is null ? "missing" : Convert.ToHexString(SHA256.HashData(bytes));
}

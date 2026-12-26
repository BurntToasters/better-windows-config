using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

[TestClass]
public sealed class SecpolConnectionSecurityDescriptionTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(8);
    private const string NativeRuleId = "key:localhost|MSFT_NetIPsecRule|MSFT_NetIPsecRule|E2E connection sample";
    private const string SiblingNativeRuleId = "key:localhost|MSFT_NetIPsecRule|MSFT_NetIPsecRule|E2E unchanged sibling";
    private const string InitialDescription = "E2E connection detail";

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolConnectionSecurity_DescriptionUndoCancelAndNoOpDoNotWrite()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-connection-description-undo-cancel");
        string fixturePath = SecpolPolicyFixture.CreateConnectionSecurity(dataRoot);
        string before = SecpolPolicyFixture.Hash(fixturePath);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool opened = OpenDescriptionEditor(run);
            string initialDetails = run.DialogValue("SecpolConnectionSecurityRuleDetails");
            string descriptionCaption = run.DialogAccessibleName("SecpolConnectionSecurityRuleDescriptionLabel");
            bool descriptionCaptionVisible = run.DialogControlVisible("SecpolConnectionSecurityRuleDescriptionLabel");
            bool initialState = opened && run.DialogValue("SecpolConnectionSecurityRuleDescription") == InitialDescription &&
                descriptionCaption == "Description" && descriptionCaptionVisible &&
                initialDetails.Contains("Description: E2E connection detail", StringComparison.Ordinal) &&
                run.DialogControlDisabled("SecpolPropertiesApply");
            bool staged = initialState && run.SetDialogValue("SecpolConnectionSecurityRuleDescription", "discarded edit");
            bool undone = staged && run.ClickDialogButton("SecpolConnectionSecurityRuleUndo") &&
                run.DialogValue("SecpolConnectionSecurityRuleDescription") == InitialDescription &&
                run.DialogControlDisabled("SecpolPropertiesApply");
            bool restaged = undone && run.SetDialogValue("SecpolConnectionSecurityRuleDescription", "cancelled edit");
            bool cancelled = restaged && run.ClickDialogButton("SecpolPropertiesCancel") &&
                run.WaitForDialogGone("SecpolPropertyStatus", WaitTimeout);
            bool noWrite = cancelled && SecpolPolicyFixture.Hash(fixturePath) == before &&
                SecpolPolicyFixture.OperationCount(fixturePath) == 0;
            E2EResults.Record(
                "secpol.connection-description.undo-cancel-noop-preserve-fixture",
                noWrite,
                $"Sheet opened={opened}; caption='{descriptionCaption}' visible={descriptionCaptionVisible}; source-aware details preserved={initialState}; edit staged={staged}; Undo restored original={undone}; Cancel closed={cancelled}; bytes unchanged={SecpolPolicyFixture.Hash(fixturePath) == before}; operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");
        }

        AssertNoFailuresSince(checkStart, "Connection-security description no-op, Undo, or Cancel wrote fixture state.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolConnectionSecurity_DescriptionApplyChangesOnlyDescriptionAndRetainsSelection()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-connection-description-apply");
        string fixturePath = SecpolPolicyFixture.CreateConnectionSecurity(
            dataRoot,
            includeActiveMatch: true,
            includeUnrelatedSibling: true);
        string descriptionId = RuleEntryId("description");
        string siblingDescriptionId = RuleEntryId(SiblingNativeRuleId, "description");
        string beforeRaw = File.ReadAllText(fixturePath);
        const string changedDescription = "Updated by the E2E properties editor";
        bool applied = false;
        bool detailsRefreshed = false;
        bool ownerReturned = false;
        bool selectionRetained = false;
        bool sameRuleReopened = false;
        bool reopenedValueVerified = false;
        bool finalClose = false;
        bool documentMetadataPreserved = false;
        bool revisionAdvancedOnce = false;
        bool entryIdsPreserved = false;
        bool entryPayloadPreserved = false;
        bool constraintsPreserved = false;
        bool configuredValuesPreserved = false;
        bool effectiveValuesPreserved = false;
        bool oneOperation = false;
        bool siblingPreserved = false;
        JsonObject comparison = new();
        string afterRaw = beforeRaw;

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool opened = OpenDescriptionEditor(run);
            bool staged = opened && run.SetDialogValue("SecpolConnectionSecurityRuleDescription", changedDescription);
            applied = staged && run.ClickDialogButton("SecpolPropertiesApply") &&
                run.WaitForDialogStatus("Applied and verified", WaitTimeout);
            afterRaw = File.ReadAllText(fixturePath);
            comparison = CompareFixtureEntries(
                beforeRaw,
                afterRaw,
                descriptionId,
                changedDescription,
                out documentMetadataPreserved,
                out revisionAdvancedOnce,
                out entryIdsPreserved,
                out entryPayloadPreserved,
                out constraintsPreserved,
                out configuredValuesPreserved,
                out effectiveValuesPreserved);
            string[] operationEntryIds = FirstOperationEntryIdsOrEmpty(fixturePath);
            oneOperation = SecpolPolicyFixture.OperationCount(fixturePath) == 1 &&
                operationEntryIds.SequenceEqual([descriptionId], StringComparer.Ordinal);
            detailsRefreshed = run.DialogValue("SecpolConnectionSecurityRuleDetails")
                .Contains("Description: Updated by the E2E properties editor", StringComparison.Ordinal);
            bool detailsClosed = run.ClickDialogButton("SecpolPropertiesCancel") &&
                run.WaitForDialogGone("SecpolPropertyStatus", WaitTimeout);
            ownerReturned = detailsClosed && run.ProcessWindowResponds("Local Security Policy", TimeSpan.FromSeconds(2));
            string selectedRow = string.Empty;
            selectionRetained = ownerReturned && ControlTestSupport.WaitUntil(() =>
            {
                selectedRow = run.ListRows()
                    .FirstOrDefault(row => row.Contains("E2E connection sample", StringComparison.Ordinal)) ?? string.Empty;
                return selectedRow.Length > 0 && run.IsPolicyRowSelected(selectedRow) && run.PropertiesEnabled;
            }, TimeSpan.FromSeconds(3));
            sameRuleReopened = selectionRetained && run.ClickProperties() &&
                run.WaitForDialog("SecpolConnectionSecurityRuleDescription", WaitTimeout);
            reopenedValueVerified = sameRuleReopened &&
                run.DialogValue("SecpolConnectionSecurityRuleDescription") == changedDescription &&
                run.DialogValue("SecpolConnectionSecurityRuleDetails")
                    .Contains("Description: Updated by the E2E properties editor", StringComparison.Ordinal);
            finalClose = sameRuleReopened && run.ClickDialogButton("SecpolPropertiesCancel") &&
                run.WaitForDialogGone("SecpolPropertyStatus", WaitTimeout);
            siblingPreserved = SecpolPolicyFixture.StringValue(fixturePath, siblingDescriptionId, "configured") == "Sibling description stays untouched";
            string proofPath = string.Empty;
            string proofError = string.Empty;
            try
            {
                proofPath = WritePersistenceProof(
                    config,
                    fixturePath,
                    beforeRaw,
                    afterRaw,
                    descriptionId,
                    siblingDescriptionId,
                    comparison,
                    documentMetadataPreserved,
                    revisionAdvancedOnce,
                    entryIdsPreserved,
                    entryPayloadPreserved,
                    constraintsPreserved,
                    configuredValuesPreserved,
                    effectiveValuesPreserved,
                    oneOperation,
                    siblingPreserved,
                    detailsRefreshed,
                    ownerReturned,
                    selectionRetained,
                    sameRuleReopened,
                    reopenedValueVerified,
                    finalClose);
                E2EResults.Note("secpol.connection-description.persistence-proof", proofPath);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                proofError = $"{error.GetType().Name}: {error.Message}";
            }

            bool typedFieldsPreserved = constraintsPreserved && configuredValuesPreserved && effectiveValuesPreserved;
            E2EResults.Record(
                "secpol.connection-description.apply-is-one-entry-with-readback",
                applied && documentMetadataPreserved && revisionAdvancedOnce && entryIdsPreserved && entryPayloadPreserved &&
                    typedFieldsPreserved && oneOperation && siblingPreserved &&
                    ownerReturned && selectionRetained && sameRuleReopened && reopenedValueVerified && finalClose && detailsRefreshed && proofPath.Length > 0,
                $"Opened={opened}; staged={staged}; Applied and verified={applied}; configured description='{SecpolPolicyFixture.StringValue(fixturePath, descriptionId, "configured")}'; document metadata preserved={documentMetadataPreserved}; revision advanced once={revisionAdvancedOnce}; entry IDs and order preserved={entryIdsPreserved}; all entry payload preserved except target text={entryPayloadPreserved}; constraints preserved={constraintsPreserved}; configured values preserved except target text={configuredValuesPreserved}; effective values preserved={effectiveValuesPreserved}; sibling preserved={siblingPreserved}; one target operation={oneOperation}; details refreshed={detailsRefreshed}; sheet closed={ownerReturned}; selection retained after owner return={selectionRetained}; same row reopened={sameRuleReopened}; accepted value reopened={reopenedValueVerified}; final close={finalClose}; raw JSON changed={beforeRaw != afterRaw}; proof='{proofPath}'; proof error='{proofError}'.");
        }

        AssertNoFailuresSince(checkStart, "Connection-security description Apply changed unrelated fields or lost its readback.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolConnectionSecurity_DescriptionStaleDeniedAndPartialOutcomesStayVisible()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string descriptionId = RuleEntryId("description");

        string staleRoot = config.DataRootFor("secpol-connection-description-stale");
        string stalePath = SecpolPolicyFixture.CreateConnectionSecurity(staleRoot);
        using (SecpolRun stale = SecpolRun.Open(stalePath, staleRoot))
        {
            bool staged = OpenDescriptionEditor(stale) &&
                stale.SetDialogValue("SecpolConnectionSecurityRuleDescription", "stale description");
            AdvanceRevision(stalePath);
            bool rejected = staged && stale.ClickDialogButton("SecpolPropertiesApply") &&
                stale.WaitForDialogStatus("changed since it was read", WaitTimeout);
            E2EResults.Record(
                "secpol.connection-description.stale-revision-refuses-old-write",
                rejected && SecpolPolicyFixture.StringValue(stalePath, descriptionId, "configured") == InitialDescription &&
                    SecpolPolicyFixture.OperationCount(stalePath) == 0,
                $"Staged={staged}; stale status='{stale.DialogStatus}'; configured remains original={SecpolPolicyFixture.StringValue(stalePath, descriptionId, "configured") == InitialDescription}; operations={SecpolPolicyFixture.OperationCount(stalePath)}.");
            _ = stale.ClickDialogButton("SecpolPropertiesCancel");
        }

        string deniedRoot = config.DataRootFor("secpol-connection-description-denied");
        string deniedPath = SecpolPolicyFixture.CreateConnectionSecurity(deniedRoot);
        string deniedBefore = SecpolPolicyFixture.Hash(deniedPath);
        var deniedEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_E2E_SECPOL_FIXTURE_FAIL_APPLY_ACCESS_DENIED"] = "1",
        };
        using (SecpolRun denied = SecpolRun.Open(deniedPath, deniedRoot, deniedEnvironment))
        {
            bool refused = OpenDescriptionEditor(denied) &&
                denied.SetDialogValue("SecpolConnectionSecurityRuleDescription", "denied description") &&
                denied.ClickDialogButton("SecpolPropertiesApply") &&
                denied.WaitForDialogStatus("Access was denied", WaitTimeout);
            E2EResults.Record(
                "secpol.connection-description.denied-apply-preserves-fixture",
                refused && SecpolPolicyFixture.Hash(deniedPath) == deniedBefore && SecpolPolicyFixture.OperationCount(deniedPath) == 0,
                $"Denied feedback='{denied.DialogStatus}'; fixture bytes unchanged={SecpolPolicyFixture.Hash(deniedPath) == deniedBefore}; operations={SecpolPolicyFixture.OperationCount(deniedPath)}.");
            _ = denied.ClickDialogButton("SecpolPropertiesCancel");
        }

        string partialRoot = config.DataRootFor("secpol-connection-description-partial");
        string partialPath = SecpolPolicyFixture.CreateConnectionSecurity(partialRoot);
        const string partialDescription = "Durable despite readback failure";
        var partialEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_E2E_SECPOL_FIXTURE_FAIL_READBACK_AFTER_WRITE"] = "1",
        };
        using (SecpolRun partial = SecpolRun.Open(partialPath, partialRoot, partialEnvironment))
        {
            bool reported = OpenDescriptionEditor(partial) &&
                partial.SetDialogValue("SecpolConnectionSecurityRuleDescription", partialDescription) &&
                partial.ClickDialogButton("SecpolPropertiesApply") &&
                partial.WaitForDialogStatus("readback failed", WaitTimeout);
            int partialOperationCount = SecpolPolicyFixture.OperationCount(partialPath);
            string[] partialOperationEntryIds = FirstOperationEntryIdsOrEmpty(partialPath);
            E2EResults.Record(
                "secpol.connection-description.post-write-readback-failure-is-distinct",
                reported && SecpolPolicyFixture.StringValue(partialPath, descriptionId, "configured") == partialDescription &&
                    partialOperationCount == 1 && partialOperationEntryIds.SequenceEqual([descriptionId], StringComparer.Ordinal),
                $"Status='{partial.DialogStatus}'; changed configured value is durable={SecpolPolicyFixture.StringValue(partialPath, descriptionId, "configured") == partialDescription}; operation count={partialOperationCount}; operation entry IDs=[{string.Join(" | ", partialOperationEntryIds)}].");
            _ = partial.ClickDialogButton("SecpolPropertiesCancel");
        }

        string uncertainRoot = config.DataRootFor("secpol-connection-description-partial-uncertain");
        string uncertainPath = SecpolPolicyFixture.CreateConnectionSecurity(uncertainRoot);
        const string uncertainDescription = "Readback after an uncertain result";
        var uncertainEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_E2E_SECPOL_FIXTURE_PARTIAL_UNCERTAIN"] = "1",
        };
        using (SecpolRun uncertain = SecpolRun.Open(uncertainPath, uncertainRoot, uncertainEnvironment))
        {
            bool reported = OpenDescriptionEditor(uncertain) &&
                uncertain.SetDialogValue("SecpolConnectionSecurityRuleDescription", uncertainDescription) &&
                uncertain.ClickDialogButton("SecpolPropertiesApply") &&
                uncertain.WaitForDialogStatus("uncertain result", WaitTimeout);
            bool freshStatePresented = uncertain.DialogValue("SecpolConnectionSecurityRuleDescription") == uncertainDescription &&
                uncertain.DialogValue("SecpolConnectionSecurityRuleDetails")
                    .Contains("Description: Readback after an uncertain result", StringComparison.Ordinal) &&
                uncertain.DialogControlDisabled("SecpolPropertiesApply");
            int uncertainOperationCount = SecpolPolicyFixture.OperationCount(uncertainPath);
            string[] uncertainOperationEntryIds = FirstOperationEntryIdsOrEmpty(uncertainPath);
            E2EResults.Record(
                "secpol.connection-description.partial-uncertain-refreshes-before-editing",
                reported && freshStatePresented &&
                    SecpolPolicyFixture.StringValue(uncertainPath, descriptionId, "configured") == uncertainDescription &&
                    uncertainOperationCount == 1 && uncertainOperationEntryIds.SequenceEqual([descriptionId], StringComparer.Ordinal),
                $"Status='{uncertain.DialogStatus}'; fresh configured text presented={freshStatePresented}; durable value observed={SecpolPolicyFixture.StringValue(uncertainPath, descriptionId, "configured") == uncertainDescription}; operation count={uncertainOperationCount}; operation entry IDs=[{string.Join(" | ", uncertainOperationEntryIds)}].");
            _ = uncertain.ClickDialogButton("SecpolPropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "Connection-security description failure outcomes were hidden or misattributed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolConnectionSecurity_RefusedDescriptionKeepsTheDraft()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string descriptionId = RuleEntryId("description");
        string dataRoot = GuiGate.Config.DataRootFor("secpol-connection-description-draft");
        string path = SecpolPolicyFixture.CreateConnectionSecurity(dataRoot);
        using (SecpolRun run = SecpolRun.Open(path, dataRoot))
        {
            bool staged = OpenDescriptionEditor(run) &&
                run.SetDialogValue("SecpolConnectionSecurityRuleDescription", "Draft of this user");
            SetConfiguredText(path, descriptionId, "Text of the other administrator");
            AdvanceRevision(path);
            bool refused = staged && run.ClickDialogButton("SecpolPropertiesApply") &&
                run.WaitForDialogStatus("changed since it was read", WaitTimeout);
            string shown = run.DialogValue("SecpolConnectionSecurityRuleDescription");
            string details = run.DialogValue("SecpolConnectionSecurityRuleDetails");
            bool canApply = run.WaitForDialogControlVisibleAndEnabled("SecpolPropertiesApply", WaitTimeout);
            E2EResults.Record(
                "secpol.connection-description.refused-save-keeps-the-draft",
                refused && shown == "Draft of this user" && canApply &&
                    details.Contains("Text of the other administrator", StringComparison.Ordinal) &&
                    SecpolPolicyFixture.StringValue(path, descriptionId, "configured") == "Text of the other administrator",
                $"Staged={staged}; refused={refused}; box='{shown}'; Apply enabled={canApply}; details hold the latest text={details.Contains("Text of the other administrator", StringComparison.Ordinal)}; status='{run.DialogStatus}'.");

            bool applied = refused && run.ClickDialogButton("SecpolPropertiesApply") &&
                run.WaitForDialogStatus("applied and verified", WaitTimeout);
            E2EResults.Record(
                "secpol.connection-description.second-apply-saves-the-draft",
                applied && SecpolPolicyFixture.StringValue(path, descriptionId, "configured") == "Draft of this user",
                $"Applied={applied}; saved='{SecpolPolicyFixture.StringValue(path, descriptionId, "configured")}'; status='{run.DialogStatus}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "A refused connection-security description lost the text of the user.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolConnectionSecurity_DescriptionKeepsItsLineBreaks()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string descriptionId = RuleEntryId("description");
        string dataRoot = GuiGate.Config.DataRootFor("secpol-connection-description-lines");
        string path = SecpolPolicyFixture.CreateConnectionSecurity(dataRoot);
        SetConfiguredText(path, descriptionId, "First line\r\nSecond line");
        using (SecpolRun run = SecpolRun.Open(path, dataRoot))
        {
            bool dirty = OpenDescriptionEditor(run) &&
                run.SetDialogValue("SecpolConnectionSecurityRuleDescription", "Something else") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPropertiesApply", WaitTimeout);
            bool clean = dirty && run.ClickDialogButton("SecpolConnectionSecurityRuleUndo") &&
                ControlTestSupport.WaitUntil(() => run.DialogControlDisabled("SecpolPropertiesApply"), WaitTimeout);
            bool dirtyAgain = clean && run.SetDialogValue("SecpolConnectionSecurityRuleDescription", "First line\rSecond line!") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPropertiesApply", WaitTimeout);
            bool cleanAgain = dirtyAgain && run.SetDialogValue("SecpolConnectionSecurityRuleDescription", "First line\rSecond line") &&
                ControlTestSupport.WaitUntil(() => run.DialogControlDisabled("SecpolPropertiesApply"), WaitTimeout);
            E2EResults.Record(
                "secpol.connection-description.old-text-is-not-an-edit",
                clean && cleanAgain && SecpolPolicyFixture.OperationCount(path) == 0,
                $"Edited={dirty}; clean after Undo={clean}; edited again={dirtyAgain}; clean after the old text was typed={cleanAgain}; status='{run.DialogStatus}'.");

            bool applied = run.SetDialogValue("SecpolConnectionSecurityRuleDescription", "First line\rSecond line, edited") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPropertiesApply", WaitTimeout) &&
                run.ClickDialogButton("SecpolPropertiesApply") && run.WaitForDialogStatus("applied and verified", WaitTimeout);
            string saved = SecpolPolicyFixture.StringValue(path, descriptionId, "configured");
            E2EResults.Record(
                "secpol.connection-description.edit-keeps-the-line-end",
                applied && saved == "First line\r\nSecond line, edited",
                $"Applied={applied}; saved='{saved.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "The line breaks of a connection-security description were changed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolConnectionSecurity_DescriptionEditorIsReadOnlyForDeniedOrDuplicateIdentity()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;

        string deniedRoot = config.DataRootFor("secpol-connection-description-unavailable");
        string deniedPath = SecpolPolicyFixture.CreateConnectionSecurity(deniedRoot);
        SetConfiguredStatus(deniedPath, RuleEntryId("description"), "Denied");
        string deniedBefore = SecpolPolicyFixture.Hash(deniedPath);
        using (SecpolRun denied = SecpolRun.Open(deniedPath, deniedRoot))
        {
            bool opened = OpenDescriptionEditor(denied);
            bool readOnly = opened && denied.DialogControlDisabled("SecpolConnectionSecurityRuleDescription") &&
                denied.DialogValue("SecpolConnectionSecurityRuleDetails").Contains("Description: Access denied", StringComparison.OrdinalIgnoreCase);
            _ = denied.ClickDialogButton("SecpolPropertiesCancel");
            E2EResults.Record(
                "secpol.connection-description.denied-value-remains-read-only",
                readOnly && SecpolPolicyFixture.Hash(deniedPath) == deniedBefore && SecpolPolicyFixture.OperationCount(deniedPath) == 0,
                $"Details opened={opened}; unavailable description editable={denied.DialogControlEnabled("SecpolConnectionSecurityRuleDescription")}; fixture unchanged={SecpolPolicyFixture.Hash(deniedPath) == deniedBefore}; operations={SecpolPolicyFixture.OperationCount(deniedPath)}.");
        }

        string duplicateRoot = config.DataRootFor("secpol-connection-description-duplicate-identity");
        string duplicatePath = SecpolPolicyFixture.CreateConnectionSecurity(duplicateRoot);
        DuplicateIdentity(duplicatePath);
        string duplicateBefore = SecpolPolicyFixture.Hash(duplicatePath);
        using (SecpolRun duplicate = SecpolRun.Open(duplicatePath, duplicateRoot))
        {
            bool page = duplicate.OpenFirewallChildren() && duplicate.ActivateListRow("Connection Security Rules") &&
                duplicate.WaitForPageTitle("Connection Security Rules", WaitTimeout);
            bool rowVisible = page && duplicate.WaitForRowsContaining("E2E connection sample", WaitTimeout);
            if (rowVisible && duplicate.SelectRuleRowContaining("E2E connection sample"))
            {
                _ = duplicate.ClickProperties();
            }

            bool editorRefused = !duplicate.WaitForDialog("SecpolConnectionSecurityRuleDescription", TimeSpan.FromMilliseconds(500));
            E2EResults.Record(
                "secpol.connection-description.duplicate-identity-refuses-edit-route",
                page && editorRefused && SecpolPolicyFixture.Hash(duplicatePath) == duplicateBefore &&
                    SecpolPolicyFixture.OperationCount(duplicatePath) == 0,
                $"Page={page}; duplicate row visible={rowVisible}; description editor opened={ !editorRefused}; fixture unchanged={SecpolPolicyFixture.Hash(duplicatePath) == duplicateBefore}; operations={SecpolPolicyFixture.OperationCount(duplicatePath)}.");
        }

        AssertNoFailuresSince(checkStart, "A denied value or duplicate native identity reached the editable description route.");
    }

    private static bool OpenDescriptionEditor(SecpolRun run) =>
        run.OpenFirewallChildren()
        && run.ActivateListRow("Connection Security Rules")
        && run.WaitForRowsContaining("E2E connection sample", WaitTimeout)
        && run.SelectRuleRowContaining("E2E connection sample")
        && run.ClickProperties()
        && run.WaitForDialog("SecpolConnectionSecurityRuleDescription", WaitTimeout)
        && run.WaitForDialog("SecpolPropertyStatus", WaitTimeout);

    private static string RuleEntryId(string field)
        => RuleEntryId(NativeRuleId, field);

    private static string RuleEntryId(string nativeId, string field)
    {
        string encoded = "b64-" + Convert.ToBase64String(Encoding.UTF8.GetBytes(nativeId))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        return "connection-security.rule." + encoded + "." + field;
    }

    private static JsonObject CompareFixtureEntries(
        string beforeRaw,
        string afterRaw,
        string targetDescriptionId,
        string expectedDescription,
        out bool documentMetadataPreserved,
        out bool revisionAdvancedOnce,
        out bool entryIdsPreserved,
        out bool entryPayloadPreserved,
        out bool constraintsPreserved,
        out bool configuredValuesPreserved,
        out bool effectiveValuesPreserved)
    {
        JsonObject beforeRoot = JsonNode.Parse(beforeRaw)?.AsObject()
            ?? throw new InvalidDataException("The pre-Apply connection-security fixture is missing.");
        JsonObject afterRoot = JsonNode.Parse(afterRaw)?.AsObject()
            ?? throw new InvalidDataException("The post-Apply connection-security fixture is missing.");
        Dictionary<string, JsonObject> beforeEntries = ReadFixtureEntries(beforeRoot);
        Dictionary<string, JsonObject> afterEntries = ReadFixtureEntries(afterRoot);
        documentMetadataPreserved = CanonicalDocumentMetadata(beforeRoot) == CanonicalDocumentMetadata(afterRoot);
        long beforeRevision = beforeRoot["revision"]?.GetValue<long>() ?? 0;
        long afterRevision = afterRoot["revision"]?.GetValue<long>() ?? 0;
        revisionAdvancedOnce = afterRevision == beforeRevision + 1;
        string[] beforeIds = beforeRoot["entries"]!.AsArray()
            .Select(item => item!["id"]!.GetValue<string>()).ToArray();
        string[] afterIds = afterRoot["entries"]!.AsArray()
            .Select(item => item!["id"]!.GetValue<string>()).ToArray();
        entryIdsPreserved = beforeIds.SequenceEqual(afterIds, StringComparer.Ordinal) &&
            beforeIds.Distinct(StringComparer.Ordinal).Count() == beforeIds.Length &&
            afterIds.Distinct(StringComparer.Ordinal).Count() == afterIds.Length;

        var entryComparisons = new JsonArray();
        entryPayloadPreserved = entryIdsPreserved;
        constraintsPreserved = entryIdsPreserved;
        configuredValuesPreserved = entryIdsPreserved;
        effectiveValuesPreserved = entryIdsPreserved;
        foreach (string entryId in beforeIds.Union(afterIds, StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal))
        {
            beforeEntries.TryGetValue(entryId, out JsonObject? beforeEntry);
            afterEntries.TryGetValue(entryId, out JsonObject? afterEntry);
            if (beforeEntry is null || afterEntry is null)
            {
                constraintsPreserved = false;
                configuredValuesPreserved = false;
                effectiveValuesPreserved = false;
                entryPayloadPreserved = false;
                entryComparisons.Add(new JsonObject
                {
                    ["entryId"] = entryId,
                    ["presentBefore"] = beforeEntry is not null,
                    ["presentAfter"] = afterEntry is not null,
                    ["preserved"] = false,
                });
                continue;
            }

            string beforeKind = beforeEntry["kind"]?.GetValue<string>() ?? string.Empty;
            string afterKind = afterEntry["kind"]?.GetValue<string>() ?? string.Empty;
            bool kindPreserved = string.Equals(beforeKind, afterKind, StringComparison.Ordinal);
            bool constraintPreserved = kindPreserved &&
                CanonicalJson(beforeEntry["constraint"]) == CanonicalJson(afterEntry["constraint"]);
            bool configuredPreserved;
            bool descriptionChangedAsRequested = false;
            if (string.Equals(entryId, targetDescriptionId, StringComparison.Ordinal))
            {
                string? beforeText = beforeEntry["configured"]?["text"]?.GetValue<string>();
                string? afterText = afterEntry["configured"]?["text"]?.GetValue<string>();
                descriptionChangedAsRequested =
                    string.Equals(afterText, expectedDescription, StringComparison.Ordinal) &&
                    !string.Equals(beforeText, afterText, StringComparison.Ordinal);
                configuredPreserved = kindPreserved &&
                    CanonicalJson(beforeEntry["configured"], beforeKind, omitText: true) ==
                    CanonicalJson(afterEntry["configured"], afterKind, omitText: true) &&
                    descriptionChangedAsRequested;
            }
            else
            {
                configuredPreserved = kindPreserved &&
                    CanonicalJson(beforeEntry["configured"], beforeKind) ==
                    CanonicalJson(afterEntry["configured"], afterKind);
            }

            bool effectivePreserved = kindPreserved &&
                CanonicalJson(beforeEntry["effective"], beforeKind) ==
                CanonicalJson(afterEntry["effective"], afterKind);
            bool payloadPreserved = kindPreserved &&
                CanonicalEntryJson(beforeEntry, string.Equals(entryId, targetDescriptionId, StringComparison.Ordinal)) ==
                CanonicalEntryJson(afterEntry, string.Equals(entryId, targetDescriptionId, StringComparison.Ordinal));
            constraintsPreserved &= constraintPreserved;
            configuredValuesPreserved &= configuredPreserved;
            effectiveValuesPreserved &= effectivePreserved;
            entryPayloadPreserved &= payloadPreserved;
            entryComparisons.Add(new JsonObject
            {
                ["entryId"] = entryId,
                ["kindBefore"] = beforeKind,
                ["kindAfter"] = afterKind,
                ["kindPreserved"] = kindPreserved,
                ["constraintPreserved"] = constraintPreserved,
                ["configuredValuePreserved"] = configuredPreserved,
                ["effectiveValuePreserved"] = effectivePreserved,
                ["entireEntryPayloadPreservedExceptTargetText"] = payloadPreserved,
                ["descriptionChangedAsRequested"] = descriptionChangedAsRequested,
                ["beforeConstraintCanonical"] = CanonicalJson(beforeEntry["constraint"]),
                ["afterConstraintCanonical"] = CanonicalJson(afterEntry["constraint"]),
                ["beforeConfiguredCanonical"] = CanonicalJson(beforeEntry["configured"], beforeKind),
                ["afterConfiguredCanonical"] = CanonicalJson(afterEntry["configured"], afterKind),
                ["beforeEffectiveCanonical"] = CanonicalJson(beforeEntry["effective"], beforeKind),
                ["afterEffectiveCanonical"] = CanonicalJson(afterEntry["effective"], afterKind),
            });
        }

        return new JsonObject
        {
            ["documentMetadataPreserved"] = documentMetadataPreserved,
            ["revisionAdvancedOnce"] = revisionAdvancedOnce,
            ["entryIdsBefore"] = new JsonArray(beforeIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            ["entryIdsAfter"] = new JsonArray(afterIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            ["entryIdsAndOrderPreserved"] = entryIdsPreserved,
            ["allEntryPayloadPreservedExceptTargetText"] = entryPayloadPreserved,
            ["constraintsPreserved"] = constraintsPreserved,
            ["configuredValuesPreservedExceptRequestedText"] = configuredValuesPreserved,
            ["effectiveValuesPreserved"] = effectiveValuesPreserved,
            ["targetDescriptionEntryId"] = targetDescriptionId,
            ["expectedDescription"] = expectedDescription,
            ["entryComparisons"] = entryComparisons,
        };
    }

    private static Dictionary<string, JsonObject> ReadFixtureEntries(JsonObject root) =>
        root["entries"]?.AsArray()
            .Select(item => item?.AsObject() ?? throw new InvalidDataException("A connection-security fixture entry is null."))
            .ToDictionary(
                item => item["id"]?.GetValue<string>() ?? throw new InvalidDataException("A fixture entry ID is missing."),
                StringComparer.Ordinal)
        ?? throw new InvalidDataException("The connection-security fixture entries are missing.");

    private static string CanonicalJson(JsonNode? node, string? entryKind = null, bool omitText = false)
    {
        JsonNode? normalized = node?.DeepClone();
        if (entryKind is not null && !string.Equals(entryKind, "Duration", StringComparison.Ordinal) &&
            normalized is JsonObject valueState &&
            valueState["indefinite"] is JsonValue indefiniteNode &&
            indefiniteNode.TryGetValue<bool>(out bool indefinite) && !indefinite)
        {
            valueState.Remove("indefinite");
        }

        if (omitText && normalized is JsonObject textState)
        {
            textState.Remove("text");
        }

        return CanonicalizeNode(normalized)?.ToJsonString() ?? "null";
    }

    private static string CanonicalEntryJson(JsonObject entry, bool omitConfiguredText)
    {
        JsonObject normalized = entry.DeepClone().AsObject();
        string kind = normalized["kind"]?.GetValue<string>() ?? string.Empty;
        if (normalized["configured"] is JsonObject configured)
        {
            NormalizeFixtureValue(configured, kind, omitConfiguredText);
        }

        if (normalized["effective"] is JsonObject effective)
        {
            NormalizeFixtureValue(effective, kind, omitText: false);
        }

        return CanonicalizeNode(normalized)?.ToJsonString() ?? "null";
    }

    private static void NormalizeFixtureValue(JsonObject value, string kind, bool omitText)
    {
        if (!string.Equals(kind, "Duration", StringComparison.Ordinal) &&
            value["indefinite"] is JsonValue indefiniteNode &&
            indefiniteNode.TryGetValue<bool>(out bool indefinite) && !indefinite)
        {
            value.Remove("indefinite");
        }

        if (omitText)
        {
            value.Remove("text");
        }
    }

    private static string CanonicalDocumentMetadata(JsonObject root)
    {
        JsonObject metadata = root.DeepClone().AsObject();
        metadata.Remove("entries");
        metadata.Remove("operations");
        metadata.Remove("revision");
        return CanonicalizeNode(metadata)?.ToJsonString() ?? "null";
    }

    private static JsonNode? CanonicalizeNode(JsonNode? node)
    {
        if (node is JsonObject objectNode)
        {
            var sorted = new JsonObject();
            foreach ((string key, JsonNode? value) in objectNode.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                sorted[key] = CanonicalizeNode(value);
            }

            return sorted;
        }

        if (node is JsonArray arrayNode)
        {
            return new JsonArray(arrayNode.Select(CanonicalizeNode).ToArray());
        }

        return node?.DeepClone();
    }

    private static string WritePersistenceProof(
        E2EConfig config,
        string fixturePath,
        string beforeRaw,
        string afterRaw,
        string targetDescriptionId,
        string siblingDescriptionId,
        JsonObject comparison,
        bool documentMetadataPreserved,
        bool revisionAdvancedOnce,
        bool entryIdsPreserved,
        bool entryPayloadPreserved,
        bool constraintsPreserved,
        bool configuredValuesPreserved,
        bool effectiveValuesPreserved,
        bool oneOperation,
        bool siblingPreserved,
        bool detailsRefreshed,
        bool ownerReturned,
        bool selectionRetained,
        bool sameRuleReopened,
        bool reopenedValueVerified,
        bool finalClose)
    {
        JsonObject beforeRoot = JsonNode.Parse(beforeRaw)?.AsObject()
            ?? throw new InvalidDataException("The pre-Apply fixture cannot be included in the proof.");
        JsonObject afterRoot = JsonNode.Parse(afterRaw)?.AsObject()
            ?? throw new InvalidDataException("The post-Apply fixture cannot be included in the proof.");
        string directory = Path.Combine(config.ArtifactsDir, "secpol-connection-description");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"{config.RunId}-apply-proof.json");
        JsonArray? operations = afterRoot["operations"]?.AsArray();
        int operationCount = operations?.Count ?? 0;
        string[] operationEntryIds = operationCount == 0
            ? []
            : operations![0]!["entryIds"]!.AsArray().Select(value => value!.GetValue<string>()).ToArray();
        long beforeRevision = beforeRoot["revision"]?.GetValue<long>() ?? 0;
        long afterRevision = afterRoot["revision"]?.GetValue<long>() ?? 0;
        var proof = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["runId"] = config.RunId,
            ["scenario"] = "Connection Security description edit through the Secpol properties sheet",
            ["fixtureFileName"] = Path.GetFileName(fixturePath),
            ["normalization"] = "Object member order and JSON formatting are ignored. Arrays remain ordered. The fixture DTO emits indefinite:false for non-Duration values; that unused typed default is ignored only when entry kind is not Duration. All other typed fields are compared.",
            ["beforeUtf8Sha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(beforeRaw))),
            ["afterUtf8Sha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(afterRaw))),
            ["beforeRevision"] = beforeRevision,
            ["afterRevision"] = afterRevision,
            ["revisionAdvancedOnce"] = revisionAdvancedOnce && afterRevision == beforeRevision + 1,
            ["operationCount"] = operationCount,
            ["operationEntryIds"] = new JsonArray(operationEntryIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            ["oneOperationTargetsOnlyDescription"] = oneOperation && operationEntryIds.SequenceEqual([targetDescriptionId], StringComparer.Ordinal),
            ["targetDescriptionEntryId"] = targetDescriptionId,
            ["siblingDescriptionEntryId"] = siblingDescriptionId,
            ["documentMetadataPreserved"] = documentMetadataPreserved,
            ["entryIdsAndOrderPreserved"] = entryIdsPreserved,
            ["allEntryPayloadPreservedExceptTargetText"] = entryPayloadPreserved,
            ["constraintsPreserved"] = constraintsPreserved,
            ["configuredValuesPreservedExceptRequestedText"] = configuredValuesPreserved,
            ["effectiveValuesPreserved"] = effectiveValuesPreserved,
            ["siblingDescriptionPreserved"] = siblingPreserved,
            ["detailsRefreshed"] = detailsRefreshed,
            ["ownerReturnedAndResponded"] = ownerReturned,
            ["selectionRetainedAfterOwnerReturn"] = selectionRetained,
            ["sameRuleReopenedWithoutReselecting"] = sameRuleReopened,
            ["acceptedDescriptionReadBackAfterReopen"] = reopenedValueVerified,
            ["finalSheetClosed"] = finalClose,
            ["comparison"] = comparison.DeepClone(),
            ["beforeFixture"] = beforeRoot,
            ["afterFixture"] = afterRoot,
        };
        File.WriteAllText(path, proof.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        return path;
    }

    private static void AdvanceRevision(string path)
    {
        JsonObject root = JsonNode.Parse(File.ReadAllBytes(path))?.AsObject()
            ?? throw new InvalidDataException("The connection-security fixture root is missing.");
        root["revision"] = checked(root["revision"]!.GetValue<long>() + 1);
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string[] FirstOperationEntryIdsOrEmpty(string path) =>
        SecpolPolicyFixture.OperationCount(path) == 0
            ? []
            : SecpolPolicyFixture.OperationEntryIds(path, 0);

    private static void SetConfiguredStatus(string path, string entryId, string status)
    {
        JsonObject root = JsonNode.Parse(File.ReadAllBytes(path))?.AsObject()
            ?? throw new InvalidDataException("The connection-security fixture root is missing.");
        JsonArray entries = root["entries"]!.AsArray();
        JsonObject entry = entries.Select(item => item!.AsObject())
            .Single(item => string.Equals(item["id"]?.GetValue<string>(), entryId, StringComparison.Ordinal));
        entry["configured"]!.AsObject()["status"] = status;
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void SetConfiguredText(string path, string entryId, string text)
    {
        JsonObject root = JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
        JsonObject entry = root["entries"]!.AsArray().Select(item => item!.AsObject())
            .Single(item => item["id"]?.GetValue<string>() == entryId);
        entry["configured"]!.AsObject()["text"] = text;
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void DuplicateIdentity(string path)
    {
        JsonObject root = JsonNode.Parse(File.ReadAllBytes(path))?.AsObject()
            ?? throw new InvalidDataException("The connection-security fixture root is missing.");
        JsonArray entries = root["entries"]!.AsArray();
        JsonObject identity = entries.Select(item => item!.AsObject())
            .Single(item => item["id"]?.GetValue<string>() == RuleEntryId("identity"));
        entries.Add(JsonNode.Parse(identity.ToJsonString()));
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows.Automation;
using System.Windows.Forms;
using Bwc.Oracle.Capture.Gpedit.Driver;
using Bwc.Oracle.Capture.Gpedit.Probe;
using Bwc.Oracle.Capture.Gpedit.Session;

namespace Bwc.Oracle.Capture.Secpol;

// Offline E2E fixture only. It exercises the same bounded, read-only Properties observation
// against a normal-integrity WinForms MMC-like frame and never opens secpol.msc.
internal static class SecpolPropertiesFixture
{
    private const string FixtureName = "winforms-secpol-properties-cancel-redaction-v1";
    private const string RowCaption = "Minimum password length";
    private const string AutoEnrollmentCaption = "Certificate Services Client - Auto-Enrollment";
    private const int StartupTimeoutSeconds = 10;
    private const uint WmClose = 0x0010;
    private static readonly Dictionary<string, (string Caption, string Value)[]> RowsByNode = new(StringComparer.Ordinal)
    {
        ["password-policy"] = [(RowCaption, "14 characters"), ("Password must meet complexity requirements", "Enabled")],
        ["lockout-policy"] = [("Account lockout duration", "15 minutes"), ("Account lockout threshold", "5 invalid attempts")],
        ["audit-policy"] = [("Audit account logon events", "Success, Failure"), ("Audit account management", "Success")],
        ["security-options"] = [("Accounts: Guest account status", "Disabled"), ("Network security: LAN Manager authentication level", "Send NTLMv2 response only")],
        ["user-rights"] = [("Access this computer from the network", "Administrators, Users"), ("Change the system time", "Administrators, LOCAL SERVICE")],
        ["advanced-account-logon"] = [("Audit Credential Validation", "Success, Failure"), ("Audit Kerberos Authentication Service", "Success")],
        ["global-object-access"] = [("File system", "Properties fixture file audit policy"), ("Registry", "Properties fixture registry audit policy")],
        ["public-key-policies"] =
        [
            ("Encrypting File System", "Fixture sibling folder"),
            ("Data Protection", "Fixture sibling folder"),
            ("BitLocker Drive Encryption", "Fixture sibling folder"),
            ("Certificate Services Client - Certificate Enrollment Policy", "Unrelated fixture policy row"),
            ("Certificate Path Validation Settings", "Unrelated fixture policy row"),
            (AutoEnrollmentCaption, "Auto-enrollment fixture row"),
        ],
    };

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private sealed record FixtureHandles(IntPtr Window, IntPtr View, IntPtr Tree, IntPtr List);

    private sealed class PropertiesForm : Form
    {
        internal PropertiesForm(string rowCaption, string currentValue, Action onCancel)
        {
            Text = "Password Policy Properties";
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            Size = new System.Drawing.Size(570, 400);

            var tabs = new TabControl { Dock = DockStyle.Top, Height = 260, Name = "FixturePropertyTabs" };
            var general = new TabPage("General") { Name = "FixtureGeneralTab" };
            general.Controls.Add(new Label
            {
                AutoSize = true,
                Location = new System.Drawing.Point(18, 18),
                Name = "FixturePropertyRowLabel",
                Text = rowCaption,
            });
            general.Controls.Add(new Label
            {
                AutoSize = true,
                Location = new System.Drawing.Point(18, 50),
                Name = "FixturePolicyValueLabel",
                Text = "Current policy value: " + currentValue,
            });
            general.Controls.Add(new TextBox
            {
                Location = new System.Drawing.Point(18, 90),
                Name = "FixtureOrdinaryEdit",
                Text = "EDIT_SECRET_SENTINEL_DO_NOT_CAPTURE",
                Width = 300,
            });
            general.Controls.Add(new TextBox
            {
                Location = new System.Drawing.Point(18, 125),
                Name = "FixturePasswordEdit",
                Text = "PASSWORD_SECRET_SENTINEL_DO_NOT_CAPTURE",
                UseSystemPasswordChar = true,
                Width = 300,
            });
            var values = new ListBox { Location = new System.Drawing.Point(18, 160), Name = "FixtureSensitiveList", Width = 300, Height = 48 };
            values.Items.Add("LISTITEM_SECRET_SENTINEL_DO_NOT_CAPTURE");
            general.Controls.Add(values);
            var secondary = new TabPage("Advanced") { Name = "FixtureAdvancedTab" };
            secondary.Controls.Add(new Label { AutoSize = true, Text = "Unselected page sentinel", Name = "FixtureUnselectedTabLabel" });
            tabs.TabPages.Add(general);
            tabs.TabPages.Add(secondary);
            tabs.SelectedIndex = 0;

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                Height = 42,
                Padding = new Padding(8),
            };
            var cancel = new Button { Name = "FixtureCancel", Text = "Cancel", AutoSize = true };
            cancel.Click += (_, _) =>
            {
                onCancel();
                Close();
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(new Button { Name = "FixtureOk", Text = "OK", Enabled = false, AutoSize = true });
            buttons.Controls.Add(new Button { Name = "FixtureApply", Text = "Apply", Enabled = false, AutoSize = true });
            Controls.Add(tabs);
            Controls.Add(buttons);
            AcceptButton = null;
            CancelButton = cancel;
            Shown += (_, _) =>
            {
                tabs.SelectTab(general);
                tabs.Focus();
            };
        }
    }

    private sealed class FixtureForm : Form
    {
        protected override bool ShowWithoutActivation => true;

        private readonly TreeView tree;
        private readonly ListView list;
        private readonly Panel view;
        private volatile int propertiesInvocations;
        private volatile int cancelInvocations;
        private volatile string lastInvokedRow = string.Empty;

        internal FixtureForm()
        {
            Text = "Security Policy Fixture";
            StartPosition = FormStartPosition.Manual;
            Location = new System.Drawing.Point(40, 40);
            Size = new System.Drawing.Size(1000, 680);
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            ShowInTaskbar = false;

            list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                Name = "FixturePolicyRows",
            };
            list.Columns.Add("Policy", 360);
            list.Columns.Add("Current value", 240);
            var menu = new MenuStrip { Name = "FixtureMenu", Dock = DockStyle.Top };
            var action = new ToolStripMenuItem("Action") { Name = "FixtureActionMenu" };
            action.DropDownItems.Add(new ToolStripMenuItem("Refresh") { Name = "FixtureRefreshMenuItem" });
            var properties = new ToolStripMenuItem("Properties") { Name = "FixturePropertiesMenuItem" };
            properties.Click += (_, _) =>
            {
                if (list.SelectedItems.Count != 1) return;
                propertiesInvocations++;
                lastInvokedRow = list.SelectedItems[0].Text;
                ListViewItem selected = list.SelectedItems[0];
                string currentValue = selected.SubItems.Count > 1 ? selected.SubItems[1].Text : string.Empty;
                var sheet = new PropertiesForm(selected.Text, currentValue, () => cancelInvocations++);
                sheet.Location = new System.Drawing.Point(Right + 12, Top + 24);
                sheet.Show(this); // Modeless so the fixture can observe and close only its owned sheet.
            };
            action.DropDownItems.Add(properties);
            menu.Items.Add(action);

            var split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterDistance = 300,
                FixedPanel = FixedPanel.Panel1,
            };
            tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, Name = "FixtureSecurityTree" };
            var root = new TreeNode("Security Settings") { Name = "fixture-security" };
            var accountPolicies = new TreeNode("Account Policies") { Name = "fixture-account-policies" };
            var passwordPolicy = new TreeNode("Password Policy") { Name = "password-policy" };
            accountPolicies.Nodes.Add(passwordPolicy);
            accountPolicies.Nodes.Add(new TreeNode("Account Lockout Policy") { Name = "lockout-policy" });
            root.Nodes.Add(accountPolicies);
            var localPolicies = new TreeNode("Local Policies") { Name = "fixture-local-policies" };
            localPolicies.Nodes.Add(new TreeNode("Audit Policy") { Name = "audit-policy" });
            localPolicies.Nodes.Add(new TreeNode("Security Options") { Name = "security-options" });
            localPolicies.Nodes.Add(new TreeNode("User Rights Assignment") { Name = "user-rights" });
            root.Nodes.Add(localPolicies);
            var advancedAudit = new TreeNode("Advanced Audit Policy Configuration") { Name = "fixture-advanced-audit" };
            var localAuditObject = new TreeNode("System Audit Policies - Local Group Policy Object") { Name = "fixture-advanced-audit-local" };
            localAuditObject.Nodes.Add(new TreeNode("Account Logon") { Name = "advanced-account-logon" });
            localAuditObject.Nodes.Add(new TreeNode("Global Object Access Auditing") { Name = "global-object-access" });
            advancedAudit.Nodes.Add(localAuditObject);
            root.Nodes.Add(advancedAudit);
            root.Nodes.Add(new TreeNode("Public Key Policies") { Name = "public-key-policies" });
            tree.Nodes.Add(root);
            root.Expand();
            accountPolicies.Expand();
            localPolicies.Expand();
            advancedAudit.Expand();
            localAuditObject.Expand();
            tree.SelectedNode = localPolicies.Nodes[2];
            accountPolicies.Collapse();
            advancedAudit.Collapse();
            localAuditObject.Collapse();
            tree.AfterSelect += (_, eventArgs) => ShowRowsForNode(eventArgs.Node);

            view = new Panel { Dock = DockStyle.Fill, Name = "FixturePolicyView" };
            view.Controls.Add(list);
            split.Panel1.Controls.Add(tree);
            split.Panel2.Controls.Add(view);
            Controls.Add(split);
            Controls.Add(menu);
            MainMenuStrip = menu;
            ShowRowsForNode(tree.SelectedNode);
        }

        internal FixtureHandles ReadHandles() => new(Handle, view.Handle, tree.Handle, list.Handle);
        internal int PropertiesInvocations => propertiesInvocations;
        internal int CancelInvocations => cancelInvocations;
        internal string LastInvokedRow => lastInvokedRow;

        private void ShowRowsForNode(TreeNode? node)
        {
            list.BeginUpdate();
            list.Items.Clear();
            if (node is not null && RowsByNode.TryGetValue(node.Name, out (string Caption, string Value)[]? nodeRows))
            {
                foreach ((string caption, string value) in nodeRows)
                    list.Items.Add(new ListViewItem([caption, value]));
                if (list.Items.Count > 0) list.Items[0].Selected = true;
            }
            list.EndUpdate();
        }

        internal bool ActivateTreeForUia(IntPtr previousForeground)
        {
            uint currentThread = GetCurrentThreadId();
            uint previousThread = previousForeground == IntPtr.Zero
                ? 0
                : Win32.GetWindowThreadProcessId(previousForeground, out _);
            bool attached = previousThread != 0 && AttachThreadInput(currentThread, previousThread, true);
            try
            {
                bool foregroundSet = SetForegroundWindow(Handle);
                Activate();
                tree.SelectedNode = tree.Nodes[0].Nodes[1].Nodes[2];
                bool focused = tree.Focus();
                AutomationElement treeElement = AutomationElement.FromHandle(tree.Handle);
                List<AutomationElement> targetNodes = ProbeUia.OfType(treeElement, ControlType.TreeItem, TreeScope.Descendants)
                    .Where(node => string.Equals(ProbeUia.Clean(ProbeUia.NameOf(node)), "User Rights Assignment", StringComparison.Ordinal))
                    .ToList();
                if (targetNodes.Count != 1 || !targetNodes[0].TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? selectionObject))
                    return false;
                ((SelectionItemPattern)selectionObject).Select();
                bool selected = ((SelectionItemPattern)selectionObject).Current.IsSelected;
                return foregroundSet && focused && tree.Focused && selected && DriverNative.GetForegroundWindow() == Handle;
            }
            finally
            {
                if (attached) AttachThreadInput(currentThread, previousThread, false);
            }
        }

    }

    internal static int Run(RepoPaths repo)
    {
        if (SessionGuards.IsElevated())
            throw new InvalidOperationException("fixture-e2e must run from a standard-integrity shell so its fixture window remains normal-integrity");

        using var ready = new ManualResetEventSlim();
        using var exited = new ManualResetEventSlim();
        FixtureForm? form = null;
        FixtureHandles? handles = null;
        Exception? uiThreadFailure = null;
        bool windowClosed = false;
        bool fixtureForegroundReady = false;
        IntPtr originalForeground = DriverNative.GetForegroundWindow();
        var uiThread = new Thread(() =>
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var fixtureForm = new FixtureForm();
                form = fixtureForm;
                fixtureForm.Shown += (_, _) =>
                {
                    fixtureForegroundReady = fixtureForm.ActivateTreeForUia(originalForeground);
                    handles = fixtureForm.ReadHandles();
                    ready.Set();
                };
                Application.Run(fixtureForm);
            }
            catch (Exception error)
            {
                uiThreadFailure = error;
                ready.Set();
            }
            finally
            {
                exited.Set();
            }
        })
        {
            IsBackground = true,
            Name = "Bwc Secpol properties fixture UI",
        };
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();

        var checks = new JsonArray();
        bool allPass = true;
        void Check(string name, bool pass, string detail)
        {
            checks.Add(new JsonObject { ["check"] = name, ["pass"] = pass, ["detail"] = detail });
            allPass &= pass;
            Console.WriteLine($"fixture-e2e: {(pass ? "PASS" : "FAIL")} {name}{(pass ? string.Empty : " - " + detail)}");
        }

        JsonObject? wrongFamily = null;
        JsonObject? wrongRow = null;
        JsonObject? properties = null;
        JsonObject? globalFileProperties = null;
        JsonObject? globalRegistryProperties = null;
        JsonObject? globalWrongPath = null;
        JsonObject? globalWrongRow = null;
        JsonObject? autoEnrollmentProperties = null;
        JsonObject? autoEnrollmentWrongPath = null;
        JsonObject? autoEnrollmentWrongCase = null;
        JsonObject? propertiesBatch = null;
        JsonObject? initialSelectionDiagnostics = null;
        string output = Path.Combine(repo.Root, "artifacts", "oracle", "secpol", "fixture-e2e", "secpol-properties-fixture.json");
        string batchOutput = Path.Combine(repo.Root, "artifacts", "oracle", "secpol", "fixture-e2e", "secpol-properties-batch-fixture.json");
        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(StartupTimeoutSeconds)))
                throw new TimeoutException($"fixture window did not become ready within {StartupTimeoutSeconds} seconds");
            if (uiThreadFailure is not null) throw new InvalidOperationException("fixture UI thread failed to start", uiThreadFailure);
            if (handles is null || form is null) throw new InvalidOperationException("fixture did not publish its Win32 handles");
            if (!fixtureForegroundReady) throw new InvalidOperationException("fixture could not focus its synthetic tree for the reversible foreground-restoration check");

            AutomationElement main = AutomationElement.FromHandle(handles.Window);
            AutomationElement tree = AutomationElement.FromHandle(handles.Tree);
            AutomationElement view = AutomationElement.FromHandle(handles.View);
            Process process = Process.GetCurrentProcess();
            string expectedClass = ProbeWindows.ClassOf(handles.Window);
            string expectedTitle = ProbeWindows.TitleOf(handles.Window);
            var targetWindow = ReadWindow(handles.Window);
            string? VerifyIdentity()
            {
                if (process.HasExited || !Win32Ext.IsWindow(handles.Window)) return "synthetic fixture process or frame exited";
                if (!Win32.IsWindowVisible(handles.Window)) return "synthetic fixture frame is no longer visible";
                if (!string.Equals(ProbeWindows.ClassOf(handles.Window), expectedClass, StringComparison.Ordinal)
                    || !string.Equals(ProbeWindows.TitleOf(handles.Window), expectedTitle, StringComparison.Ordinal))
                    return "synthetic fixture frame class or title changed";
                Win32.GetWindowThreadProcessId(handles.Window, out uint ownerPid);
                return ownerPid == (uint)process.Id ? null : $"synthetic fixture frame belongs to pid {ownerPid}, expected {process.Id}";
            }
            var target = new SecpolProperties.Target(process, targetWindow, main, tree, view, true, VerifyIdentity);

            initialSelectionDiagnostics = ReadSelectionDiagnostics(tree, "User Rights Assignment");
            Console.WriteLine($"fixture-e2e: initial tree selection={initialSelectionDiagnostics.ToJsonString()}");

            int batchPropertiesBefore = form.PropertiesInvocations;
            int batchCancelsBefore = form.CancelInvocations;
            propertiesBatch = SecpolProperties.CaptureBatchFixture(target);
            JsonArray batchRows = propertiesBatch["rows"] as JsonArray ?? [];
            List<JsonObject> capturedBatchRows = batchRows.OfType<JsonObject>()
                .Where(row => row["status"]?.GetValue<string>() == "captured")
                .ToList();
            int batchFamilyDiversity = capturedBatchRows.Select(row => row["family"]?.GetValue<string>())
                .Where(family => !string.IsNullOrWhiteSpace(family)).Distinct(StringComparer.Ordinal).Count();
            JsonArray? initialBatchPath = propertiesBatch["initialState"]?["treePath"] as JsonArray;
            bool batchStartsAwayFromTargets = initialBatchPath?.LastOrDefault()?.GetValue<string>() == "User Rights Assignment";
            bool batchRowsRestored = propertiesBatch["restoration"]?["restored"]?.GetValue<bool>() == true
                && propertiesBatch["restoration"]?["rowSelectionRestored"]?.GetValue<bool>() == true;
            JsonArray batchExpansionChanges = propertiesBatch["restoration"]?["expansionChanges"] as JsonArray ?? [];
            bool batchExpansionsRestored = batchExpansionChanges.Count >= 2
                && batchExpansionChanges.OfType<JsonObject>().All(change => change["status"]?.GetValue<string>() == "collapsed-back-to-original");
            Check("Properties batch starts on a different branch, captures multiple exact rows, and restores tree/row/focus",
                batchStartsAwayFromTargets && capturedBatchRows.Count >= 2 && batchFamilyDiversity >= 2 && batchRowsRestored && batchExpansionsRestored,
                $"initialBranch={initialBatchPath?.LastOrDefault()?.GetValue<string>()}; capturedRows={capturedBatchRows.Count}; families={batchFamilyDiversity}; expansionRestoration={batchExpansionsRestored}; restoration={propertiesBatch["restoration"]?["restored"]?.GetValue<bool>()}");
            int batchPropertyInvokes = propertiesBatch["safety"]?["propertiesMenuItemInvocations"]?.GetValue<int>() ?? 0;
            int batchCancelInvokes = propertiesBatch["safety"]?["cancelButtonInvocations"]?.GetValue<int>() ?? 0;
            JsonArray batchFamilies = propertiesBatch["families"] as JsonArray ?? [];
            int unsupportedFamilyScopes = batchFamilies.OfType<JsonObject>()
                .Count(family => family["status"]?.GetValue<string>() == "unsupported");
            Check("batch records unavailable fixed scopes as unsupported and keeps partial completeness",
                unsupportedFamilyScopes > 0 && propertiesBatch["result"]?.GetValue<string>() == "partial",
                $"unsupportedScopes={unsupportedFamilyScopes}; result={propertiesBatch["result"]?.GetValue<string>()}");
            JsonArray batchGlobalRows = new(batchRows.OfType<JsonObject>()
                .Where(row => row["family"]?.GetValue<string>() == "global-object-access")
                .Select(row => (JsonNode?)row.DeepClone())
                .ToArray());
            bool exactGlobalBatchRows = batchGlobalRows.Count == 2
                && batchGlobalRows.OfType<JsonObject>().All(row => row["status"]?.GetValue<string>() == "captured")
                && batchGlobalRows.OfType<JsonObject>().Select(row => row["rowCaption"]?.GetValue<string>() ?? string.Empty)
                    .OrderBy(caption => caption, StringComparer.Ordinal)
                    .SequenceEqual(new[] { "File system", "Registry" }, StringComparer.Ordinal);
            bool advancedRouteExcludedGlobal = !batchRows.OfType<JsonObject>().Any(row =>
                row["family"]?.GetValue<string>() == "advanced-audit"
                && row["rowCaption"]?.GetValue<string>() is "File system" or "Registry");
            Check("batch captures only the two exact GOU rows under their separate family", exactGlobalBatchRows && advancedRouteExcludedGlobal,
                $"globalRows={batchGlobalRows.Count}; advancedRouteContainsGouRow={!advancedRouteExcludedGlobal}");
            JsonArray batchAutoEnrollmentRows = new(batchRows.OfType<JsonObject>()
                .Where(row => row["family"]?.GetValue<string>() == "public-key-auto-enrollment")
                .Select(row => (JsonNode?)row.DeepClone())
                .ToArray());
            JsonObject[] autoEnrollmentRows = batchAutoEnrollmentRows.OfType<JsonObject>().ToArray();
            JsonObject[] autoEnrollmentCapturedRows = autoEnrollmentRows
                .Where(row => row["status"]?.GetValue<string>() == "captured")
                .ToArray();
            JsonObject[] autoEnrollmentExcludedRows = autoEnrollmentRows
                .Where(row => row["status"]?.GetValue<string>() == "excluded")
                .ToArray();
            bool autoEnrollmentBatchScoped = autoEnrollmentRows.Length == 6
                && autoEnrollmentCapturedRows.Length == 1
                && autoEnrollmentCapturedRows[0]["rowCaption"]?.GetValue<string>() == AutoEnrollmentCaption
                && autoEnrollmentExcludedRows.Length == 5
                && autoEnrollmentExcludedRows.All(row =>
                    row["propertiesSheetObserved"]?.GetValue<bool>() == false
                    && row["selectionAttempted"]?.GetValue<bool>() == false
                    && row["propertiesObservation"] is null);
            Check("batch opens only auto-enrollment Properties and marks five visible siblings excluded without opening them",
                autoEnrollmentBatchScoped,
                $"rows={autoEnrollmentRows.Length}; captured={autoEnrollmentCapturedRows.Length}; excluded={autoEnrollmentExcludedRows.Length}");
            Check("batch uses only one Properties action and Cancel per captured sheet, with no edit/input action",
                batchPropertyInvokes == capturedBatchRows.Count && batchCancelInvokes == capturedBatchRows.Count
                    && form.PropertiesInvocations - batchPropertiesBefore == batchPropertyInvokes
                    && form.CancelInvocations - batchCancelsBefore == batchCancelInvokes
                    && propertiesBatch["safety"]?["securityStateChanged"]?.GetValue<bool>() == false
                    && propertiesBatch["safety"]?["keyboardOrMouseInputSent"]?.GetValue<bool>() == false
                    && propertiesBatch["safety"]?["otherButtonsOrMenusInvoked"]?.GetValue<bool>() == false
                    && propertiesBatch["safety"]?["editValuesRead"]?.GetValue<bool>() == false
                    && propertiesBatch["safety"]?["passwordValuesRead"]?.GetValue<bool>() == false
                    && !propertiesBatch.ToJsonString().Contains("EDIT_SECRET_SENTINEL_DO_NOT_CAPTURE", StringComparison.Ordinal)
                    && !propertiesBatch.ToJsonString().Contains("PASSWORD_SECRET_SENTINEL_DO_NOT_CAPTURE", StringComparison.Ordinal)
                    && !propertiesBatch.ToJsonString().Contains("LISTITEM_SECRET_SENTINEL_DO_NOT_CAPTURE", StringComparison.Ordinal),
                $"captured={capturedBatchRows.Count}; properties={batchPropertyInvokes}; cancel={batchCancelInvokes}");
            Directory.CreateDirectory(Path.GetDirectoryName(batchOutput)!);
            string batchTemp = batchOutput + ".tmp";
            File.WriteAllText(batchTemp, SecpolRedactor.RedactJson(propertiesBatch.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })) + Environment.NewLine);
            File.Move(batchTemp, batchOutput, overwrite: true);
            Console.WriteLine($"fixture-e2e: artifact {batchOutput}");

            bool passwordRowSelected = SelectFixturePolicyRow(target, "Password Policy", RowCaption);
            Check("selected-row observer setup uses exact synthetic tree and row identity after the batch", passwordRowSelected,
                "could not select the unique Password Policy row with UIA SelectionItemPattern");

            wrongFamily = SecpolProperties.CaptureFixture(target, "lockout", RowCaption);
            Check("wrong family is refused before Properties invocation",
                wrongFamily["result"]?.GetValue<string>() == "partial"
                    && wrongFamily["restoration"]?["restored"]?.GetValue<bool>() == true
                    && wrongFamily["safety"]?["propertiesMenuItemInvoked"]?.GetValue<bool>() == false
                    && HasFailure(wrongFamily, "family-scope"),
                "wrong family did not fail closed without changing selection or opening Properties");

            wrongRow = SecpolProperties.CaptureFixture(target, "password", "Unrequested row");
            Check("wrong exact row is refused before Properties invocation",
                wrongRow["result"]?.GetValue<string>() == "partial"
                    && wrongRow["restoration"]?["restored"]?.GetValue<bool>() == true
                    && wrongRow["safety"]?["propertiesMenuItemInvoked"]?.GetValue<bool>() == false
                    && HasFailure(wrongRow, "named-row-identity"),
                "wrong row did not fail closed without changing selection or opening Properties");

            int singlePropertiesBefore = form.PropertiesInvocations;
            int singleCancelsBefore = form.CancelInvocations;
            properties = SecpolProperties.CaptureFixture(target, "password", RowCaption);
            Check("exact selected password policy row Properties sheet is observed then Cancelled",
                properties["result"]?.GetValue<string>() == "captured"
                    && properties["restoration"]?["restored"]?.GetValue<bool>() == true
                    && properties["restoration"]?["propertyDialogClosedByCancel"]?.GetValue<bool>() == true,
                $"result={properties["result"]?.GetValue<string>()}; restoration={properties["restoration"]?["restored"]?.GetValue<bool>()}");

            string dialogJson = properties["propertiesDialog"]?.ToJsonString() ?? string.Empty;
            JsonArray selectedTabs = properties["propertiesDialog"]?["selectedTabs"] as JsonArray ?? new JsonArray();
            JsonArray controls = properties["propertiesDialog"]?["controls"] as JsonArray ?? new JsonArray();
            bool safeControlsCaptured = dialogJson.Contains("Current policy value: 14 characters", StringComparison.Ordinal)
                && selectedTabs.Any(tab => tab?.GetValue<string>() == "General")
                && controls.OfType<JsonObject>().Any(control => control["type"]?.GetValue<string>() == "ControlType.Edit"
                    && control["childrenOmitted"]?.GetValue<string>() == "dynamic-or-data-control-text-suppressed")
                && controls.OfType<JsonObject>().Any(control => control["isPassword"]?.GetValue<bool>() == true)
                && !dialogJson.Contains("EDIT_SECRET_SENTINEL_DO_NOT_CAPTURE", StringComparison.Ordinal)
                && !dialogJson.Contains("PASSWORD_SECRET_SENTINEL_DO_NOT_CAPTURE", StringComparison.Ordinal)
                && !dialogJson.Contains("LISTITEM_SECRET_SENTINEL_DO_NOT_CAPTURE", StringComparison.Ordinal)
                && !dialogJson.Contains("Unselected page sentinel", StringComparison.Ordinal);
            Check("dialog labels and selected tab are captured while dynamic values remain suppressed", safeControlsCaptured,
                "safe label/tab missing or a dynamic, password, list-item, or unselected-page sentinel appeared");

            Check("only one exact row Properties action and exact Cancel occurred",
                form.PropertiesInvocations == singlePropertiesBefore + 1 && form.LastInvokedRow == RowCaption && form.CancelInvocations == singleCancelsBefore + 1
                    && properties["safety"]?["propertiesMenuItemInvoked"]?.GetValue<bool>() == true
                    && properties["safety"]?["cancelButtonInvoked"]?.GetValue<bool>() == true
                    && properties["safety"]?["applyInvoked"]?.GetValue<bool>() == false
                    && properties["safety"]?["okInvoked"]?.GetValue<bool>() == false
                    && properties["safety"]?["securityStateChanged"]?.GetValue<bool>() == false,
                $"propertiesInvocations={form.PropertiesInvocations}, cancelInvocations={form.CancelInvocations}, row={form.LastInvokedRow}");

            bool globalFileSelected = SelectFixturePolicyRow(target, "Global Object Access Auditing", "File system");
            int globalFileInvocationsBefore = form.PropertiesInvocations;
            int globalFileCancelsBefore = form.CancelInvocations;
            globalFileProperties = SecpolProperties.CaptureFixture(target, "global-object-access", "File system");
            Check("exact File system GOU row opens only its Properties sheet, Cancels, and restores selection",
                globalFileSelected
                    && globalFileProperties["result"]?.GetValue<string>() == "captured"
                    && globalFileProperties["request"]?["family"]?.GetValue<string>() == "global-object-access"
                    && globalFileProperties["restoration"]?["restored"]?.GetValue<bool>() == true
                    && globalFileProperties["restoration"]?["propertyDialogClosedByCancel"]?.GetValue<bool>() == true
                    && form.PropertiesInvocations == globalFileInvocationsBefore + 1
                    && form.LastInvokedRow == "File system"
                    && form.CancelInvocations == globalFileCancelsBefore + 1,
                $"selected={globalFileSelected}; result={globalFileProperties["result"]?.GetValue<string>()}; restored={globalFileProperties["restoration"]?["restored"]?.GetValue<bool>()}");

            bool globalRegistrySelected = SelectFixturePolicyRow(target, "Global Object Access Auditing", "Registry");
            int globalRegistryInvocationsBefore = form.PropertiesInvocations;
            int globalRegistryCancelsBefore = form.CancelInvocations;
            globalRegistryProperties = SecpolProperties.CaptureFixture(target, "global-object-access", "Registry");
            Check("exact Registry GOU row is independently routed and restored",
                globalRegistrySelected
                    && globalRegistryProperties["result"]?.GetValue<string>() == "captured"
                    && globalRegistryProperties["request"]?["family"]?.GetValue<string>() == "global-object-access"
                    && globalRegistryProperties["restoration"]?["restored"]?.GetValue<bool>() == true
                    && form.PropertiesInvocations == globalRegistryInvocationsBefore + 1
                    && form.LastInvokedRow == "Registry"
                    && form.CancelInvocations == globalRegistryCancelsBefore + 1,
                $"selected={globalRegistrySelected}; result={globalRegistryProperties["result"]?.GetValue<string>()}; restored={globalRegistryProperties["restoration"]?["restored"]?.GetValue<bool>()}");

            bool wrongGouRowSelected = SelectFixturePolicyRow(target, "Global Object Access Auditing", "File system");
            int wrongGouRowInvocationsBefore = form.PropertiesInvocations;
            globalWrongRow = SecpolProperties.CaptureFixture(target, "global-object-access", "File server");
            Check("unrecognized row caption is refused before invoking Properties",
                wrongGouRowSelected
                    && globalWrongRow["result"]?.GetValue<string>() == "partial"
                    && globalWrongRow["safety"]?["propertiesMenuItemInvoked"]?.GetValue<bool>() == false
                    && HasFailure(globalWrongRow, "request-validation")
                    && form.PropertiesInvocations == wrongGouRowInvocationsBefore,
                $"selected={wrongGouRowSelected}; result={globalWrongRow["result"]?.GetValue<string>()}; invoked={globalWrongRow["safety"]?["propertiesMenuItemInvoked"]?.GetValue<bool>()}");

            bool wrongGouPathSelected = SelectFixturePolicyRow(target, "Password Policy", RowCaption);
            int wrongGouPathInvocationsBefore = form.PropertiesInvocations;
            globalWrongPath = SecpolProperties.CaptureFixture(target, "global-object-access", "File system");
            Check("valid GOU row is refused at the wrong tree path without opening Properties",
                wrongGouPathSelected
                    && globalWrongPath["result"]?.GetValue<string>() == "partial"
                    && globalWrongPath["restoration"]?["restored"]?.GetValue<bool>() == true
                    && globalWrongPath["safety"]?["propertiesMenuItemInvoked"]?.GetValue<bool>() == false
                    && HasFailure(globalWrongPath, "family-scope")
                    && form.PropertiesInvocations == wrongGouPathInvocationsBefore,
                $"selected={wrongGouPathSelected}; result={globalWrongPath["result"]?.GetValue<string>()}; invoked={globalWrongPath["safety"]?["propertiesMenuItemInvoked"]?.GetValue<bool>()}");

            bool autoEnrollmentSelected = SelectFixturePolicyRow(target, "Public Key Policies", AutoEnrollmentCaption);
            int autoEnrollmentInvocationsBefore = form.PropertiesInvocations;
            int autoEnrollmentCancelsBefore = form.CancelInvocations;
            autoEnrollmentProperties = SecpolProperties.CaptureFixture(target, "public-key-auto-enrollment", AutoEnrollmentCaption);
            Check("exact Public Key Auto-Enrollment row opens its Properties sheet, Cancels, and restores selection",
                autoEnrollmentSelected
                    && autoEnrollmentProperties["result"]?.GetValue<string>() == "captured"
                    && autoEnrollmentProperties["request"]?["family"]?.GetValue<string>() == "public-key-auto-enrollment"
                    && autoEnrollmentProperties["restoration"]?["restored"]?.GetValue<bool>() == true
                    && autoEnrollmentProperties["restoration"]?["propertyDialogClosedByCancel"]?.GetValue<bool>() == true
                    && form.PropertiesInvocations == autoEnrollmentInvocationsBefore + 1
                    && form.LastInvokedRow == AutoEnrollmentCaption
                    && form.CancelInvocations == autoEnrollmentCancelsBefore + 1,
                $"selected={autoEnrollmentSelected}; result={autoEnrollmentProperties["result"]?.GetValue<string>()}; restored={autoEnrollmentProperties["restoration"]?["restored"]?.GetValue<bool>()}");

            bool wrongAutoEnrollmentCaseSelected = SelectFixturePolicyRow(target, "Public Key Policies", AutoEnrollmentCaption);
            int wrongAutoEnrollmentCaseInvocationsBefore = form.PropertiesInvocations;
            autoEnrollmentWrongCase = SecpolProperties.CaptureFixture(target, "public-key-auto-enrollment", "certificate Services Client - Auto-Enrollment");
            Check("case-mismatched Auto-Enrollment caption is rejected before Properties invocation",
                wrongAutoEnrollmentCaseSelected
                    && autoEnrollmentWrongCase["result"]?.GetValue<string>() == "partial"
                    && autoEnrollmentWrongCase["safety"]?["propertiesMenuItemInvoked"]?.GetValue<bool>() == false
                    && HasFailure(autoEnrollmentWrongCase, "request-validation")
                    && form.PropertiesInvocations == wrongAutoEnrollmentCaseInvocationsBefore,
                $"selected={wrongAutoEnrollmentCaseSelected}; result={autoEnrollmentWrongCase["result"]?.GetValue<string>()}; invoked={autoEnrollmentWrongCase["safety"]?["propertiesMenuItemInvoked"]?.GetValue<bool>()}");

            bool wrongAutoEnrollmentPathSelected = SelectFixturePolicyRow(target, "Global Object Access Auditing", "Registry");
            int wrongAutoEnrollmentPathInvocationsBefore = form.PropertiesInvocations;
            autoEnrollmentWrongPath = SecpolProperties.CaptureFixture(target, "public-key-auto-enrollment", AutoEnrollmentCaption);
            Check("Auto-Enrollment row is rejected at a different tree path without Properties invocation",
                wrongAutoEnrollmentPathSelected
                    && autoEnrollmentWrongPath["result"]?.GetValue<string>() == "partial"
                    && autoEnrollmentWrongPath["restoration"]?["restored"]?.GetValue<bool>() == true
                    && autoEnrollmentWrongPath["safety"]?["propertiesMenuItemInvoked"]?.GetValue<bool>() == false
                    && HasFailure(autoEnrollmentWrongPath, "family-scope")
                    && form.PropertiesInvocations == wrongAutoEnrollmentPathInvocationsBefore,
                $"selected={wrongAutoEnrollmentPathSelected}; result={autoEnrollmentWrongPath["result"]?.GetValue<string>()}; invoked={autoEnrollmentWrongPath["safety"]?["propertiesMenuItemInvoked"]?.GetValue<bool>()}");

            bool closePosted = Win32.PostMessageW(handles.Window, WmClose, IntPtr.Zero, IntPtr.Zero);
            windowClosed = closePosted && exited.Wait(TimeSpan.FromSeconds(5));
            Check("fixture frame closes after property dialog Cancel and verification", windowClosed,
                closePosted ? "fixture UI thread did not exit after WM_CLOSE" : "WM_CLOSE could not be posted to the fixture window");
            bool foregroundRestored = RestoreForeground(originalForeground);
            Check("fixture restored the original desktop foreground window", foregroundRestored,
                $"original=0x{originalForeground.ToInt64():X}; current=0x{DriverNative.GetForegroundWindow().ToInt64():X}");

            JsonObject report = new()
            {
                ["schemaVersion"] = 1,
                ["tool"] = "secpol-properties-fixture-e2e",
                ["fixture"] = FixtureName,
                ["fixtureIntegrity"] = "standard; fixture runner refuses elevated execution",
                ["passed"] = allPass,
                ["checks"] = checks,
                ["refusedWrongFamily"] = wrongFamily,
                ["refusedWrongRow"] = wrongRow,
                ["propertiesObservation"] = properties,
                ["globalObjectAccessFileSystemObservation"] = globalFileProperties,
                ["globalObjectAccessRegistryObservation"] = globalRegistryProperties,
                ["globalObjectAccessWrongPathRefusal"] = globalWrongPath,
                ["globalObjectAccessWrongRowRefusal"] = globalWrongRow,
                ["publicKeyAutoEnrollmentObservation"] = autoEnrollmentProperties,
                ["publicKeyAutoEnrollmentWrongPathRefusal"] = autoEnrollmentWrongPath,
                ["publicKeyAutoEnrollmentWrongCaseRefusal"] = autoEnrollmentWrongCase,
                ["propertiesBatchObservation"] = propertiesBatch?.DeepClone(),
                ["initialSelectionDiagnostics"] = initialSelectionDiagnostics,
                ["liveMmcInspected"] = false,
                ["secpolMscOpened"] = false,
                ["localSecurityPolicyChanged"] = false,
                ["fixtureWindowClosed"] = windowClosed,
            };
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            string temp = output + ".tmp";
            File.WriteAllText(temp, SecpolRedactor.RedactJson(report.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })) + Environment.NewLine);
            File.Move(temp, output, overwrite: true);
            Console.WriteLine($"fixture-e2e: artifact {output}");
            return allPass ? 0 : 1;
        }
        finally
        {
            if (!windowClosed && handles is { } existingHandles && existingHandles.Window != IntPtr.Zero)
                Win32.PostMessageW(existingHandles.Window, WmClose, IntPtr.Zero, IntPtr.Zero);
            else if (!windowClosed && form is not null)
            {
                try { form.BeginInvoke(new Action(form.Close)); }
                catch (InvalidOperationException) { }
            }
            exited.Wait(TimeSpan.FromSeconds(5));
            if (originalForeground != IntPtr.Zero && Win32Ext.IsWindow(originalForeground)) RestoreForeground(originalForeground);
        }
    }

    private static bool HasFailure(JsonObject result, string stage) =>
        result["failures"] is JsonArray failures
        && failures.OfType<JsonObject>().Any(failure => failure["stage"]?.GetValue<string>() == stage);

    private static bool SelectFixturePolicyRow(SecpolProperties.Target target, string treeCaption, string rowCaption)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        string[] pathNames = treeCaption switch
        {
            "Password Policy" => ["Security Settings", "Account Policies", treeCaption],
            "Global Object Access Auditing" => ["Security Settings", "Advanced Audit Policy Configuration", "System Audit Policies - Local Group Policy Object", treeCaption],
            "Public Key Policies" => ["Security Settings", treeCaption],
            _ => ["Security Settings", "Local Policies", treeCaption],
        };
        var pathParts = new List<SecpolInventory.PathPart>();
        AutomationElement parent = target.Tree;
        for (int depth = 0; depth < pathNames.Length; depth++)
        {
            if (depth > 0 && parent.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object? expansionObject))
            {
                var expansion = (ExpandCollapsePattern)expansionObject;
                if (expansion.Current.ExpandCollapseState == ExpandCollapseState.Collapsed) expansion.Expand();
            }
            List<AutomationElement> children = ProbeUia.OfType(parent, ControlType.TreeItem, TreeScope.Children);
            List<int> matches = children.Select((child, index) => (child, index))
                .Where(entry => string.Equals(ProbeUia.Clean(ProbeUia.NameOf(entry.child)), pathNames[depth], StringComparison.OrdinalIgnoreCase))
                .Select(entry => entry.index)
                .ToList();
            if (matches.Count != 1) return false;
            int index = matches[0];
            pathParts.Add(new SecpolInventory.PathPart(ProbeUia.Clean(ProbeUia.NameOf(children[index])), index));
            parent = children[index];
        }
        AutomationElement treeTarget = SecpolInventory.ReacquireNodeByPath(target.Tree, pathParts, deadline);
        if (!treeTarget.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? treeSelection)) return false;
        ((SelectionItemPattern)treeSelection).Select();
        List<AutomationElement> selected = SecpolInventory.ReadSelectedItems(target.Tree, deadline);
        if (selected.Count != 1 || !selected[0].Equals(treeTarget)) return false;
        List<SecpolInventory.PathPart> path = SecpolInventory.ReadPathParts(target.Tree, selected[0], deadline);
        JsonObject settled = SecpolInventory.ObserveSettledViewForProperties(
            target.Process, target.Window, target.ViewRoot, target.Tree, path, path, deadline);
        if (settled["settled"]?.GetValue<bool>() != true || settled["truncated"]?.GetValue<bool>() == true) return false;

        var (lists, truncated) = SecpolInventory.FindControls(target.ViewRoot,
            [ControlType.List, ControlType.DataGrid, ControlType.Table], skipTreeContents: true, deadline);
        List<AutomationElement> visible = lists.Where(list => !list.Current.IsOffscreen).ToList();
        if (truncated || visible.Count != 1) return false;
        SecpolInventory.PaneItems items = SecpolInventory.FindPaneItems(visible[0], deadline, 32, 32);
        if (items.Truncated || items.RowCount != items.RowElements.Count) return false;
        List<AutomationElement> rows = items.RowElements
            .Where(row => string.Equals(ProbeUia.Clean(ProbeUia.NameOf(row)), rowCaption, StringComparison.Ordinal))
            .ToList();
        if (rows.Count != 1 || !rows[0].TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? rowSelection))
            return false;
        ((SelectionItemPattern)rowSelection).Select();
        return ((SelectionItemPattern)rowSelection).Current.IsSelected
            && DriverNative.GetForegroundWindow() == target.Window.Hwnd;
    }

    private static WinInfo ReadWindow(IntPtr hwnd)
    {
        Win32.GetWindowRect(hwnd, out NativeRect bounds);
        return new WinInfo(hwnd, ProbeWindows.ClassOf(hwnd), ProbeWindows.TitleOf(hwnd), Win32.IsWindowVisible(hwnd), IntPtr.Zero, bounds);
    }

    private static JsonObject ReadSelectionDiagnostics(AutomationElement tree, string targetName)
    {
        List<AutomationElement> nodes = ProbeUia.OfType(tree, ControlType.TreeItem, TreeScope.Descendants);
        List<AutomationElement> named = nodes.Where(node => string.Equals(ProbeUia.Clean(ProbeUia.NameOf(node)), targetName, StringComparison.Ordinal)).ToList();
        JsonArray selectedItems = [];
        bool? targetIsSelected = null;
        if (named.Count == 1 && named[0].TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? itemPattern))
            targetIsSelected = ((SelectionItemPattern)itemPattern).Current.IsSelected;
        if (tree.TryGetCurrentPattern(SelectionPattern.Pattern, out object? selectionPattern))
        {
            foreach (AutomationElement selected in ((SelectionPattern)selectionPattern).Current.GetSelection())
                selectedItems.Add(new JsonObject
                {
                    ["type"] = selected.Current.ControlType.ProgrammaticName,
                    ["name"] = ProbeUia.NameOf(selected),
                });
        }
        List<AutomationElement> selectedByOracle = SecpolInventory.ReadSelectedItems(tree, DateTime.UtcNow.AddSeconds(5));
        return new JsonObject
        {
            ["treeItemCount"] = nodes.Count,
            ["namedTargetCount"] = named.Count,
            ["targetIsSelected"] = targetIsSelected,
            ["selectionPatternItems"] = selectedItems,
            ["oracleSelectedItemCount"] = selectedByOracle.Count,
            ["winFormsSelectedNodeText"] = named.Count == 1 ? ProbeUia.NameOf(named[0]) : null,
        };
    }

    private static bool RestoreForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32Ext.IsWindow(hwnd)) return false;
        uint currentThread = GetCurrentThreadId();
        uint targetThread = Win32.GetWindowThreadProcessId(hwnd, out _);
        bool attached = targetThread != 0 && AttachThreadInput(currentThread, targetThread, true);
        try
        {
            SetForegroundWindow(hwnd);
            return DriverNative.GetForegroundWindow() == hwnd;
        }
        finally
        {
            if (attached) AttachThreadInput(currentThread, targetThread, false);
        }
    }
}

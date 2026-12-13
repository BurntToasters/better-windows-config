using System.Text.Json.Nodes;
using System.Windows.Automation;
using System.Windows.Forms;
using Bwc.Oracle.Capture.Gpedit.Probe;
using Bwc.Oracle.Capture.Gpedit.Session;
using static Bwc.Oracle.Capture.Secpol.SecpolInventory;
using Rect = System.Windows.Rect;

namespace Bwc.Oracle.Capture.Secpol;

// Offline E2E fixture only: it creates a standard-integrity WinForms window with a native TreeView, three-column ListView,
// unsupported-cell ListBox, delayed value-only repaint, and a deeply nested custom content leaf.
// The inventory under test receives explicit fixture handles and never enumerates or controls secpol.msc.
internal static class SecpolInventoryFixture
{
    private const string FixtureName = "winforms-mixed-deep-grid-cell-refresh-v3";
    private const int FixtureRowCount = 6;
    private const int StartupTimeoutSeconds = 10;

    // The last row's description exceeds the 400-character ProbeUia.Trim bound and must come back whole.
    private static string ExpectedDescription(int number) => number == FixtureRowCount
        ? $"Synthetic detail {number:D3} " + string.Concat(Enumerable.Range(0, 100).Select(part => $"segment{part:D3};"))
        : $"Synthetic detail {number:D3}";

    private sealed record FixtureHandles(IntPtr Window, IntPtr View, IntPtr Tree, IntPtr List);

    private sealed class FixtureForm : Form
    {
        private readonly Panel view;
        private readonly ToolStrip frameToolbar;
        private readonly ToolStripButton rootEnabledButton;
        private readonly ToolStripButton rootCheckedButton;
        private readonly SecpolCommandStateFixture frameMenu = new();
        private readonly SplitContainer split;
        private readonly TreeView tree;
        private readonly ListView list;
        private readonly ListBox unsupportedList;
        private readonly Label selectedPathLabel;
        private readonly Label statusLabel;
        private readonly System.Windows.Forms.Timer refreshTimer;
        private TreeNode? pendingRefreshNode;
        private bool lazyChildrenRealized;

        internal FixtureForm()
        {
            Text = "BWC Secpol Inventory Fixture";
            StartPosition = FormStartPosition.Manual;
            Location = new System.Drawing.Point(24, 24);
            Size = new System.Drawing.Size(1050, 800);
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            ShowInTaskbar = false;

            view = new Panel { Dock = DockStyle.Fill, Name = "FixtureEmbeddedView" };
            frameToolbar = new ToolStrip
            {
                Dock = DockStyle.Top,
                Name = "FixtureFrameToolbar",
                AccessibleName = "Fixture frame commands",
                GripStyle = ToolStripGripStyle.Hidden,
            };
            rootEnabledButton = new ToolStripButton("Root action")
            {
                Name = "FixtureRootEnabledCommand",
                AccessibleName = "Root action",
                DisplayStyle = ToolStripItemDisplayStyle.Text,
            };
            rootCheckedButton = new ToolStripButton("Root checked")
            {
                Name = "FixtureRootCheckedCommand",
                AccessibleName = "Root checked",
                CheckOnClick = true,
                DisplayStyle = ToolStripItemDisplayStyle.Text,
            };
            frameToolbar.Items.Add(rootEnabledButton);
            frameToolbar.Items.Add(rootCheckedButton);
            split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterDistance = 340,
                FixedPanel = FixedPanel.Panel1,
            };
            tree = new TreeView
            {
                Dock = DockStyle.Fill,
                HideSelection = false,
                ShowLines = true,
                ShowRootLines = true,
                Name = "FixtureScopeTree",
            };
            list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                HideSelection = false,
                Name = "FixtureResults",
            };
            list.Columns.Add("Name", 230);
            list.Columns.Add("Description", 360);
            list.Columns.Add("Configured Value", 260);

            unsupportedList = new ListBox
            {
                Dock = DockStyle.Fill,
                Name = "FixtureUnsupportedList",
            };
            unsupportedList.Items.AddRange(["Legacy row A", "Legacy row B"]);

            selectedPathLabel = new Label
            {
                AutoSize = true,
                Location = new System.Drawing.Point(8, 8),
                Name = "FixtureSelectedPath",
                Text = "Selected path: Security Settings",
            };
            statusLabel = new Label
            {
                AutoSize = true,
                Location = new System.Drawing.Point(8, 32),
                Name = "FixtureViewStatus",
                Text = "Synthetic policy detail",
            };
            var customPane = new Panel
            {
                Dock = DockStyle.Fill,
                Name = "FixtureCustomPolicyPane",
            };
            customPane.Controls.Add(selectedPathLabel);
            customPane.Controls.Add(statusLabel);
            var deepHost = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 18,
                Name = "FixtureDeepHost",
            };
            Control deepCurrent = deepHost;
            for (int depth = 1; depth <= 13; depth++)
            {
                var nestedPane = new Panel
                {
                    Dock = DockStyle.Fill,
                    Name = $"FixtureNestedPane{depth:D2}",
                };
                deepCurrent.Controls.Add(nestedPane);
                deepCurrent = nestedPane;
            }
            deepCurrent.Controls.Add(new Label
            {
                Dock = DockStyle.Fill,
                Name = "FixtureDeepViewValue",
                Text = "Deep synthetic view detail",
            });
            customPane.Controls.Add(deepHost);
            var resultLayout = new TableLayoutPanel
            {
                ColumnCount = 1,
                Dock = DockStyle.Fill,
                Name = "FixtureMixedResultView",
                RowCount = 3,
            };
            resultLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            resultLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
            resultLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            resultLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            resultLayout.Controls.Add(customPane, 0, 0);
            resultLayout.Controls.Add(unsupportedList, 0, 1);
            resultLayout.Controls.Add(list, 0, 2);

            refreshTimer = new System.Windows.Forms.Timer { Interval = 600 };
            refreshTimer.Tick += (_, _) =>
            {
                refreshTimer.Stop();
                if (pendingRefreshNode is not null) RefreshRows(pendingRefreshNode);
            };
            FormClosed += (_, _) =>
            {
                refreshTimer.Stop();
                refreshTimer.Dispose();
                frameMenu.Dispose();
            };

            var root = new TreeNode("Security Settings") { Name = "fixture-root" };
            var lazy = new TreeNode("Lazy Branch") { Name = "fixture-lazy", Tag = "lazy-branch" };
            lazy.Nodes.Add(new TreeNode("placeholder") { Name = "fixture-placeholder", Tag = "placeholder" });
            root.Nodes.Add(lazy);
            root.Nodes.Add(new TreeNode("Stable Leaf") { Name = "fixture-stable-leaf" });
            tree.Nodes.Add(root);
            root.Expand();
            tree.SelectedNode = root;

            tree.BeforeExpand += (_, eventArgs) =>
            {
                TreeNode? expandedNode = eventArgs.Node;
                if (expandedNode is null || expandedNode.Tag as string != "lazy-branch" || lazyChildrenRealized) return;
                expandedNode.Nodes.Clear();
                expandedNode.Nodes.Add(new TreeNode("Lazy Leaf A") { Name = "fixture-lazy-leaf-a" });
                expandedNode.Nodes.Add(new TreeNode("Lazy Leaf B") { Name = "fixture-lazy-leaf-b" });
                lazyChildrenRealized = true;
            };
            tree.AfterSelect += (_, eventArgs) =>
            {
                if (eventArgs.Node is null) return;
                pendingRefreshNode = eventArgs.Node;
                selectedPathLabel.Text = $"Selected path: {eventArgs.Node.FullPath}";
                statusLabel.Text = $"Synthetic view for {eventArgs.Node.Text}";
                SetFrameCommandStates(eventArgs.Node.Parent is null);
                refreshTimer.Stop();
                refreshTimer.Start();
            };
            RefreshRows(root);
            SetFrameCommandStates(rootSelected: true);

            split.Panel1.Controls.Add(tree);
            split.Panel2.Controls.Add(resultLayout);
            view.Controls.Add(split);
            Controls.Add(view);
            Controls.Add(frameToolbar);
        }

        internal FixtureHandles ReadHandles() => new(Handle, view.Handle, tree.Handle, list.Handle);

        internal void SelectStableLeafForMismatch()
        {
            if (InvokeRequired)
            {
                Invoke(new Action(SelectStableLeafForMismatch));
                return;
            }

            TreeNode? stableLeaf = tree.Nodes[0].Nodes.Cast<TreeNode>().FirstOrDefault(node => node.Name == "fixture-stable-leaf");
            if (stableLeaf is null) throw new InvalidOperationException("the stable fixture leaf was not created");
            tree.SelectedNode = stableLeaf;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            frameMenu.Attach(Handle);
            SetFrameCommandStates(tree.SelectedNode?.Parent is null);
        }

        private void SetFrameCommandStates(bool rootSelected)
        {
            rootEnabledButton.Enabled = rootSelected;
            rootCheckedButton.Checked = rootSelected;
            frameMenu.SetRootSelected(rootSelected);
        }

        internal void ActivateTreeForUia()
        {
            Activate();
            tree.Focus();
        }

        private void RefreshRows(TreeNode selected)
        {
            selectedPathLabel.Text = $"Selected path: {selected.FullPath}";
            statusLabel.Text = $"Synthetic view for {selected.Text}";
            list.Visible = selected.Name != "fixture-stable-leaf";
            unsupportedList.Visible = selected.Name != "fixture-stable-leaf";
            if (!list.Visible) return;

            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                for (int index = 1; index <= FixtureRowCount; index++)
                {
                    var row = new ListViewItem($"Fixture row {index:D3}");
                    row.SubItems.Add(ExpectedDescription(index));
                    row.SubItems.Add($"{selected.Text} configured value {index:D3}");
                    list.Items.Add(row);
                }
            }
            finally
            {
                list.EndUpdate();
            }
        }
    }

    internal static int Run(RepoPaths repo)
    {
        if (SessionGuards.IsElevated())
            throw new InvalidOperationException("fixture-e2e must run from a standard-integrity shell so its Win32 window remains normal-integrity");

        using var ready = new ManualResetEventSlim();
        using var exited = new ManualResetEventSlim();
        FixtureForm? form = null;
        FixtureHandles? handles = null;
        Exception? uiThreadFailure = null;
        bool windowClosed = false;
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
                    fixtureForm.ActivateTreeForUia();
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
            Name = "Bwc Secpol fixture UI",
        };
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();

        JsonObject? inventory = null;
        var checks = new JsonArray();
        bool allPass = true;
        void Check(string name, bool pass, string detail)
        {
            checks.Add(new JsonObject { ["check"] = name, ["pass"] = pass, ["detail"] = detail });
            allPass &= pass;
            Console.WriteLine($"fixture-e2e: {(pass ? "PASS" : "FAIL")} {name}{(pass ? string.Empty : " - " + detail)}");
        }

        string output = Path.Combine(repo.Root, "artifacts", "oracle", "secpol", "fixture-e2e", "secpol-inventory-fixture.json");
        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(StartupTimeoutSeconds)))
                throw new TimeoutException($"fixture window did not become ready within {StartupTimeoutSeconds} seconds");
            if (uiThreadFailure is not null) throw new InvalidOperationException("fixture UI thread failed to start", uiThreadFailure);
            if (handles is null) throw new InvalidOperationException("fixture did not publish its Win32 handles");

            AutomationElement viewElement = AutomationElement.FromHandle(handles.View);
            AutomationElement treeElement = AutomationElement.FromHandle(handles.Tree);
            Win32.GetWindowRect(handles.Window, out NativeRect bounds);
            var fixtureWindow = new WinInfo(
                handles.Window,
                ProbeWindows.ClassOf(handles.Window),
                ProbeWindows.TitleOf(handles.Window),
                Win32.IsWindowVisible(handles.Window),
                IntPtr.Zero,
                bounds);

            AutomationElement fixtureListElement = AutomationElement.FromHandle(handles.List);
            NativeListViewObservation mismatchSimulation = SecpolNativeListView.Observe(
                fixtureListElement,
                uiAutomationRowCount: 0,
                expectedProcessId: Environment.ProcessId,
                verifiedMainWindow: handles.Window);
            bool mismatchIncomplete = mismatchSimulation.CountVerified
                && mismatchSimulation.CountMismatch == true
                && mismatchSimulation.NativeRowCount == FixtureRowCount
                && SecpolNativeListView.RequiresIncompleteObservation(mismatchSimulation, uiAutomationTruncated: false)
                && SecpolNativeListView.Completeness(mismatchSimulation, uiAutomationTruncated: false)
                    == "incomplete-ui-automation-native-row-count-mismatch"
                && mismatchSimulation.Evidence["namesSynthesized"]?.GetValue<bool>() == false;
            JsonObject nativeListMismatchFixture = new()
            {
                ["syntheticUiAutomationRowCountOverride"] = 0,
                ["actualFixtureListViewItemCount"] = FixtureRowCount,
                ["observation"] = mismatchSimulation.Evidence.DeepClone(),
                ["completeness"] = SecpolNativeListView.Completeness(mismatchSimulation, uiAutomationTruncated: false),
                ["namesSynthesized"] = false,
                ["fixtureOnlyNotClassicEvidence"] = true,
            };
            Check("native ListView count mismatch is retained as incomplete without synthesizing rows", mismatchIncomplete,
                $"native={mismatchSimulation.NativeRowCount?.ToString() ?? "unknown"}; UIA override={mismatchSimulation.UiAutomationRowCount}; status={mismatchSimulation.Evidence["status"]?.GetValue<string>() ?? "missing"}");

            inventory = SecpolInventory.ExecuteFixtureE2e(viewElement, treeElement, fixtureWindow, FixtureName);
            inventory["nativeListMismatchFixture"] = nativeListMismatchFixture;
            Check("fixture is marked synthetic and no secpol.msc is queried", inventory["fixture"]?.GetValue<string>() == FixtureName,
                "inventory output is not tagged with the expected synthetic fixture name");

            JsonArray nodes = inventory["nodes"] as JsonArray ?? new JsonArray();
            JsonObject? branch = nodes.OfType<JsonObject>().FirstOrDefault(node => node["pathLabel"]?.GetValue<string>() == "Security Settings > Lazy Branch");
            Check("lazy collapsed branch expands and realizes its two children",
                branch?["initialExpansionState"]?.GetValue<string>() == "Collapsed"
                    && branch?["expansionObservation"]?["actualState"]?.GetValue<string>() == "Expanded"
                    && branch?["childrenCount"]?.GetValue<int>() == 2
                    && nodes.OfType<JsonObject>().Any(node => node["pathLabel"]?.GetValue<string>() == "Security Settings > Lazy Branch > Lazy Leaf A")
                    && nodes.OfType<JsonObject>().Any(node => node["pathLabel"]?.GetValue<string>() == "Security Settings > Lazy Branch > Lazy Leaf B"),
                "the lazy children did not appear at their stable full paths");

            JsonObject? rootNode = nodes.OfType<JsonObject>().FirstOrDefault(node => node["pathLabel"]?.GetValue<string>() == "Security Settings");
            JsonArray rootLists = rootNode?["resultLists"]?["lists"]?.AsArray() ?? new JsonArray();
            JsonObject? firstList = rootLists.OfType<JsonObject>().FirstOrDefault(entry => entry["control"]?["automationId"]?.GetValue<string>() == "FixtureResults");
            JsonObject? unsupportedList = rootLists.OfType<JsonObject>().FirstOrDefault(entry => entry["control"]?["automationId"]?.GetValue<string>() == "FixtureUnsupportedList");
            JsonArray headerNames = firstList?["headers"]?.AsArray() ?? new JsonArray();
            JsonArray rowNames = firstList?["rows"]?.AsArray() ?? new JsonArray();
            bool headersCaptured = firstList?["headerCount"]?.GetValue<int>() == 3
                && headerNames.Any(header => header?["name"]?.GetValue<string>() == "Name")
                && headerNames.Any(header => header?["name"]?.GetValue<string>() == "Description")
                && headerNames.Any(header => header?["name"]?.GetValue<string>() == "Configured Value");
            Check("cached direct header capture reads all fixture columns", headersCaptured,
                $"observed {firstList?["headerCount"]?.GetValue<int>() ?? 0} header controls");
            bool rowsCaptured = firstList?["rowCount"]?.GetValue<int>() == FixtureRowCount
                && rowNames.Count == FixtureRowCount
                && rowNames[0]?["name"]?.GetValue<string>() == "Fixture row 001"
                && rowNames[rowNames.Count - 1]?["name"]?.GetValue<string>() == $"Fixture row {FixtureRowCount:D3}"
                && firstList?["truncated"]?.GetValue<bool>() == false;
            Check("row extraction captures every bounded row with values", rowsCaptured,
                $"observed {firstList?["rowCount"]?.GetValue<int>() ?? 0} rows; fixture contains {FixtureRowCount}");

            JsonArray firstRowValues = firstList?["rows"]?[0]?["values"]?.AsArray() ?? new JsonArray();
            bool allCellValuesCaptured = firstRowValues.Count == 3
                && firstRowValues[0]?["columnName"]?.GetValue<string>() == "Name"
                && firstRowValues[0]?["value"]?.GetValue<string>() == "Fixture row 001"
                && firstRowValues[1]?["columnName"]?.GetValue<string>() == "Description"
                && firstRowValues[1]?["value"]?.GetValue<string>() == "Synthetic detail 001"
                && firstRowValues[2]?["columnName"]?.GetValue<string>() == "Configured Value"
                && firstRowValues[2]?["value"]?.GetValue<string>() == "Security Settings configured value 001"
                && firstRowValues.All(value => value?["status"]?.GetValue<string>() == "captured");
            Check("each row maps all three column values to its demonstrated headers", allCellValuesCaptured,
                $"observed {firstRowValues.Count} mapped cell values; expected 3");

            JsonArray allRows = firstList?["rows"]?.AsArray() ?? new JsonArray();
            bool everyRowReadFromDirectChildren = allRows.Count == FixtureRowCount;
            for (int rowOrdinal = 0; everyRowReadFromDirectChildren && rowOrdinal < allRows.Count; rowOrdinal++)
            {
                JsonArray rowValues = allRows[rowOrdinal]?["values"]?.AsArray() ?? new JsonArray();
                int number = rowOrdinal + 1;
                everyRowReadFromDirectChildren = rowValues.Count == 3
                    && rowValues[0]?["value"]?.GetValue<string>() == $"Fixture row {number:D3}"
                    && rowValues[1]?["value"]?.GetValue<string>() == ExpectedDescription(number)
                    && rowValues[2]?["value"]?.GetValue<string>() == $"Security Settings configured value {number:D3}"
                    && rowValues.All(value => value?["status"]?.GetValue<string>() == "captured"
                        && !string.IsNullOrWhiteSpace(value["source"]?.GetValue<string>())
                        && value["mappingEvidence"]?.GetValue<string>()?.StartsWith("direct row child", StringComparison.Ordinal) == true);
            }
            string captureMode = firstList?["cellValueCaptureMode"]?.GetValue<string>() ?? string.Empty;
            Check("every row's three cells are read from its direct children and the mode states GetItem is never called",
                everyRowReadFromDirectChildren
                    && captureMode.Contains("GridPattern.GetItem is never called", StringComparison.Ordinal)
                    && captureMode.Contains("one cached child query per row", StringComparison.Ordinal),
                $"rows={allRows.Count}; mode={captureMode}");

            string? longValue = allRows.Count == FixtureRowCount
                ? allRows[FixtureRowCount - 1]?["values"]?[1]?["value"]?.GetValue<string>()
                : null;
            JsonNode? longCell = allRows.Count == FixtureRowCount ? allRows[FixtureRowCount - 1]?["values"]?[1] : null;
            bool boundWhole = ClipCellText(new string('x', 4096), out bool atBound).Length == 4096 && !atBound;
            bool overBoundFlagged = ClipCellText(new string('x', 4097), out bool overBound).Length == 4096 && overBound;
            Check("a cell longer than 400 characters comes back whole and only the 4096 character bound is flagged",
                longValue is { Length: > 400 } && longValue == ExpectedDescription(FixtureRowCount)
                    && longCell?["status"]?.GetValue<string>() == "captured"
                    && longCell["valueTruncated"]?.GetValue<bool>() == false
                    && boundWhole && overBoundFlagged,
                $"length={longValue?.Length ?? 0}; expected={ExpectedDescription(FixtureRowCount).Length}; bound whole={boundWhole}; over-bound flagged={overBoundFlagged}");

            (bool positionalPass, string positionalDetail) = CheckPositionalMappingDecisions();
            Check("positional column mapping refuses count, label, bounds, order, and offscreen states it cannot prove",
                positionalPass, positionalDetail);

            JsonArray rootVisibleControls = rootNode?["resultLists"]?["visibleControls"]?.AsArray() ?? new JsonArray();
            bool mixedViewCaptured = rootVisibleControls.Any(control => control?["name"]?.GetValue<string>() == "Selected path: Security Settings")
                && rootVisibleControls.Any(control => control?["type"]?.GetValue<string>() is "List" or "Table" or "DataGrid")
                && firstList?["headers"] is JsonArray;
            Check("mixed view reports meaningful non-list content alongside its visible list", mixedViewCaptured,
                "the visible selected-path text and list control were not both represented");

            JsonArray branchLists = branch?["resultLists"]?["lists"]?.AsArray() ?? new JsonArray();
            JsonObject? branchList = branchLists.OfType<JsonObject>().FirstOrDefault(entry => entry["control"]?["automationId"]?.GetValue<string>() == "FixtureResults");
            string? branchFirstRow = branchList?["rows"]?[0]?["name"]?.GetValue<string>();
            JsonArray branchValues = branchList?["rows"]?[0]?["values"]?.AsArray() ?? new JsonArray();
            bool branchSettled = branch?["resultLists"]?["contentSettlement"]?["status"]?.GetValue<string>() == "settled"
                && branch?["resultLists"]?["contentSettlement"]?["changedDuringObservation"]?.GetValue<bool>() == true
                && branch?["resultLists"]?["contentSettlement"]?["cellValuesChangedDuringObservation"]?.GetValue<bool>() == true
                && branch?["resultLists"]?["contentSettlement"]?["cellValueChangeResetSettling"]?.GetValue<bool>() == true
                && branchFirstRow == "Fixture row 001"
                && branchValues.Any(value => value?["columnName"]?.GetValue<string>() == "Configured Value"
                    && value?["value"]?.GetValue<string>() == "Lazy Branch configured value 001"
                    && value?["status"]?.GetValue<string>() == "captured");
            Check("delayed list repaint is observed and settled before node attribution", branchSettled,
                $"settlement={branch?["resultLists"]?["contentSettlement"]?["status"]?.GetValue<string>() ?? "missing"}; cell-value change={branch?["resultLists"]?["contentSettlement"]?["cellValuesChangedDuringObservation"]?.GetValue<bool>()}; reset settling={branch?["resultLists"]?["contentSettlement"]?["cellValueChangeResetSettling"]?.GetValue<bool>()}; first row={branchFirstRow ?? "missing"}; cell values={branchValues.Count}");

            JsonArray unsupportedRows = unsupportedList?["rows"]?.AsArray() ?? new JsonArray();
            JsonArray unsupportedValues = unsupportedRows.Count > 0 ? unsupportedRows[0]?["values"]?.AsArray() ?? new JsonArray() : new JsonArray();
            bool unsupportedValuesExplicit = unsupportedRows.Count == 2
                && unsupportedValues.Count == 1
                && unsupportedValues[0]?["status"]?.GetValue<string>() == "unknown"
                && unsupportedValues[0]?["value"] is null
                && !string.IsNullOrWhiteSpace(unsupportedValues[0]?["reason"]?.GetValue<string>());
            Check("list without cell support records an explicit unknown value", unsupportedValuesExplicit,
                "unsupported list cells were omitted or inferred without a mapping reason");

            bool deepContentCaptured = rootVisibleControls.Any(control => control?["name"]?.GetValue<string>() == "Deep synthetic view detail"
                    && control?["depth"]?.GetValue<int>() is int depth && depth > 10)
                && rootNode?["resultLists"]?["visibleViewTruncated"]?.GetValue<bool>() == false;
            Check("nested visible leaf beyond the prior depth bound is captured", deepContentCaptured,
                "the nested content leaf was omitted or the view depth bound was reached");

            JsonObject? stableLeaf = nodes.OfType<JsonObject>().FirstOrDefault(node => node["pathLabel"]?.GetValue<string>() == "Security Settings > Stable Leaf");
            JsonArray stableVisibleControls = stableLeaf?["resultLists"]?["visibleControls"]?.AsArray() ?? new JsonArray();
            bool customOnlyCaptured = stableLeaf?["resultLists"]?["status"]?.GetValue<string>() == "visible-content-only"
                && stableLeaf?["resultLists"]?["lists"] is JsonArray { Count: 0 }
                && stableVisibleControls.Any(control => control?["name"]?.GetValue<string>() == "Selected path: Security Settings\\Stable Leaf");
            Check("custom-only visible view is captured without a list-control failure", customOnlyCaptured,
                "the stable leaf's visible custom text was not captured independently of list controls");

            JsonObject? rootFrameCommands = rootNode?["frameCommands"] as JsonObject;
            JsonObject? leafFrameCommands = stableLeaf?["frameCommands"] as JsonObject;
            JsonArray rootMenuItems = rootFrameCommands?["nativeMenu"]?["items"]?.AsArray() ?? new JsonArray();
            JsonArray leafMenuItems = leafFrameCommands?["nativeMenu"]?["items"]?.AsArray() ?? new JsonArray();
            JsonObject? rootMenuAction = FindMenuCommand(rootMenuItems, SecpolCommandStateFixture.RootActionId);
            JsonObject? leafMenuAction = FindMenuCommand(leafMenuItems, SecpolCommandStateFixture.RootActionId);
            JsonObject? rootMenuChecked = FindMenuCommand(rootMenuItems, SecpolCommandStateFixture.RootCheckedId);
            JsonObject? leafMenuChecked = FindMenuCommand(leafMenuItems, SecpolCommandStateFixture.RootCheckedId);
            bool nativeMenuChanged = rootFrameCommands?["status"]?.GetValue<string>() == "observed"
                && leafFrameCommands?["status"]?.GetValue<string>() == "observed"
                && rootFrameCommands?["nativeMenu"]?["status"]?.GetValue<string>() == "observed"
                && leafFrameCommands?["nativeMenu"]?["status"]?.GetValue<string>() == "observed"
                && rootMenuAction?["enabled"]?.GetValue<bool>() == true
                && leafMenuAction?["enabled"]?.GetValue<bool>() == false
                && rootMenuChecked?["checked"]?.GetValue<bool>() == true
                && leafMenuChecked?["checked"]?.GetValue<bool>() == false;
            Check("passive HMENU capture records enabled and checked changes across selected nodes", nativeMenuChanged,
                $"root enabled={rootMenuAction?["enabled"]?.GetValue<bool>()}; leaf enabled={leafMenuAction?["enabled"]?.GetValue<bool>()}; root checked={rootMenuChecked?["checked"]?.GetValue<bool>()}; leaf checked={leafMenuChecked?["checked"]?.GetValue<bool>()}");

            JsonArray rootToolbarItems = rootFrameCommands?["uiaToolbars"]?["items"]?.AsArray() ?? new JsonArray();
            JsonArray leafToolbarItems = leafFrameCommands?["uiaToolbars"]?["items"]?.AsArray() ?? new JsonArray();
            JsonObject? rootToolbarAction = FindToolbarCommand(rootToolbarItems, "Root action");
            JsonObject? leafToolbarAction = FindToolbarCommand(leafToolbarItems, "Root action");
            JsonObject? rootToolbarChecked = FindToolbarCommand(rootToolbarItems, "Root checked");
            JsonObject? leafToolbarChecked = FindToolbarCommand(leafToolbarItems, "Root checked");
            bool toolbarChanged = rootToolbarAction?["enabled"]?.GetValue<bool>() == true
                && rootFrameCommands?["uiaToolbars"]?["status"]?.GetValue<string>() is "observed" or "partial"
                && leafFrameCommands?["uiaToolbars"]?["status"]?.GetValue<string>() is "observed" or "partial"
                && leafToolbarAction?["enabled"]?.GetValue<bool>() == false
                && rootToolbarChecked?["checked"]?.GetValue<string>() == "On"
                && (leafToolbarChecked?["checked"]?.GetValue<string>() == "Off"
                    && leafToolbarChecked?["checkedStatus"]?.GetValue<string>() == "observed-toggle-pattern"
                    || leafToolbarChecked?["checked"] is null
                    && leafToolbarChecked?["checkedStatus"]?.GetValue<string>() == "unknown-no-toggle-pattern")
                && rootToolbarAction?["checked"] is null
                && leafToolbarAction?["checked"] is null
                && rootToolbarAction?["checkedStatus"]?.GetValue<string>() == "unknown-no-toggle-pattern"
                && leafToolbarAction?["checkedStatus"]?.GetValue<string>() == "unknown-no-toggle-pattern";
            Check("bounded UIA toolbar capture records enabled state and does not infer missing toggle state", toolbarChanged,
                $"root enabled={rootToolbarAction?["enabled"]?.GetValue<bool>()}; leaf enabled={leafToolbarAction?["enabled"]?.GetValue<bool>()}; root toggle={rootToolbarChecked?["checked"]?.GetValue<string>() ?? "unknown"}; leaf toggle={leafToolbarChecked?["checked"]?.GetValue<string>() ?? "unknown"}/{leafToolbarChecked?["checkedStatus"]?.GetValue<string>() ?? "missing"}; ordinary toggle status={rootToolbarAction?["checkedStatus"]?.GetValue<string>() ?? "missing"}");

            bool unmaterializedMenusUnknown = rootFrameCommands?["dynamicSubmenus"]?["status"]?.GetValue<string>() == "unknown-not-opened"
                && rootFrameCommands?["contextMenus"]?["status"]?.GetValue<string>() == "unknown-not-materialized"
                && rootFrameCommands?["completeness"]?.GetValue<string>() == "incomplete";
            Check("unopened dynamic and context menus remain explicitly unknown", unmaterializedMenusUnknown,
                "unmaterialized menus were treated as empty or complete");
            Check("command inventory does not activate menu or toolbar commands",
                rootFrameCommands?["safety"]?["commandsActivated"]?.GetValue<bool>() == false
                    && rootFrameCommands?["safety"]?["inputSent"]?.GetValue<bool>() == false,
                "the command observer invoked a command or sent input");

            JsonObject mismatchInventory = SecpolInventory.ExecuteFixtureE2e(
                viewElement,
                treeElement,
                fixtureWindow,
                FixtureName + "-selection-mismatch",
                form!.SelectStableLeafForMismatch);
            JsonArray mismatchNodes = mismatchInventory["nodes"] as JsonArray ?? new JsonArray();
            JsonObject? mismatchRoot = mismatchNodes.OfType<JsonObject>().FirstOrDefault(node => node["pathLabel"]?.GetValue<string>() == "Security Settings");
            JsonObject? mismatchCommands = mismatchRoot?["frameCommands"] as JsonObject;
            bool mismatchDiscarded = mismatchCommands?["status"]?.GetValue<string>() == "selection-mismatch"
                && mismatchCommands?["completeness"]?.GetValue<string>() == "incomplete"
                && mismatchCommands?["nativeMenu"]?["items"] is JsonArray { Count: 0 }
                && mismatchCommands?["uiaToolbars"]?["items"] is JsonArray { Count: 0 }
                && mismatchInventory["result"]?.GetValue<string>() == "partial"
                && mismatchInventory["restoration"]?["restored"]?.GetValue<bool>() == true;
            Check("selection mismatch discards command values, marks incomplete, and restores the fixture view", mismatchDiscarded,
                $"status={mismatchCommands?["status"]?.GetValue<string>() ?? "missing"}; result={mismatchInventory["result"]?.GetValue<string>() ?? "missing"}; restored={mismatchInventory["restoration"]?["restored"]?.GetValue<bool>()}");

            JsonObject? restoration = inventory["restoration"] as JsonObject;
            Check("inventory restores its one changed expansion and original selection",
                restoration?["restored"]?.GetValue<bool>() == true
                    && restoration["selectionRestored"]?.GetValue<bool>() == true
                    && restoration["expansionChangesCaptured"]?.GetValue<int>() == 1
                    && restoration["expansionChangesRestored"]?.GetValue<int>() == 1
                    && branch?["expansionRestoration"]?.GetValue<string>() == "collapsed state restored and verified",
                "view-state restoration did not verify the lazy branch collapsed and original selection restored");
            Check("inventory fixture has no unexplained failure or truncation",
                inventory["truncated"]?.GetValue<bool>() == false
                    && inventory["failures"] is JsonArray { Count: 0 },
                "the fixture inventory recorded a failure or truncation");

            bool closePosted = Win32.PostMessageW(handles.Window, Wm.CLOSE, IntPtr.Zero, IntPtr.Zero);
            windowClosed = closePosted && exited.Wait(TimeSpan.FromSeconds(5));
            Check("fixture window closes after UI restoration", windowClosed,
                closePosted ? "fixture UI thread did not exit after WM_CLOSE" : "WM_CLOSE could not be posted to the fixture window");

            JsonObject report = new()
            {
                ["schemaVersion"] = 1,
                ["tool"] = "secpol-inventory-fixture-e2e",
                ["fixture"] = FixtureName,
                ["fixtureIntegrity"] = "standard; fixture runner refuses elevated execution",
                ["passed"] = allPass,
                ["checks"] = checks,
                ["inventory"] = inventory,
                ["commandSelectionMismatchFixture"] = mismatchInventory,
                ["liveMmcInspected"] = false,
                ["secpolMscOpened"] = false,
                ["localSecurityPolicyChanged"] = false,
                ["windowClosedByFixtureCleanup"] = windowClosed,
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
                Win32.PostMessageW(existingHandles.Window, Wm.CLOSE, IntPtr.Zero, IntPtr.Zero);
            else if (!windowClosed && form is not null)
            {
                try { form.BeginInvoke(new Action(form.Close)); }
                catch (InvalidOperationException) { }
            }
            exited.Wait(TimeSpan.FromSeconds(5));
        }
    }

    // The fixture's WinForms provider exposes row-child coordinates, so the positional proof is exercised with the bounds measured
    // on a live classic console: the first child spans the row and every later child matches its header.
    private static (bool Pass, string Detail) CheckPositionalMappingDecisions()
    {
        static Rect Span(double left, double right) => new(left, 200, right - left, 19);
        Rect[] headers = [Span(639, 909), Span(909, 1038), Span(1038, 1136), Span(1136, 1276), Span(1275, 1308)];
        Rect[] Visible() => [Span(639, 1308), Span(909, 1038), Span(1038, 1136), Span(1136, 1276), Span(1275, 1308)];
        string?[] texts = ["Row label", "b", "c", "d", "e"];
        const string label = "Row label";

        var failures = new List<string>();
        void Expect(string name, RowMappingVerdict expected, IReadOnlyList<Rect> headerBounds, IReadOnlyList<Rect> children, IReadOnlyList<string?> childTexts, string rowLabel = label, bool[]? columns = null)
        {
            RowMappingDecision decision = DecidePositionalRowMapping(headerBounds, children, childTexts, headerBounds.Count, rowLabel);
            bool reasonOk = expected == RowMappingVerdict.BoundsProven ? decision.Reason.Length == 0 : !string.IsNullOrWhiteSpace(decision.Reason);
            bool columnsOk = columns is null || decision.VisibleColumns.SequenceEqual(columns);
            if (decision.Verdict != expected || !reasonOk || !columnsOk) failures.Add($"{name}: {decision.Verdict}");
        }

        Expect("measured console bounds", RowMappingVerdict.BoundsProven, headers, Visible(), texts);
        Rect[] withinTolerance = Visible();
        withinTolerance[1] = Span(911, 1040);
        Expect("edges 2 px off", RowMappingVerdict.BoundsProven, headers, withinTolerance, texts);
        Rect[] beyondTolerance = Visible();
        beyondTolerance[1] = Span(912, 1038);
        Expect("left edge 3 px off", RowMappingVerdict.BoundsMismatch, headers, beyondTolerance, texts);
        Rect[] lastRightOff = Visible();
        lastRightOff[4] = Span(1275, 1313);
        Expect("last right edge 5 px off", RowMappingVerdict.BoundsMismatch, headers, lastRightOff, texts);
        Rect[] firstLeftOff = Visible();
        firstLeftOff[0] = Span(649, 1308);
        Expect("first left edge off", RowMappingVerdict.BoundsMismatch, headers, firstLeftOff, texts);
        Rect[] reordered = Visible();
        (reordered[1], reordered[2]) = (reordered[2], reordered[1]);
        Expect("reordered columns", RowMappingVerdict.BoundsMismatch, headers, reordered, texts);
        Expect("too few children", RowMappingVerdict.Refused, headers, Visible().Take(4).ToArray(), texts.Take(4).ToArray());
        Expect("too many children", RowMappingVerdict.Refused, headers, [.. Visible(), Span(1308, 1400)], [.. texts, "f"]);
        Expect("first child text differs", RowMappingVerdict.Refused, headers, Visible(), ["Other", "b", "c", "d", "e"]);
        Expect("first child text unavailable", RowMappingVerdict.Refused, headers, Visible(), [null, "b", "c", "d", "e"]);
        Expect("empty row label", RowMappingVerdict.Refused, headers, Visible(), ["", "b", "c", "d", "e"], rowLabel: string.Empty);
        Expect("header without bounds above a child with bounds", RowMappingVerdict.BoundsMismatch, [headers[0], Rect.Empty, headers[2], headers[3], headers[4]], Visible(), texts);
        Expect("offscreen row without bounds", RowMappingVerdict.OffscreenAwaitingProof, headers, Enumerable.Repeat(Rect.Empty, 5).ToArray(), texts);
        Rect[] partlyOffscreen = Visible();
        partlyOffscreen[3] = Rect.Empty;
        Expect("partly offscreen row", RowMappingVerdict.BoundsMismatch, headers, partlyOffscreen, texts);
        Expect("offscreen row with wrong child count", RowMappingVerdict.Refused, headers, Enumerable.Repeat(Rect.Empty, 4).ToArray(), texts.Take(4).ToArray());

        // Measured live on a console whose list spans [317,949]: two visible columns, five columns past the right edge.
        Rect[] clippedHeaders = [Span(320, 620), Span(620, 920), Rect.Empty, Rect.Empty, Rect.Empty, Rect.Empty, Rect.Empty];
        string?[] clippedTexts = ["Row label", "b", "c", "d", "e", "f", "g"];
        bool[] clippedVisible = [true, true, false, false, false, false, false];
        Rect[] ClippedVisibleRow() => [Span(320, 920), Span(620, 920), Rect.Empty, Rect.Empty, Rect.Empty, Rect.Empty, Rect.Empty];
        Expect("clipped list, visible row", RowMappingVerdict.BoundsProven, clippedHeaders, ClippedVisibleRow(), clippedTexts, columns: clippedVisible);
        Expect("clipped list, offscreen row", RowMappingVerdict.OffscreenAwaitingProof, clippedHeaders, Enumerable.Repeat(Rect.Empty, 7).ToArray(), clippedTexts, columns: clippedVisible);
        Rect[] childUnderClipped = ClippedVisibleRow();
        childUnderClipped[3] = Span(1000, 1100);
        Expect("clipped list, child bounds under a clipped header", RowMappingVerdict.BoundsMismatch, clippedHeaders, childUnderClipped, clippedTexts);
        Rect[] childMissingUnderVisible = ClippedVisibleRow();
        childMissingUnderVisible[1] = Rect.Empty;
        Expect("clipped list, child without bounds under a visible header", RowMappingVerdict.BoundsMismatch, clippedHeaders, childMissingUnderVisible, clippedTexts);
        Rect[] clippedEdgeOff = ClippedVisibleRow();
        clippedEdgeOff[1] = Span(620, 930);
        Expect("clipped list, visible column right edge off", RowMappingVerdict.BoundsMismatch, clippedHeaders, clippedEdgeOff, clippedTexts);
        Expect("clipped list, first column clipped", RowMappingVerdict.Refused, [Rect.Empty, .. clippedHeaders.Skip(1)], ClippedVisibleRow(), clippedTexts);
        Expect("clipped list, first column clipped and row offscreen", RowMappingVerdict.Refused, [Rect.Empty, .. clippedHeaders.Skip(1)], Enumerable.Repeat(Rect.Empty, 7).ToArray(), clippedTexts);

        if (OffscreenRowsMayUsePositionalMapping(0, 0)) failures.Add("offscreen accepted with no proven row");
        if (!OffscreenRowsMayUsePositionalMapping(1, 0)) failures.Add("offscreen refused despite a proven row");
        if (OffscreenRowsMayUsePositionalMapping(3, 1)) failures.Add("offscreen accepted despite a failed row");
        if (OffscreenRowsMayUsePositionalMapping(0, 2)) failures.Add("offscreen accepted with only failed rows");

        return (failures.Count == 0, failures.Count == 0 ? "all refusal and acceptance states decided as required" : string.Join("; ", failures));
    }

    private static JsonObject? FindMenuCommand(JsonArray items, uint commandId)
    {
        foreach (JsonObject item in items.OfType<JsonObject>())
        {
            if (item["commandId"]?.GetValue<uint>() == commandId) return item;
            if (item["items"] is JsonArray children && FindMenuCommand(children, commandId) is { } nested) return nested;
        }

        return null;
    }

    private static JsonObject? FindToolbarCommand(JsonArray items, string name) => items.OfType<JsonObject>()
        .FirstOrDefault(item => item["name"]?.GetValue<string>() == name);
}

using System.Diagnostics;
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
//
// Target-loss and skip fixture failure cases considered before implementation:
// - A target that dies mid-inventory must be proven by an independent process: the fixture window runs in a child of this executable, so
//   the inventory reads a foreign process whose exit code the parent also knows, and a kill at the before-frame-command hook is a real loss.
// - A child that outlives its parent, runs elevated, or shows anything but the synthetic fixture window would leave stray windows or give
//   different integrity than the live console; the host refuses elevation, exits when its parent disappears or after a bounded time, and
//   takes no GUI lock because its parent holds it.
// - A loss recorded with a wrong exit code, no operation, or a stable-path failure after the loss would mislead; the parent compares the
//   recorded exit code with its own process handle and requires exactly one failure, the target-lost entry, and no restoration attempt.
// - A fully blocked UI thread makes every UI Automation read of a managed window block until the process exits, so it cannot show a failed
//   read next to a live process; the unresponsive child withholds only its WM_NULL answer and empties its tree, so the next read fails with
//   the incident's own symptom (a stable path without its sibling) while the process stays alive.
// - The crashed-but-alive console case needs not-responding in bounded time with the process still running; the parent must see that and
//   must stop the child itself afterwards.
// - The parent must stop the child it started on every path, by its own process handle, even when a check or the inventory throws.
// - A child that never becomes ready, or whose output is lost, must fail the case with a reason and must not hang the run.
// - The target-loss host must not repaint its list after READY: child UI Automation is slower, so a timer that clears and re-creates
//   rows during the settled-view read records a visible-view error before the injected kill or hang and adds a second failure. The
//   host therefore shows already-populated stable root rows before READY, schedules no timer, and the mid-traversal cases require a
//   settled nonempty root observation before the loss. The normal parent fixture keeps its delayed repaint and stale-cell assertions.
// - A skipped family must appear in the artifact with the reason "skipped by operator", keep its values unknown, and leave the run partial;
//   an implied family must be listed as implied and a family that was not skipped must still be captured.
// - A genuine WinForms header can retain a trailing space in its UIA Name; the fixture's second column keeps that space so a cleaned or trimmed
//   comparison would refuse the whole column, while the artifact must preserve the raw Name and map every value to the exact ordinal header.
// - A header description cut by the 400-character ProbeUia.Trim bound cannot prove a full name; the ordinary fixture headers stay below that
//   bound, and the inventory must refuse a truncated description rather than accept it as the full column identity.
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
        private readonly bool stableRootRowsForHost;
        private TreeNode? pendingRefreshNode;
        private bool lazyChildrenRealized;

        internal FixtureForm(bool stableRootRowsForHost = false)
        {
            this.stableRootRowsForHost = stableRootRowsForHost;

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
            // The trailing space is real: classic console HeaderItem Names are raw, so cleaning or trimming them breaks exact mapping.
            list.Columns.Add("Description ", 360);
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
                selectedPathLabel.Text = $"Selected path: {eventArgs.Node.FullPath}";
                statusLabel.Text = $"Synthetic view for {eventArgs.Node.Text}";
                SetFrameCommandStates(eventArgs.Node.Parent is null);
                if (stableRootRowsForHost) return;
                pendingRefreshNode = eventArgs.Node;
                refreshTimer.Stop();
                refreshTimer.Start();
            };
            if (!stableRootRowsForHost) RefreshRows(root);
            SetFrameCommandStates(rootSelected: true);

            split.Panel1.Controls.Add(tree);
            split.Panel2.Controls.Add(resultLayout);
            view.Controls.Add(split);
            Controls.Add(view);
            Controls.Add(frameToolbar);
        }

        internal FixtureHandles ReadHandles() => new(Handle, view.Handle, tree.Handle, list.Handle);

        internal Action? ProbeStall;

        internal void EmptyTree() => tree.Nodes.Clear();

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0) ProbeStall?.Invoke();
            base.WndProc(ref m);
        }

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

        internal void PopulateHostRootRows()
        {
            if (!stableRootRowsForHost)
                throw new InvalidOperationException("host root rows were requested on a form that owns a repaint timer");
            RefreshRows(tree.Nodes[0]);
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

    private const int HostMaxSeconds = 120;
    private static readonly TimeSpan HostReadyTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LossExitWait = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LossTimeBound = TimeSpan.FromSeconds(90);

    // Hidden child mode of this executable: shows only the synthetic fixture window for a parent that inventories it from another process.
    internal static int RunHost(int parentPid, int maxSeconds)
    {
        if (SessionGuards.IsElevated())
        {
            Console.Error.WriteLine("secpol fixture host: refused; it must run in a standard-integrity shell");
            return 2;
        }

        Process parent;
        try
        {
            parent = Process.GetProcessById(parentPid);
        }
        catch (ArgumentException)
        {
            Console.Error.WriteLine("secpol fixture host: refused; the parent process is not running");
            return 3;
        }

        using (parent)
        {
            using var parentGone = new ManualResetEventSlim();
            FixtureForm? form = null;
            var uiThread = new Thread(() =>
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var fixtureForm = new FixtureForm(stableRootRowsForHost: true);
                form = fixtureForm;
                fixtureForm.Shown += (_, _) =>
                {
                    fixtureForm.PopulateHostRootRows();
                    fixtureForm.ActivateTreeForUia();
                    FixtureHandles handles = fixtureForm.ReadHandles();
                    Console.Out.WriteLine($"READY {handles.Window} {handles.View} {handles.Tree} {handles.List}");
                };
                Application.Run(fixtureForm);
            })
            {
                Name = "Bwc Secpol fixture host UI",
            };
            uiThread.SetApartmentState(ApartmentState.STA);
            uiThread.Start();

            new Thread(() =>
            {
                bool parentExited = parent.WaitForExit(TimeSpan.FromSeconds(maxSeconds));
                parentGone.Set();
                Environment.Exit(parentExited ? 4 : 5);
            })
            {
                IsBackground = true,
                Name = "Bwc Secpol fixture host lifetime",
            }.Start();

            new Thread(() =>
            {
                string? line;
                while ((line = Console.In.ReadLine()) is not null)
                {
                    if (form is not { } target) continue;
                    if (line == "hang")
                    {
                        target.BeginInvoke(new Action(() =>
                        {
                            target.EmptyTree();
                            target.ProbeStall = () =>
                            {
                                long end = Environment.TickCount64 + 20_000;
                                while (!parentGone.IsSet && Environment.TickCount64 < end) NativeSleep(100);
                            };
                            Console.Out.WriteLine("HANGING");
                        }));
                    }
                    else if (line == "close")
                    {
                        target.BeginInvoke(new Action(target.Close));
                    }
                }
                Environment.Exit(4);
            })
            {
                IsBackground = true,
                Name = "Bwc Secpol fixture host commands",
            }.Start();

            uiThread.Join();
            return 0;
        }
    }

    // A managed wait on an STA thread keeps pumping messages; only a native sleep stops the thread from answering a probe.
    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "Sleep")]
    private static extern void NativeSleep(uint milliseconds);

    private sealed class HostChild : IDisposable
    {
        private HostChild(Process process, FixtureHandles handles)
        {
            Process = process;
            Handles = handles;
        }

        internal Process Process { get; }

        internal FixtureHandles Handles { get; }

        internal bool HangAcknowledged { get; private set; }

        internal bool ExitedAfterStop { get; private set; }

        internal static HostChild Start(int maxSeconds)
        {
            string path = Environment.ProcessPath ?? throw new InvalidOperationException("the capture executable path is unavailable");
            var info = new ProcessStartInfo(path)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
            };
            if (string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase))
                info.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            foreach (string argument in new[]
            {
                "secpol", "fixture-host", "--parent", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--max-seconds", maxSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            })
                info.ArgumentList.Add(argument);

            Process process = Process.Start(info) ?? throw new InvalidOperationException("the fixture host process did not start");
            try
            {
                string? ready = ReadLine(process, HostReadyTimeout);
                string[] parts = ready?.Split(' ') ?? [];
                if (parts.Length != 5 || parts[0] != "READY" || !parts.Skip(1).All(part => long.TryParse(part, out _)))
                    throw new InvalidOperationException($"the fixture host did not report its window within {HostReadyTimeout.TotalSeconds:0} seconds (got '{ready ?? "nothing"}')");
                long[] values = parts.Skip(1).Select(long.Parse).ToArray();
                return new HostChild(process, new FixtureHandles(new IntPtr(values[0]), new IntPtr(values[1]), new IntPtr(values[2]), new IntPtr(values[3])));
            }
            catch
            {
                StopProcess(process);
                process.Dispose();
                throw;
            }
        }

        internal static string? ReadLine(Process process, TimeSpan timeout)
        {
            Task<string?> read = Task.Run(() => process.StandardOutput.ReadLine());
            return read.Wait(timeout) ? read.Result : null;
        }

        internal void Kill() => StopProcess(Process);

        internal void Hang()
        {
            Process.StandardInput.WriteLine("hang");
            Process.StandardInput.Flush();
            HangAcknowledged = ReadLine(Process, TimeSpan.FromSeconds(10)) == "HANGING";
        }

        public void Dispose()
        {
            StopProcess(Process);
            ExitedAfterStop = Process.HasExited;
            Process.Dispose();
        }

        private static void StopProcess(Process process)
        {
            try
            {
                if (!process.HasExited) process.Kill();
                process.WaitForExit(10000);
            }
            catch (InvalidOperationException)
            {
                // The process already exited and was released.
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
                && headerNames.Count == 3
                && headerNames[0]?["name"]?.GetValue<string>() == "Name"
                && headerNames[1]?["name"]?.GetValue<string>() == "Description "
                && headerNames[2]?["name"]?.GetValue<string>() == "Configured Value";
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
                && firstRowValues[1]?["columnName"]?.GetValue<string>() == "Description "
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

            bool trailingSpaceHeaderMapped = headerNames.Count == 3
                && headerNames[1]?["name"]?.GetValue<string>() == "Description "
                && allRows.Count == FixtureRowCount;
            for (int rowOrdinal = 0; trailingSpaceHeaderMapped && rowOrdinal < allRows.Count; rowOrdinal++)
            {
                JsonArray rowValues = allRows[rowOrdinal]?["values"]?.AsArray() ?? new JsonArray();
                trailingSpaceHeaderMapped = rowValues.Count == 3
                    && rowValues[1]?["columnName"]?.GetValue<string>() == "Description "
                    && rowValues[1]?["value"]?.GetValue<string>() == ExpectedDescription(rowOrdinal + 1)
                    && rowValues[1]?["status"]?.GetValue<string>() == "captured";
            }
            Check("a genuine header with a trailing space is preserved in the artifact and maps every value to its exact ordinal",
                trailingSpaceHeaderMapped,
                $"header='{headerNames.ElementAtOrDefault(1)?["name"]?.GetValue<string>() ?? "missing"}'; captured={allRows.Count(row => row?["values"]?[1]?["columnName"]?.GetValue<string>() == "Description " && row["values"]?[1]?["status"]?.GetValue<string>() == "captured")}");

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
            JsonObject? mainConsoleBuild = inventory["consoleBuild"] as JsonObject;
            JsonObject? mainOracleBuild = inventory["oracleBuild"] as JsonObject;
            Check("inventory artifact records console and oracle build identity and no target loss",
                mainConsoleBuild is not null
                    && SecpolBuildIdentity.ConsoleFiles.All(file => mainConsoleBuild[file]?["status"]?.GetValue<string>() is "present" or "missing")
                    && mainConsoleBuild[SecpolBuildIdentity.ConsoleImageName]?["sha256"]?.GetValue<string>() is { Length: 64 }
                    && mainConsoleBuild[SecpolBuildIdentity.ConsoleImageName]?["fileVersion"]?.GetValue<string>() is { Length: > 0 } imageVersion
                    && int.TryParse(imageVersion.Split('.')[0], out int imageMajor)
                    && imageMajor == SecpolBuildIdentity.RealWindowsVersion().Major
                    && SecpolBuildIdentity.ConsoleFiles.All(file => mainConsoleBuild[file]?["status"]?.GetValue<string>() != "present"
                        || mainConsoleBuild[file]?["fileVersion"]?.GetValue<string>() is { Length: > 0 })
                    && mainConsoleBuild[SecpolBuildIdentity.ConsoleImageName]?["sizeBytes"]?.GetValue<long>() is > 0
                    && mainOracleBuild?["sha256"]?.GetValue<string>() is { Length: 64 }
                    && mainOracleBuild["writeTimeUtc"]?.GetValue<string>() is { Length: > 0 }
                    && inventory["targetLoss"] is null
                    && inventory["skippedFamilies"] is JsonArray { Count: 0 }
                    && inventory["result"]?.GetValue<string>() == "captured; completeness not asserted",
                "the inventory artifact lacks a build identity, carries a loss or skip, or did not report captured");

            JsonObject skipFixtures = RunSkipFixtures(viewElement, treeElement, fixtureWindow, handles.List, Check);

            bool closePosted = Win32.PostMessageW(handles.Window, Wm.CLOSE, IntPtr.Zero, IntPtr.Zero);
            windowClosed = closePosted && exited.Wait(TimeSpan.FromSeconds(5));
            Check("fixture window closes after UI restoration", windowClosed,
                closePosted ? "fixture UI thread did not exit after WM_CLOSE" : "WM_CLOSE could not be posted to the fixture window");

            JsonObject targetLossFixtures = RunTargetLossFixtures(Check);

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
                ["skipFixtures"] = skipFixtures,
                ["targetLossFixtures"] = targetLossFixtures,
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

    private static JsonObject? FirstList(JsonObject inventory, string automationId) =>
        (inventory["nodes"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(node => node["pathLabel"]?.GetValue<string>() == "Security Settings")
            ?["resultLists"]?["lists"]?.AsArray().OfType<JsonObject>()
            .FirstOrDefault(entry => entry["control"]?["automationId"]?.GetValue<string>() == automationId);

    private static JsonObject RunSkipFixtures(
        AutomationElement viewElement,
        AutomationElement treeElement,
        WinInfo fixtureWindow,
        IntPtr listHandle,
        Action<string, bool, string> check)
    {
        // The previous run's restoration selects the root again and the fixture repaints its list 600 ms later.
        void WaitForRootList()
        {
            DateTime listWait = DateTime.UtcNow.AddSeconds(5);
            while (!Win32.IsWindowVisible(listHandle) && DateTime.UtcNow < listWait) Thread.Sleep(50);
        }

        WaitForRootList();

        SecpolReadSkip.TryParse("cell-values", out SecpolReadSkip cellSkip, out _);
        JsonObject cells = SecpolInventory.ExecuteFixtureE2e(viewElement, treeElement, fixtureWindow, FixtureName + "-skip-cell-values", skip: cellSkip);
        JsonArray cellFamilies = cells["skippedFamilies"] as JsonArray ?? new JsonArray();
        JsonObject? cellList = FirstList(cells, "FixtureResults");
        JsonArray cellRows = cellList?["rows"]?.AsArray() ?? new JsonArray();
        check("a skipped cell-values family is listed as skipped, stays unknown, and the run is not complete",
            cellFamilies.Count == 1
                && cellFamilies[0]?["family"]?.GetValue<string>() == "cell-values"
                && cellFamilies[0]?["reason"]?.GetValue<string>() == "skipped by operator"
                && cellFamilies[0]?["implied"]?.GetValue<bool>() == false
                && cells["result"]?.GetValue<string>() == "partial"
                && cells["cellValuesCaptured"]?.GetValue<int>() == 0
                && cellList?["headerCount"]?.GetValue<int>() == 3
                && cellList["cellValueCaptureStatus"]?.GetValue<string>() == "unknown"
                && cellList["cellValueCaptureMode"]?.GetValue<string>() == "skipped by operator"
                && cellList["completeness"]?.GetValue<string>() == "incomplete-skipped-by-operator"
                && cellRows.Count == FixtureRowCount
                && cellRows.All(row => row?["cellValuesStatus"]?.GetValue<string>() == "unknown"
                    && row["cellValuesReason"]?.GetValue<string>() == "skipped by operator" && row["values"] is null)
                && cells["restoration"]?["restored"]?.GetValue<bool>() == true
                && cells["failures"] is JsonArray { Count: 0 }
                && cells["targetLoss"] is null,
            $"result={cells["result"]?.GetValue<string>()}; skipped={cellFamilies.Count}; rows={cellRows.Count}; captured={cells["cellValuesCaptured"]}");

        SecpolReadSkip.TryParse("list-headers-rows,control-text,frame-commands", out SecpolReadSkip listSkip, out _);
        WaitForRootList();
        JsonObject lists = SecpolInventory.ExecuteFixtureE2e(viewElement, treeElement, fixtureWindow, FixtureName + "-skip-list-headers-rows", skip: listSkip);
        JsonArray listFamilies = lists["skippedFamilies"] as JsonArray ?? new JsonArray();
        JsonObject? skippedList = FirstList(lists, "FixtureResults");
        JsonObject? skippedRoot = (lists["nodes"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(node => node["pathLabel"]?.GetValue<string>() == "Security Settings");
        JsonArray skippedControls = skippedRoot?["resultLists"]?["visibleControls"]?.AsArray() ?? new JsonArray();
        check("skipping list-headers-rows implies cell-values and native-list-count, and skipped control text and frame commands stay unknown",
            listFamilies.Count == 5
                && listFamilies.Count(family => family?["implied"]?.GetValue<bool>() == true) == 2
                && listFamilies.Any(family => family?["family"]?.GetValue<string>() == "native-list-count" && family["impliedBy"]?.GetValue<string>() == "list-headers-rows")
                && lists["result"]?.GetValue<string>() == "partial"
                && skippedList?["headers"] is null && skippedList?["rows"] is null && skippedList?["headerCount"] is null
                && skippedList?["nativeRowCountObservation"]?["status"]?.GetValue<string>() == "skipped"
                && skippedList?["completeness"]?.GetValue<string>() == "incomplete-skipped-by-operator"
                && skippedList?["skippedFamilies"]?.AsArray().Count == 3
                && skippedControls.Count > 0
                && skippedControls.All(control => control?["textStatus"]?.GetValue<string>() == "unknown"
                    && control["textReason"]?.GetValue<string>() == "skipped by operator")
                && skippedRoot?["frameCommands"]?["skipped"]?.GetValue<bool>() == true
                && skippedRoot["frameCommands"]?["status"]?.GetValue<string>() == "unknown"
                && lists["frameCommandObservations"]?.GetValue<int>() == 0
                && lists["frameCommandStateCompleteness"]?.GetValue<string>() == "incomplete"
                && lists["failures"] is JsonArray { Count: 0 },
            $"result={lists["result"]?.GetValue<string>()}; skipped={listFamilies.Count}; list headers={skippedList?["headers"]?.ToJsonString() ?? "null"}");

        return new JsonObject
        {
            ["skippedCellValues"] = cells,
            ["skippedListHeadersRowsControlTextFrameCommands"] = lists,
        };
    }

    private static JsonObject RunTargetLossFixtures(Action<string, bool, string> check)
    {
        var section = new JsonObject();
        foreach (string kind in new[] { "killed", "unresponsive", "killed-before-start" })
        {
            bool kill = kind != "unresponsive";
            bool beforeStart = kind == "killed-before-start";
            HostChild child = HostChild.Start(HostMaxSeconds);
            JsonObject? inventory = null;
            bool aliveAtEnd = false;
            bool hangAcknowledged = false;
            uint? truthExitCode = null;
            TimeSpan elapsed = TimeSpan.Zero;
            try
            {
                FixtureHandles handles = child.Handles;
                AutomationElement view = AutomationElement.FromHandle(handles.View);
                AutomationElement tree = AutomationElement.FromHandle(handles.Tree);
                Win32.GetWindowRect(handles.Window, out NativeRect bounds);
                var window = new WinInfo(handles.Window, ProbeWindows.ClassOf(handles.Window), ProbeWindows.TitleOf(handles.Window),
                    Win32.IsWindowVisible(handles.Window), IntPtr.Zero, bounds);
                if (beforeStart) child.Kill();
                var clock = Stopwatch.StartNew();
                inventory = SecpolInventory.ExecuteFixtureE2e(view, tree, window, FixtureName + "-target-" + kind,
                    beforeStart ? null : kill ? child.Kill : child.Hang, child.Process, exitWait: LossExitWait);
                elapsed = clock.Elapsed;
                aliveAtEnd = !child.Process.HasExited;
                hangAcknowledged = child.HangAcknowledged;
                if (child.Process.HasExited) truthExitCode = (uint)child.Process.ExitCode;
            }
            finally
            {
                child.Dispose();
            }

            JsonObject? loss = inventory["targetLoss"] as JsonObject;
            JsonArray failures = inventory["failures"] as JsonArray ?? new JsonArray();
            JsonObject? operation = loss?["operationInProgress"] as JsonObject;
            JsonArray recent = loss?["recentOperations"] as JsonArray ?? new JsonArray();
            JsonObject? restoration = inventory["restoration"] as JsonObject;
            JsonObject? console = inventory["consoleBuild"] as JsonObject;
            JsonObject? oracle = inventory["oracleBuild"] as JsonObject;
            bool buildsRecorded = console is not null
                && SecpolBuildIdentity.ConsoleFiles.All(file => console[file]?["status"]?.GetValue<string>() is "present" or "missing")
                && console[SecpolBuildIdentity.ConsoleImageName]?["sha256"]?.GetValue<string>() is { Length: 64 }
                && oracle?["sha256"]?.GetValue<string>() is { Length: 64 }
                && oracle["writeTimeUtc"]?.GetValue<string>() is { Length: > 0 }
                && oracle["version"]?.GetValue<string>() is { Length: > 0 };
            string status = kill ? "exited" : "not-responding";
            string exitCodeText = kill ? "the exit code the parent read from its own handle" : "no exit code while the process runs";
            bool exitCodeOk = kill
                ? truthExitCode is { } code && loss?["exitCode"]?.GetValue<string>() == "0x" + code.ToString("X8")
                : loss?["exitCode"] is null && !string.IsNullOrWhiteSpace(loss?["exitCodeUnknownReason"]?.GetValue<string>());
            string? dump = loss?["crashDump"]?.GetValue<string>();
            check($"a target that {(beforeStart ? "is killed before the traversal starts" : kill ? "is killed" : "stops answering")} is a target-lost result with status {status}",
                inventory["result"]?.GetValue<string>()?.StartsWith("target-lost", StringComparison.Ordinal) == true
                    && loss?["status"]?.GetValue<string>() == status
                    && exitCodeOk
                    && (kill || (aliveAtEnd && hangAcknowledged))
                    && elapsed < LossTimeBound
                    && (dump is null || dump.StartsWith("%LOCALAPPDATA%\\CrashDumps\\", StringComparison.Ordinal)),
                $"result={inventory["result"]?.GetValue<string>()}; status={loss?["status"]?.GetValue<string>()}; exit={loss?["exitCode"]?.GetValue<string>() ?? "none"} expected {exitCodeText}; alive at end={aliveAtEnd}; hang acknowledged={hangAcknowledged}; elapsed={elapsed.TotalSeconds:0.0}s");
            check($"the {kind} target's artifact names the read in progress, its family, its node, and the recent reads",
                operation?["label"]?.GetValue<string>() is { Length: > 0 }
                    && loss?["family"]?.GetValue<string>() == (beforeStart ? "tree" : "frame-commands")
                    && operation["family"]?.GetValue<string>() == (beforeStart ? "tree" : "frame-commands")
                    && loss["node"]?.GetValue<string>() == (beforeStart ? "(fixture original selection)" : "Security Settings")
                    && operation["node"]?.GetValue<string>() == (beforeStart ? "(fixture original selection)" : "Security Settings")
                    && recent.Count is >= 0 and <= SecpolOperationLog.RingSize
                    && (beforeStart || recent.Count >= 1)
                    && recent.All(entry => entry?["label"]?.GetValue<string>() is { Length: > 0 } && entry["family"]?.GetValue<string>() is { Length: > 0 })
                    && loss["triggeringError"]?["type"]?.GetValue<string>() is { Length: > 0 },
                $"operation={operation?["label"]?.GetValue<string>()}; family={loss?["family"]?.GetValue<string>()}; node={loss?["node"]?.GetValue<string>()}; recent={recent.Count}");
            check($"the {kind} target stops the traversal, records restoration as impossible, and adds no path failure after the loss",
                restoration?["impossible"]?.GetValue<bool>() == true
                    && restoration["restored"]?.GetValue<bool>() == false
                    && restoration["attempted"]?.GetValue<bool>() == false
                    && restoration["failures"] is JsonArray { Count: 0 }
                    && inventory["nodesVisited"]?.GetValue<int>() == (beforeStart ? 0 : 1)
                    && failures.Count == 1
                    && failures[0]?["stage"]?.GetValue<string>() == "target-lost"
                    && failures.All(failure => failure?["stage"]?.GetValue<string>() == "target-lost"),
                $"failures={failures.ToJsonString()}; restoration={restoration?.ToJsonString()}; nodes visited={inventory["nodesVisited"]}");
            JsonObject? rootNode = (inventory["nodes"] as JsonArray)?.OfType<JsonObject>()
                .FirstOrDefault(node => node["pathLabel"]?.GetValue<string>() == "Security Settings");
            JsonObject? rootList = (rootNode?["resultLists"]?["lists"] as JsonArray)?.OfType<JsonObject>()
                .FirstOrDefault(entry => entry["control"]?["automationId"]?.GetValue<string>() == "FixtureResults");
            JsonArray rootRows = rootList?["rows"] as JsonArray ?? new JsonArray();
            bool rootRowsSettled = rootNode?["resultLists"]?["status"]?.GetValue<string>() == "captured"
                && rootNode?["resultLists"]?["contentSettlement"]?["status"]?.GetValue<string>() == "settled"
                && rootList?["rowCount"]?.GetValue<int>() == FixtureRowCount
                && rootRows.Count == FixtureRowCount
                && rootRows[0]?["name"]?.GetValue<string>() == "Fixture row 001"
                && rootRows[FixtureRowCount - 1]?["name"]?.GetValue<string>() == $"Fixture row {FixtureRowCount:D3}"
                && rootList?["cellValueCaptureStatus"]?.GetValue<string>() == "captured"
                && rootList?["truncated"]?.GetValue<bool>() == false;
            if (!beforeStart)
            {
                check($"the {kind} target's artifact proves settled nonempty root rows before the mid-traversal loss", rootRowsSettled,
                    $"root list={rootNode?["resultLists"]?["status"]?.GetValue<string>() ?? "missing"}; settlement={rootNode?["resultLists"]?["contentSettlement"]?["status"]?.GetValue<string>() ?? "missing"}; rows={rootRows.Count}; rowCount={rootList?["rowCount"]?.ToJsonString() ?? "missing"}; cell values={rootList?["cellValueCaptureStatus"]?.GetValue<string>() ?? "missing"}");
            }
            check($"the {kind} target's artifact records the console and oracle build identities before the loss", buildsRecorded,
                "consoleBuild or oracleBuild is missing a file version, size, hash, or write time");
            check($"the parent stops the {kind} child it started by its own process handle", child.ExitedAfterStop,
                "the child process was still running after the parent stopped it");
            section[kind] = inventory;
        }
        return section;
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

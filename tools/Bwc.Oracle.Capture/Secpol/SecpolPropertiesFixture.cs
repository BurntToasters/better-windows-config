// Properties fixture failure cases considered before implementation:
// - The console view root holds the result list as a direct child and, beside it, a pane that hosts web content with a visible table several levels down; a search that walks into sibling panes is truncated or counts that table as a second list, so the fixture has the same shape and the old search fails here.
// - A view whose only visible table is inside the hosted pane has no result list; the row action must be refused before it runs, and the hosted rows must never appear in an artifact.
// - Two visible direct lists, with only one holding the exact selected row, are ambiguous; the row action must be refused before it runs, so a lookup that accepts the single matching selection is wrong here.
// - The first fixture agreed with the code and not with the console: a MenuStrip, a sheet owned by the frame on the frame's thread, a preselected row and a foreground frame. Each is now the opposite, so a menu route, a frame-owner check, a required selection or a required foreground fails here.
// - A list control that answers WM_GETOBJECT itself hides the default Windows provider; the rows are a native SysListView32 whose accessibility is left to the system, and only its double-click notification opens a sheet.
// - A sheet that is not a #32770, is owned by something other than the frame or a MMCDataWindow, is unowned, or has no Properties in its title must be refused and never touched; the fixture, not the tool, closes it.
// - The sheet runs on its own thread under a hidden MMCDataWindow with no owner; Cancel counts come from the sheet's own button, never from the frame.
// - Target death with a sheet open needs a real second process killed only by the parent, with the sheet visible; the parent stops every child it started, by its own process handle.
// - The fixture cannot force the foreground; the not-foreground start returns it to the window that had it before the run, and the check fails rather than claims the case when no such window exists.
// - A start with no selected list row must survive the whole batch: the list must be repopulated empty by navigation, never preselected by the fixture.
// - Secrets in the sheet (edit, password, list item, unselected page) must stay out of every artifact, and wrong family, row or path must be refused before any default action runs.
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
    private const string FixtureName = "winforms-secpol-properties-default-action-v2";
    private const string RowCaption = "Minimum password length";
    private const string AutoEnrollmentCaption = "Certificate Services Client - Auto-Enrollment";
    private const int StartupTimeoutSeconds = 10;
    private const uint WmClose = 0x0010;
    private const int HostMaxSeconds = 120;
    private const int HostedDepth = 7;
    private const string HostedRowSentinel = "HOSTED_PANE_ROW_SENTINEL_DO_NOT_COUNT";
    private static readonly TimeSpan HostReadyTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LossExitWait = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LossTimeBound = TimeSpan.FromSeconds(90);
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

    private enum SheetKind
    {
        Normal,
        ForeignOwner,
        Unowned,
        WrongClass,
        NoPropertiesTitle,
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<IntPtr, Control> Sheets = new();

    private sealed record FixtureHandles(IntPtr Window, IntPtr View, IntPtr Tree, IntPtr List);

    private static class Native
    {
        internal const uint WmGetObject = 0x003D;
        internal const uint WmNotify = 0x004E;
        internal const uint WmReflect = 0x2000;
        internal const int NmDblClk = -3;
        internal const int NmReturn = -4;
        internal const int LvnItemActivate = -114;
        internal const int GwlpHwndParent = -8;

        [DllImport("user32.dll")]
        internal static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

        [DllImport("user32.dll")]
        internal static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("kernel32.dll")]
        internal static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        internal static extern IntPtr Send(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        internal static extern IntPtr SendItem(IntPtr hwnd, uint message, IntPtr wParam, ref LvItem item);

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        internal static extern IntPtr SendColumn(IntPtr hwnd, uint message, IntPtr wParam, ref LvColumn column);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClassExW", SetLastError = true)]
        internal static extern ushort RegisterClassEx(ref WndClassEx windowClass);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW", SetLastError = true)]
        internal static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        internal static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        internal static extern bool ShowWindow(IntPtr hwnd, int command);

        [DllImport("user32.dll")]
        internal static extern bool MoveWindow(IntPtr hwnd, int x, int y, int width, int height, bool repaint);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        internal static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW")]
        internal static extern IntPtr GetModuleHandle(string? name);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
        internal static extern IntPtr GetProcAddress(IntPtr module, string name);

        [DllImport("comctl32.dll")]
        internal static extern bool InitCommonControlsEx(ref InitCommonControls controls);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InitCommonControls
    {
        public uint Size;
        public uint Classes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size;
        public uint Style;
        public IntPtr WndProc;
        public int ClsExtra;
        public int WndExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public string? MenuName;
        public string ClassName;
        public IntPtr IconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LvItem
    {
        public uint Mask;
        public int Item;
        public int SubItem;
        public uint State;
        public uint StateMask;
        public IntPtr Text;
        public int TextMax;
        public int Image;
        public IntPtr Param;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LvColumn
    {
        public uint Mask;
        public int Format;
        public int Width;
        public IntPtr Text;
        public int TextMax;
        public int SubItem;
    }

    // A native SysListView32 whose accessibility is left to the system provider, like the console's result list.
    // Its activation notifications are what the row's default action produces.
    private sealed class NativeRows : Control
    {
        private const uint LvmGetItemCount = 0x1004;
        private const uint LvmDeleteAllItems = 0x1009;
        private const uint LvmGetNextItem = 0x100C;
        private const uint LvmSetItemState = 0x102B;
        private const uint LvmGetSelectedCount = 0x1032;
        private const uint LvmSetExtendedStyle = 0x1036;
        private const uint LvmInsertItem = 0x104D;
        private const uint LvmGetItemText = 0x1073;
        private const uint LvmSetItemText = 0x1074;
        private const uint LvmInsertColumn = 0x1061;
        private const uint LvsReport = 0x0001;
        private const uint LvsSingleSelect = 0x0004;
        private const uint LvsShowSelectionAlways = 0x0008;
        private const uint LvsExFullRowSelect = 0x0020;
        private const uint LvsExOneClickActivate = 0x0040;
        private const uint LvifText = 0x0001;
        private const uint LvisSelected = 0x0002;
        private const uint LvisFocused = 0x0001;
        private const int LvniSelected = 0x0002;
        private const int LvnItemChanged = -101;
        private const uint LviSelectedState = 0x0002;

        internal event Action? DefaultAction;

        internal event Action? ListCreated;

        internal event Action? RowSelected;

        internal IntPtr ListHandle { get; private set; }

        private IntPtr secondDirectListHandle;
        private readonly Panel hostedPane;

        // The view root of the console holds the result list as a direct child, and beside it a pane that hosts web content
        // with a table of its own, several levels down; that table is not a result list.
        internal NativeRows()
        {
            hostedPane = new Panel { Name = "FixtureHostedPane" };
            Panel inner = hostedPane;
            for (int level = 1; level < HostedDepth; level++)
            {
                var next = new Panel { Dock = DockStyle.Fill, Name = "FixtureHostedLevel" + level };
                inner.Controls.Add(next);
                inner = next;
            }
            var hostedList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, Name = "FixtureHostedTable" };
            hostedList.Columns.Add(new ColumnHeader { Text = "Hosted", Width = 300 });
            hostedList.Items.Add(new ListViewItem(HostedRowSentinel));
            hostedList.Items.Add(new ListViewItem(HostedRowSentinel + " 2"));
            inner.Controls.Add(hostedList);
            Controls.Add(hostedPane);
        }

        internal void SetNativeListVisible(bool visible)
        {
            if (ListHandle != IntPtr.Zero) Native.ShowWindow(ListHandle, visible ? 5 : 0);
        }

        internal void SetSecondDirectListVisible(bool visible)
        {
            if (visible && secondDirectListHandle == IntPtr.Zero) CreateSecondDirectList();
            if (secondDirectListHandle == IntPtr.Zero) return;
            if (visible)
            {
                Native.ShowWindow(secondDirectListHandle, 5);
            }
            else
            {
                Native.DestroyWindow(secondDirectListHandle);
                secondDirectListHandle = IntPtr.Zero;
            }
        }

        private void CreateSecondDirectList()
        {
            // A second result list is a real direct child of the view root, unlike the hosted table.
            secondDirectListHandle = Native.CreateWindowEx(0x200, "SysListView32", string.Empty,
                0x40000000 | 0x00010000 | LvsReport | LvsSingleSelect | LvsShowSelectionAlways,
                0, 0, 320, 100, Handle, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
            if (secondDirectListHandle == IntPtr.Zero)
                throw new InvalidOperationException($"the second direct list could not be created (win32 error {Marshal.GetLastWin32Error()})");
            Native.Send(secondDirectListHandle, LvmSetExtendedStyle, IntPtr.Zero, new IntPtr(LvsExFullRowSelect));
            AddColumnTo(secondDirectListHandle, 0, "Second list", 220);
            AddRowTo(secondDirectListHandle, "Second direct list row", "Not the selected result");
        }


        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            var controls = new InitCommonControls { Size = (uint)Marshal.SizeOf<InitCommonControls>(), Classes = 0x0001 };
            Native.InitCommonControlsEx(ref controls);
            // A WinForms-created list is a WindowsForms10 superclass with its own provider; the console's list is a plain SysListView32.
            ListHandle = Native.CreateWindowEx(0x200, "SysListView32", string.Empty,
                0x40000000 | 0x10000000 | 0x00010000 | LvsReport | LvsSingleSelect | LvsShowSelectionAlways,
                0, 0, Width, Height, Handle, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
            if (ListHandle == IntPtr.Zero)
                throw new InvalidOperationException($"the native list could not be created (win32 error {Marshal.GetLastWin32Error()})");
            // Without an activation style the system provider offers no Invoke on rows; the console's rows have one.
            Native.Send(ListHandle, LvmSetExtendedStyle, IntPtr.Zero, new IntPtr(LvsExFullRowSelect | LvsExOneClickActivate));
            ListCreated?.Invoke();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            int listHeight = Height * 2 / 3;
            hostedPane.SetBounds(0, listHeight, Width, Height - listHeight);
            if (ListHandle != IntPtr.Zero) Native.MoveWindow(ListHandle, 0, 0, Width, listHeight, true);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WmNotify && ListHandle != IntPtr.Zero && Marshal.ReadIntPtr(m.LParam) == ListHandle)
            {
                int code = Marshal.ReadInt32(m.LParam, IntPtr.Size * 2);
                if (code is Native.NmDblClk or Native.LvnItemActivate or Native.NmReturn) DefaultAction?.Invoke();
                else if (code == LvnItemChanged && (Marshal.ReadInt32(m.LParam, IntPtr.Size * 3 + 8) & (int)LviSelectedState) != 0) RowSelected?.Invoke();
            }
            base.WndProc(ref m);
        }

        internal int Count => Native.Send(ListHandle, LvmGetItemCount, IntPtr.Zero, IntPtr.Zero).ToInt32();

        internal int SelectedCount => Native.Send(ListHandle, LvmGetSelectedCount, IntPtr.Zero, IntPtr.Zero).ToInt32();

        internal int SelectedIndex => Native.Send(ListHandle, LvmGetNextItem, new IntPtr(-1), new IntPtr(LvniSelected)).ToInt32();

        internal void AddColumn(int index, string title, int width) => AddColumnTo(ListHandle, index, title, width);

        private static void AddColumnTo(IntPtr handle, int index, string title, int width)
        {
            IntPtr text = Marshal.StringToHGlobalUni(title);
            try
            {
                var column = new LvColumn { Mask = 0x0001 | 0x0002 | 0x0004, Format = 0, Width = width, Text = text, SubItem = index };
                Native.SendColumn(handle, LvmInsertColumn, new IntPtr(index), ref column);
            }
            finally
            {
                Marshal.FreeHGlobal(text);
            }
        }

        internal void ClearRows() => Native.Send(ListHandle, LvmDeleteAllItems, IntPtr.Zero, IntPtr.Zero);

        internal void AddRow(string first, string second) => AddRowTo(ListHandle, first, second);

        private static void AddRowTo(IntPtr handle, string first, string second)
        {
            int index = Native.Send(handle, LvmGetItemCount, IntPtr.Zero, IntPtr.Zero).ToInt32();
            IntPtr firstText = Marshal.StringToHGlobalUni(first);
            IntPtr secondText = Marshal.StringToHGlobalUni(second);
            try
            {
                var item = new LvItem { Mask = LvifText, Item = index, SubItem = 0, Text = firstText };
                Native.SendItem(handle, LvmInsertItem, IntPtr.Zero, ref item);
                var cell = new LvItem { Mask = LvifText, Item = index, SubItem = 1, Text = secondText };
                Native.SendItem(handle, LvmSetItemText, new IntPtr(index), ref cell);
            }
            finally
            {
                Marshal.FreeHGlobal(firstText);
                Marshal.FreeHGlobal(secondText);
            }
        }

        internal void SelectRow(int index)
        {
            var item = new LvItem { State = LvisSelected | LvisFocused, StateMask = LvisSelected | LvisFocused };
            Native.SendItem(ListHandle, LvmSetItemState, new IntPtr(index), ref item);
        }

        internal void ClearSelection()
        {
            var item = new LvItem { State = 0, StateMask = LvisSelected };
            Native.SendItem(ListHandle, LvmSetItemState, new IntPtr(-1), ref item);
        }

        internal string TextOf(int index, int column)
        {
            IntPtr buffer = Marshal.AllocHGlobal(1024);
            try
            {
                var item = new LvItem { SubItem = column, Text = buffer, TextMax = 512 };
                int length = Native.SendItem(ListHandle, LvmGetItemText, new IntPtr(index), ref item).ToInt32();
                return Marshal.PtrToStringUni(buffer, Math.Max(0, length)) ?? string.Empty;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    // Windows classes created on the thread that owns the hidden owner windows; registered once per process.
    private static class HiddenOwners
    {
        private static readonly HashSet<string> Registered = new(StringComparer.Ordinal);
        private static readonly object Gate = new();

        internal static string EnsureClass(string className)
        {
            lock (Gate)
            {
                if (Registered.Add(className))
                {
                    IntPtr defaultProcedure = Native.GetProcAddress(Native.GetModuleHandle("user32.dll"), "DefWindowProcW");
                    var windowClass = new WndClassEx
                    {
                        Size = (uint)Marshal.SizeOf<WndClassEx>(),
                        WndProc = defaultProcedure,
                        Instance = Native.GetModuleHandle(null),
                        ClassName = className,
                    };
                    if (Native.RegisterClassEx(ref windowClass) == 0)
                        throw new InvalidOperationException($"the hidden owner class '{className}' could not be registered (win32 error {Marshal.GetLastWin32Error()})");
                }
            }
            return className;
        }

        internal static IntPtr Create(string className)
        {
            EnsureClass(className);
            IntPtr hwnd = Native.CreateWindowEx(0, className, string.Empty, 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
                throw new InvalidOperationException($"the hidden owner window '{className}' could not be created (win32 error {Marshal.GetLastWin32Error()})");
            return hwnd;
        }
    }

    // WinForms registers its own superclass for every window class it creates, so a real #32770 is created natively
    // and the sheet's controls are children of it.
    private sealed class SheetContent : Panel
    {
        private readonly IntPtr dialog;

        internal SheetContent(IntPtr dialog, string rowCaption, string currentValue, Action onCancel)
        {
            this.dialog = dialog;
            Name = "FixtureSheetContent";
            Size = new System.Drawing.Size(560, 360);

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
                Native.DestroyWindow(this.dialog);
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(new Button { Name = "FixtureOk", Text = "OK", Enabled = false, AutoSize = true });
            buttons.Controls.Add(new Button { Name = "FixtureApply", Text = "Apply", Enabled = false, AutoSize = true });
            Controls.Add(tabs);
            Controls.Add(buttons);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.Parent = dialog;
                parameters.Style = unchecked((int)(0x40000000 | 0x10000000));
                parameters.X = 0;
                parameters.Y = 0;
                parameters.Width = 560;
                parameters.Height = 360;
                return parameters;
            }
        }
    }

    // The sheet is created, owned and pumped on a thread of its own, under a hidden owner window that is not the frame.
    private static void OpenSheet(string caption, string currentValue, SheetKind kind, System.Drawing.Point location, Action onCancel, Action<int> sheetThread)
    {
        var thread = new Thread(() =>
        {
            IntPtr owner = IntPtr.Zero;
            IntPtr dialog = IntPtr.Zero;
            try
            {
                sheetThread(Environment.CurrentManagedThreadId);
                if (kind != SheetKind.Unowned) owner = HiddenOwners.Create(kind == SheetKind.ForeignOwner ? "BwcFixtureForeignOwner" : "MMCDataWindow");
                string title = kind == SheetKind.NoPropertiesTitle ? caption + " Sheet" : caption + " Properties";
                string dialogClass = kind == SheetKind.WrongClass ? HiddenOwners.EnsureClass("BwcFixtureNotDialog") : "#32770";
                dialog = Native.CreateWindowEx(0x00000001, dialogClass, title, 0x80000000 | 0x00C00000 | 0x00080000 | 0x10000000,
                    location.X, location.Y, 580, 420, owner, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
                if (dialog == IntPtr.Zero)
                    throw new InvalidOperationException($"the sheet window could not be created (win32 error {Marshal.GetLastWin32Error()})");
                using var content = new SheetContent(dialog, caption, currentValue, onCancel);
                content.CreateControl();
                Sheets[dialog] = content;
                Native.ShowWindow(dialog, 5);
                using var watch = new System.Windows.Forms.Timer { Interval = 40 };
                watch.Tick += (_, _) =>
                {
                    if (!Win32Ext.IsWindow(dialog)) Application.ExitThread();
                };
                watch.Start();
                Application.Run();
            }
            finally
            {
                Sheets.TryRemove(dialog, out _);
                if (dialog != IntPtr.Zero && Win32Ext.IsWindow(dialog)) Native.DestroyWindow(dialog);
                if (owner != IntPtr.Zero) Native.DestroyWindow(owner);
            }
        })
        {
            IsBackground = true,
            Name = "Bwc Secpol properties fixture sheet",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private sealed class FixtureForm : Form
    {
        protected override bool ShowWithoutActivation => true;

        private readonly TreeView tree;
        private readonly NativeRows list;
        private readonly NativeRows view;
        private int propertiesInvocations;
        private int cancelInvocations;
        private int actionToolbarClicks;
        private volatile string lastInvokedRow = string.Empty;
        private volatile int lastSheetThread;
        private volatile SheetKind nextSheet = SheetKind.Normal;
        private bool sheetOnSelectArmed;

        internal FixtureForm()
        {
            Text = "Security Policy Fixture";
            StartPosition = FormStartPosition.Manual;
            Location = new System.Drawing.Point(40, 40);
            Size = new System.Drawing.Size(1000, 680);
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            ShowInTaskbar = false;

            list = new NativeRows { Dock = DockStyle.Fill, Name = "FixturePolicyView" };
            list.DefaultAction += OpenSheetForSelectedRow;
            // The console's Action item is a toolbar button, not a menu bar entry; clicking it here would count as a menu route.
            var toolbar = new ToolStrip { Name = "FixtureToolbar", Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden };
            var action = new ToolStripButton("Action") { Name = "FixtureActionItem" };
            action.Click += (_, _) => Interlocked.Increment(ref actionToolbarClicks);
            toolbar.Items.Add(action);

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

            view = list;
            split.Panel1.Controls.Add(tree);
            split.Panel2.Controls.Add(view);
            Controls.Add(split);
            Controls.Add(toolbar);
            list.ListCreated += () =>
            {
                list.AddColumn(0, "Policy", 360);
                list.AddColumn(1, "Current value", 240);
                ShowRowsForNode(tree.SelectedNode);
            };
            // A synthetic host in another process cannot honour a cross-process Invoke on the system list, so it opens its
            // sheet a moment after its first row selection, as the console does after the default action.
            list.RowSelected += () =>
            {
                if (!sheetOnSelectArmed) return;
                sheetOnSelectArmed = false;
                var delay = new System.Windows.Forms.Timer { Interval = 1200 };
                delay.Tick += (_, _) =>
                {
                    delay.Stop();
                    delay.Dispose();
                    OpenSheetForSelectedRow();
                };
                delay.Start();
            };
        }

        internal FixtureHandles ReadHandles() => new(Handle, view.Handle, tree.Handle, list.ListHandle);
        internal int PropertiesInvocations => Volatile.Read(ref propertiesInvocations);
        internal int CancelInvocations => Volatile.Read(ref cancelInvocations);
        internal int ActionToolbarClicks => Volatile.Read(ref actionToolbarClicks);
        internal string LastInvokedRow => lastInvokedRow;
        internal int LastSheetThread => lastSheetThread;
        internal int SelectedRowCount => (int)Invoke(new Func<int>(() => list.SelectedCount));
        internal string SelectedTreeNodeName => (string)Invoke(new Func<string>(() => tree.SelectedNode?.Text ?? string.Empty));

        internal void SetNextSheet(SheetKind kind) => nextSheet = kind;

        internal void ArmSheetOnSelect() => sheetOnSelectArmed = true;

        private void OpenSheetForSelectedRow()
        {
            int index = list.SelectedIndex;
            if (index < 0) return;
            string caption = list.TextOf(index, 0);
            string currentValue = list.TextOf(index, 1);
            Interlocked.Increment(ref propertiesInvocations);
            lastInvokedRow = caption;
            SheetKind kind = nextSheet;
            nextSheet = SheetKind.Normal;
            OpenSheet(caption, currentValue, kind, new System.Drawing.Point(Right + 12, Top + 24),
                () => Interlocked.Increment(ref cancelInvocations), id => lastSheetThread = id);
        }

        private void ShowRowsForNode(TreeNode? node)
        {
            list.ClearRows();
            if (node is not null && RowsByNode.TryGetValue(node.Name, out (string Caption, string Value)[]? nodeRows))
            {
                foreach ((string caption, string value) in nodeRows)
                    list.AddRow(caption, value);
            }
        }

        internal void SelectFirstRow() => Invoke(new Action(() =>
        {
            if (list.Count > 0) list.SelectRow(0);
        }));

        internal void ClearRowSelection() => Invoke(new Action(list.ClearSelection));

        internal void SetListVisible(bool visible) => Invoke(new Action(() => list.SetNativeListVisible(visible)));

        internal void SetSecondDirectListVisible(bool visible) => Invoke(new Action(() => list.SetSecondDirectListVisible(visible)));

        internal bool ActivateFrame(IntPtr previousForeground)
        {
            uint currentThread = Native.GetCurrentThreadId();
            uint previousThread = previousForeground == IntPtr.Zero
                ? 0
                : Win32.GetWindowThreadProcessId(previousForeground, out _);
            bool attached = previousThread != 0 && Native.AttachThreadInput(currentThread, previousThread, true);
            try
            {
                Native.SetForegroundWindow(Handle);
                Activate();
                return DriverNative.GetForegroundWindow() == Handle;
            }
            finally
            {
                if (attached) Native.AttachThreadInput(currentThread, previousThread, false);
            }
        }

        internal bool ActivateTreeForUia(IntPtr previousForeground)
        {
            bool foregroundSet = ActivateFrame(previousForeground);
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
    }

    // Hidden child mode of this executable: shows only the synthetic fixture frame for a parent that observes it from another process.
    internal static int RunHost(int parentPid, int maxSeconds)
    {
        if (SessionGuards.IsElevated())
        {
            Console.Error.WriteLine("secpol properties fixture host: refused; it must run in a standard-integrity shell");
            return 2;
        }

        Process parent;
        try
        {
            parent = Process.GetProcessById(parentPid);
        }
        catch (ArgumentException)
        {
            Console.Error.WriteLine("secpol properties fixture host: refused; the parent process is not running");
            return 3;
        }

        using (parent)
        {
            var uiThread = new Thread(() =>
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var fixtureForm = new FixtureForm();
                fixtureForm.ArmSheetOnSelect();
                fixtureForm.Shown += (_, _) =>
                {
                    FixtureHandles handles = fixtureForm.ReadHandles();
                    Console.Out.WriteLine($"READY {handles.Window} {handles.View} {handles.Tree} {handles.List}");
                };
                Application.Run(fixtureForm);
            })
            {
                Name = "Bwc Secpol properties fixture host UI",
            };
            uiThread.SetApartmentState(ApartmentState.STA);
            uiThread.Start();

            new Thread(() =>
            {
                bool parentExited = parent.WaitForExit(TimeSpan.FromSeconds(maxSeconds));
                Environment.Exit(parentExited ? 4 : 5);
            })
            {
                IsBackground = true,
                Name = "Bwc Secpol properties fixture host lifetime",
            }.Start();

            uiThread.Join();
            return 0;
        }
    }

    private sealed class HostChild : IDisposable
    {
        private HostChild(Process process, FixtureHandles handles)
        {
            Process = process;
            Handles = handles;
        }

        internal Process Process { get; }

        internal FixtureHandles Handles { get; }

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
                "secpol", "properties-fixture-host", "--parent", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--max-seconds", maxSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            })
                info.ArgumentList.Add(argument);

            Process process = Process.Start(info) ?? throw new InvalidOperationException("the fixture host process did not start");
            try
            {
                Task<string?> read = Task.Run(() => process.StandardOutput.ReadLine());
                string? ready = read.Wait(HostReadyTimeout) ? read.Result : null;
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

        internal void Kill() => StopProcess(Process);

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
            throw new InvalidOperationException("fixture-e2e must run from a standard-integrity shell so its fixture window remains normal-integrity");

        using var ready = new ManualResetEventSlim();
        using var exited = new ManualResetEventSlim();
        FixtureForm? form = null;
        FixtureHandles? handles = null;
        Exception? uiThreadFailure = null;
        bool windowClosed = false;
        bool fixtureForegroundReady = false;
        int frameThread = 0;
        IntPtr originalForeground = DriverNative.GetForegroundWindow();
        var uiThread = new Thread(() =>
        {
            try
            {
                frameThread = Environment.CurrentManagedThreadId;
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
        JsonObject? notForegroundProperties = null;
        JsonObject? globalFileProperties = null;
        JsonObject? globalRegistryProperties = null;
        JsonObject? globalWrongPath = null;
        JsonObject? globalWrongRow = null;
        JsonObject? autoEnrollmentProperties = null;
        JsonObject? autoEnrollmentWrongPath = null;
        JsonObject? autoEnrollmentWrongCase = null;
        JsonObject? propertiesBatch = null;
        JsonObject? propertiesBatchNoRow = null;
        JsonObject? twoVisibleLists = null;
        JsonObject? routeCheckWithRow = null;
        JsonObject? routeCheckNoRow = null;
        JsonObject? lossSingle = null;
        JsonObject? lossBatch = null;
        JsonObject? initialSelectionDiagnostics = null;
        var decoys = new JsonObject();
        string output = Path.Combine(repo.Root, "artifacts", "oracle", "secpol", "fixture-e2e", "secpol-properties-fixture.json");
        string batchOutput = Path.Combine(repo.Root, "artifacts", "oracle", "secpol", "fixture-e2e", "secpol-properties-batch-fixture.json");
        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(StartupTimeoutSeconds)))
                throw new TimeoutException($"fixture window did not become ready within {StartupTimeoutSeconds} seconds");
            if (uiThreadFailure is not null) throw new InvalidOperationException("fixture UI thread failed to start", uiThreadFailure);
            if (handles is null || form is null) throw new InvalidOperationException("fixture did not publish its Win32 handles");
            if (!fixtureForegroundReady) throw new InvalidOperationException("fixture could not focus its synthetic tree for the reversible foreground-restoration check");
            FixtureForm frame = form;
            form.SelectFirstRow();

            JsonObject consoleBuild = SecpolBuildIdentity.ConsoleBuild();
            JsonObject oracleBuild = SecpolBuildIdentity.OracleBuild();
            var log = new SecpolOperationLog();
            using IDisposable logScope = log.Install();
            Process process = Process.GetCurrentProcess();
            using var health = new SecpolTargetHealth(process.Id, handles.Window, Path.GetFileName(Environment.ProcessPath) ?? "Bwc.Oracle.Capture.exe");
            var guard = new SecpolTargetGuard(health, log);
            SecpolProperties.Target target = MakeTarget(process, handles, guard, consoleBuild, oracleBuild);
            AutomationElement main = target.MainWindow;

            bool BuildsRecorded(JsonObject result) =>
                result["consoleBuild"] is JsonObject console
                && SecpolBuildIdentity.ConsoleFiles.All(file => console[file]?["status"]?.GetValue<string>() is "present" or "missing")
                && console[SecpolBuildIdentity.ConsoleImageName]?["sha256"]?.GetValue<string>() is { Length: 64 }
                && result["oracleBuild"]?["sha256"]?.GetValue<string>() is { Length: 64 }
                && result["oracleBuild"]?["version"]?.GetValue<string>() is { Length: > 0 };
            bool EnsureForeground() => DriverNative.GetForegroundWindow() == handles.Window
                || (bool)frame.Invoke(new Func<bool>(() => frame.ActivateFrame(DriverNative.GetForegroundWindow())));
            string? Restoration(JsonObject result, string key) => result["restoration"]?[key]?.ToJsonString();
            bool Restored(JsonObject result) => result["restoration"]?["restored"]?.GetValue<bool>() == true;
            bool Invoked(JsonObject result) => result["safety"]?["rowDefaultActionInvoked"]?.GetValue<bool>() == true;

            initialSelectionDiagnostics = ReadSelectionDiagnostics(target.Tree, "User Rights Assignment");
            Console.WriteLine($"fixture-e2e: initial tree selection={initialSelectionDiagnostics.ToJsonString()}");

            bool noMenuBar = ProbeUia.OfType(main, ControlType.MenuBar, TreeScope.Descendants).All(bar => ProbeUia.NameOf(bar) == "System Menu Bar")
                && !ProbeUia.OfType(main, ControlType.MenuItem, TreeScope.Descendants).Any(item => ProbeUia.NameOf(item) == "Action");
            bool toolbarAction = ProbeUia.OfType(main, ControlType.ToolBar, TreeScope.Descendants).Count > 0
                && ProbeUia.OfType(main, ControlType.Button, TreeScope.Descendants).Any(button => ProbeUia.NameOf(button) == "Action");
            Check("the fixture frame has no menu bar and exposes Action as a toolbar item, like the console frame", noMenuBar && toolbarAction,
                $"menuBar={!noMenuBar}; toolbarAction={toolbarAction}");

            // Batch A: the fixture is the foreground window and a list row is selected.
            int batchPropertiesBefore = form.PropertiesInvocations;
            int batchCancelsBefore = form.CancelInvocations;
            bool startedForeground = DriverNative.GetForegroundWindow() == handles.Window;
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
            Check("Properties batch starts on a different branch, captures multiple exact rows through each row's default action, and restores tree/row/focus",
                batchStartsAwayFromTargets && capturedBatchRows.Count >= 2 && batchFamilyDiversity >= 2 && batchRowsRestored && batchExpansionsRestored,
                $"initialBranch={initialBatchPath?.LastOrDefault()?.GetValue<string>()}; capturedRows={capturedBatchRows.Count}; families={batchFamilyDiversity}; expansionRestoration={batchExpansionsRestored}; restoration={propertiesBatch["restoration"]?["restored"]?.GetValue<bool>()}");
            Check("a batch that starts in the foreground with a selected row restores focus and says so",
                startedForeground
                    && propertiesBatch["initialState"]?["rowSelection"]?.GetValue<string>() == "one"
                    && propertiesBatch["restoration"]?["consoleForegroundAtStart"]?.GetValue<bool>() == true
                    && propertiesBatch["restoration"]?["focusRestored"]?.GetValue<bool>() == true
                    && propertiesBatch["restoration"]?["focusRestoration"]?.GetValue<string>() == "restored",
                $"startedForeground={startedForeground}; rowSelection={propertiesBatch["initialState"]?["rowSelection"]}; focus={Restoration(propertiesBatch, "focusRestoration")}");
            int batchPropertyInvokes = propertiesBatch["safety"]?["rowDefaultActionInvocations"]?.GetValue<int>() ?? 0;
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
            Check("batch uses only one default action and Cancel per captured sheet, with no edit, key or mouse action",
                batchPropertyInvokes == capturedBatchRows.Count && batchCancelInvokes == capturedBatchRows.Count
                    && form.PropertiesInvocations - batchPropertiesBefore == batchPropertyInvokes
                    && form.CancelInvocations - batchCancelsBefore == batchCancelInvokes
                    && form.ActionToolbarClicks == 0
                    && propertiesBatch["safety"]?["securityStateChanged"]?.GetValue<bool>() == false
                    && propertiesBatch["safety"]?["keyboardOrMouseInputSent"]?.GetValue<bool>() == false
                    && propertiesBatch["safety"]?["otherButtonsOrMenusInvoked"]?.GetValue<bool>() == false
                    && propertiesBatch["safety"]?["editValuesRead"]?.GetValue<bool>() == false
                    && propertiesBatch["safety"]?["passwordValuesRead"]?.GetValue<bool>() == false
                    && !propertiesBatch.ToJsonString().Contains("EDIT_SECRET_SENTINEL_DO_NOT_CAPTURE", StringComparison.Ordinal)
                    && !propertiesBatch.ToJsonString().Contains("PASSWORD_SECRET_SENTINEL_DO_NOT_CAPTURE", StringComparison.Ordinal)
                    && !propertiesBatch.ToJsonString().Contains("LISTITEM_SECRET_SENTINEL_DO_NOT_CAPTURE", StringComparison.Ordinal),
                $"captured={capturedBatchRows.Count}; defaultActions={batchPropertyInvokes}; cancel={batchCancelInvokes}; toolbarClicks={form.ActionToolbarClicks}");
            JsonObject? batchTiming = propertiesBatch["timing"] as JsonObject;
            Check("batch records the time of every row, its total and its slowest row, and the builds it ran against",
                batchTiming?["rowsTimed"]?.GetValue<int>() == propertiesBatch["rowsAttempted"]?.GetValue<int>()
                    && batchTiming?["totalMilliseconds"]?.GetValue<double>() > 0
                    && batchTiming?["slowestRowMilliseconds"]?.GetValue<double>() > 0
                    && batchTiming?["slowestRow"]?.GetValue<string>() is { Length: > 0 }
                    && batchRows.OfType<JsonObject>().Where(row => row["propertiesObservation"] is not null).All(row => row["elapsedMilliseconds"] is not null)
                    && BuildsRecorded(propertiesBatch),
                $"timing={batchTiming?.ToJsonString()}");
            Console.WriteLine($"fixture-e2e: batch timing rows={batchTiming?["rowsTimed"]} total={batchTiming?["totalMilliseconds"]} ms mean={batchTiming?["meanRowMilliseconds"]} ms slowest={batchTiming?["slowestRowMilliseconds"]} ms");
            // The view has the console's shape: the result list is a direct child of the view root, and a pane beside it hosts another visible table.
            DateTime shapeDeadline = DateTime.UtcNow.AddSeconds(30);
            List<AutomationElement> directLists = SecpolInventory.FindViewRootLists(target.ViewRoot, shapeDeadline).Matches
                .Where(list => !list.Current.IsOffscreen).ToList();
            List<AutomationElement> everyVisibleTable = new[] { ControlType.List, ControlType.DataGrid, ControlType.Table }
                .SelectMany(type => ProbeUia.OfType(target.ViewRoot, type, TreeScope.Descendants))
                .Where(list => !list.Current.IsOffscreen)
                .ToList();
            AutomationElement? hostedTable = everyVisibleTable.FirstOrDefault(list => !directLists.Any(direct => direct.Equals(list)));
            int hostedDepth = 0;
            for (AutomationElement? up = hostedTable; up is not null && !up.Equals(target.ViewRoot) && hostedDepth < 64; up = TreeWalker.RawViewWalker.GetParent(up))
                hostedDepth++;
            bool hostedRowsExist = hostedTable is not null
                && ProbeUia.OfType(hostedTable, ControlType.DataItem, TreeScope.Descendants).Count + ProbeUia.OfType(hostedTable, ControlType.ListItem, TreeScope.Descendants).Count >= 2;
            Check("the view has the console's shape: one direct-child result list and a visible table hosted at least six levels deep",
                directLists.Count == 1 && hostedTable is not null && hostedDepth >= 6 && hostedRowsExist,
                $"directLists={directLists.Count}; visibleTables={everyVisibleTable.Count}; hostedDepth={hostedDepth}; hostedRows={hostedRowsExist}");
            Check("a visible list inside the hosted pane is neither searched nor counted",
                directLists.Count == 1
                    && !propertiesBatch.ToJsonString().Contains(HostedRowSentinel, StringComparison.Ordinal)
                    && propertiesBatch["initialListObservation"]?["status"]?.GetValue<string>() == "observed"
                    && propertiesBatch["initialListObservation"]?["uiaRowCount"]?.GetValue<int>() == 2
                    && propertiesBatch["initialListObservation"]?["listClass"]?.GetValue<string>() == "SysListView32"
                    && !propertiesBatch.ToJsonString().Contains("multiple-visible-policy-lists", StringComparison.Ordinal)
                    && !propertiesBatch.ToJsonString().Contains("visible-list-search-truncated", StringComparison.Ordinal)
                    && capturedBatchRows.Count > 0,
                $"initialListObservation={propertiesBatch["initialListObservation"]?.ToJsonString()}; captured={capturedBatchRows.Count}");
            Directory.CreateDirectory(Path.GetDirectoryName(batchOutput)!);
            string batchTemp = batchOutput + ".tmp";
            File.WriteAllText(batchTemp, SecpolRedactor.RedactJson(propertiesBatch.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })) + Environment.NewLine);
            File.Move(batchTemp, batchOutput, overwrite: true);
            Console.WriteLine($"fixture-e2e: artifact {batchOutput}");

            // Batch B: the fixture is not the foreground window and no list row is selected.
            bool backgroundForBatch = false;
            bool noRowSelectedAtStart = SelectFixturePolicyRow(target, "User Rights Assignment", "Access this computer from the network");
            form.ClearRowSelection();
            noRowSelectedAtStart &= form.SelectedRowCount == 0 && form.SelectedTreeNodeName == "User Rights Assignment";
            backgroundForBatch = MakeBackground(originalForeground, handles.Window);
            int batchNoRowPropertiesBefore = form.PropertiesInvocations;
            propertiesBatchNoRow = SecpolProperties.CaptureBatchFixture(target);
            List<JsonObject> capturedNoRowRows = (propertiesBatchNoRow["rows"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(row => row["status"]?.GetValue<string>() == "captured")
                .ToList();
            Check("a batch that starts with no selected list row and with the console in the background runs and restores no selected row, and says focus was not applicable",
                backgroundForBatch && noRowSelectedAtStart
                    && propertiesBatchNoRow["initialState"]?["rowSelection"]?.GetValue<string>() == "none"
                    && propertiesBatchNoRow["initialState"]?["consoleForegroundAtStart"]?.GetValue<bool>() == false
                    && capturedNoRowRows.Count == capturedBatchRows.Count
                    && propertiesBatchNoRow["restoration"]?["restored"]?.GetValue<bool>() == true
                    && propertiesBatchNoRow["restoration"]?["rowSelectionRestored"]?.GetValue<bool>() == true
                    && propertiesBatchNoRow["restoration"]?["rowSelectionAtStart"]?.GetValue<string>() == "none"
                    && propertiesBatchNoRow["restoration"]?["focusRestored"] is null
                    && propertiesBatchNoRow["restoration"]?["focusRestoration"]?.GetValue<string>() == "not-applicable-console-was-not-foreground"
                    && form.SelectedRowCount == 0
                    && form.SelectedTreeNodeName == "User Rights Assignment"
                    && form.PropertiesInvocations - batchNoRowPropertiesBefore == capturedNoRowRows.Count,
                $"background={backgroundForBatch}; noRowAtStart={noRowSelectedAtStart}; captured={capturedNoRowRows.Count}/{capturedBatchRows.Count}; restoration={propertiesBatchNoRow["restoration"]?.ToJsonString()}; selectedAfter={form.SelectedRowCount}");
            JsonObject? noRowTiming = propertiesBatchNoRow["timing"] as JsonObject;
            Console.WriteLine($"fixture-e2e: no-row batch timing rows={noRowTiming?["rowsTimed"]} total={noRowTiming?["totalMilliseconds"]} ms mean={noRowTiming?["meanRowMilliseconds"]} ms slowest={noRowTiming?["slowestRowMilliseconds"]} ms");

            bool passwordRowSelected = SelectFixturePolicyRow(target, "Password Policy", RowCaption);
            Check("selected-row observer setup uses exact synthetic tree and row identity after the batch", passwordRowSelected,
                "could not select the unique Password Policy row with UIA SelectionItemPattern");

            wrongFamily = SecpolProperties.CaptureFixture(target, "lockout", RowCaption);
            Check("wrong family is refused before the row's default action",
                wrongFamily["result"]?.GetValue<string>() == "partial"
                    && Restored(wrongFamily)
                    && !Invoked(wrongFamily)
                    && HasFailure(wrongFamily, "family-scope"),
                "wrong family did not fail closed without changing selection or opening Properties");

            wrongRow = SecpolProperties.CaptureFixture(target, "password", "Unrequested row");
            Check("wrong exact row is refused before the row's default action",
                wrongRow["result"]?.GetValue<string>() == "partial"
                    && Restored(wrongRow)
                    && !Invoked(wrongRow)
                    && HasFailure(wrongRow, "named-row-identity"),
                "wrong row did not fail closed without changing selection or opening Properties");

            // Decoy sheets: the tool must refuse each one and never invoke anything in it.
            foreach ((string name, SheetKind kind) in new[]
            {
                ("owned by a window that is not the frame or an MMCDataWindow", SheetKind.ForeignOwner),
                ("without an owner", SheetKind.Unowned),
                ("not of class #32770", SheetKind.WrongClass),
                ("without Properties in its title", SheetKind.NoPropertiesTitle),
            })
            {
                bool selectedForDecoy = SelectFixturePolicyRow(target, "Password Policy", RowCaption);
                int cancelsBeforeDecoy = form.CancelInvocations;
                frame.SetNextSheet(kind);
                JsonObject decoy = SecpolProperties.CaptureFixture(target, "password", RowCaption);
                bool decoyStillOpen = ProbeWindows.Dialogs(process.Id, handles.Window).Count == 1;
                bool closed = CloseSheets(process.Id, handles.Window);
                decoys[kind.ToString()] = decoy;
                Check($"a sheet {name} is refused and never touched",
                    selectedForDecoy && decoyStillOpen && closed
                        && HasFailure(decoy, "properties-dialog-identity")
                        && decoy["safety"]?["cancelButtonInvoked"]?.GetValue<bool>() == false
                        && decoy["propertiesDialog"] is null
                        && form.CancelInvocations == cancelsBeforeDecoy
                        && decoy["result"]?.GetValue<string>() == "partial",
                    $"selected={selectedForDecoy}; invocations={form.PropertiesInvocations}; stillOpen={decoyStillOpen}; closedByFixture={closed}; cancels={form.CancelInvocations - cancelsBeforeDecoy}; failures={decoy["failures"]?.ToJsonString()}");
            }

            // The foreground single-sheet case: the console is in the foreground and its focus is snapshotted and restored.
            bool selectedForForeground = SelectFixturePolicyRow(target, "Password Policy", RowCaption);
            bool foregroundForSingle = EnsureForeground();
            int singlePropertiesBefore = form.PropertiesInvocations;
            int singleCancelsBefore = form.CancelInvocations;
            properties = SecpolProperties.CaptureFixture(target, "password", RowCaption);
            Check("exact selected password policy row Properties sheet is opened through its default action, observed, then Cancelled",
                selectedForForeground && foregroundForSingle
                    && properties["result"]?.GetValue<string>() == "captured"
                    && Restored(properties)
                    && properties["restoration"]?["propertyDialogClosedByCancel"]?.GetValue<bool>() == true
                    && properties["restoration"]?["consoleForegroundAtStart"]?.GetValue<bool>() == true
                    && properties["restoration"]?["focusRestoration"]?.GetValue<string>() == "restored"
                    && BuildsRecorded(properties),
                $"result={properties["result"]?.GetValue<string>()}; restoration={properties["restoration"]?.ToJsonString()}; failures={properties["failures"]?.ToJsonString()}");

            JsonObject? sheetWindow = properties["propertiesDialog"]?["window"] as JsonObject;
            Check("the sheet identity is a #32770 on its own thread owned by a hidden MMCDataWindow, not by the frame, and records its class, title and owner",
                sheetWindow?["class"]?.GetValue<string>() == "#32770"
                    && sheetWindow["ownerClass"]?.GetValue<string>() == "MMCDataWindow"
                    && sheetWindow["ownerRelation"]?.GetValue<string>() == "mmc-data-window"
                    && sheetWindow["ownerHwnd"]?.GetValue<string>() != "0x" + handles.Window.ToString("X")
                    && sheetWindow["title"]?.GetValue<string>() == RowCaption + " Properties"
                    && sheetWindow["titleStartsWithRowCaption"]?.GetValue<bool>() == true
                    && frame.LastSheetThread != 0 && frame.LastSheetThread != frameThread,
                $"window={sheetWindow?.ToJsonString()}; sheetThread={frame.LastSheetThread}; frameThread={frameThread}");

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

            Check("only one exact row default action and exact Cancel occurred",
                form.PropertiesInvocations == singlePropertiesBefore + 1 && form.LastInvokedRow == RowCaption && form.CancelInvocations == singleCancelsBefore + 1
                    && form.ActionToolbarClicks == 0
                    && Invoked(properties)
                    && properties["safety"]?["cancelButtonInvoked"]?.GetValue<bool>() == true
                    && properties["safety"]?["applyInvoked"]?.GetValue<bool>() == false
                    && properties["safety"]?["okInvoked"]?.GetValue<bool>() == false
                    && properties["safety"]?["securityStateChanged"]?.GetValue<bool>() == false,
                $"defaultActions={form.PropertiesInvocations}, cancelInvocations={form.CancelInvocations}, row={form.LastInvokedRow}, toolbarClicks={form.ActionToolbarClicks}");

            // The background single-sheet case: nothing is snapshotted, moved or restored.
            bool selectedForBackground = SelectFixturePolicyRow(target, "Password Policy", RowCaption);
            bool backgroundForSingle = MakeBackground(originalForeground, handles.Window);
            notForegroundProperties = SecpolProperties.CaptureFixture(target, "password", RowCaption);
            Check("a console that is not the foreground window is observed without moving focus, and focus restoration is not applicable",
                selectedForBackground && backgroundForSingle
                    && notForegroundProperties["result"]?.GetValue<string>() == "captured"
                    && Restored(notForegroundProperties)
                    && notForegroundProperties["restoration"]?["consoleForegroundAtStart"]?.GetValue<bool>() == false
                    && notForegroundProperties["restoration"]?["focusRestored"] is null
                    && notForegroundProperties["restoration"]?["focusRestoration"]?.GetValue<string>() == "not-applicable-console-was-not-foreground"
                    && !(notForegroundProperties["operations"] as JsonArray ?? []).OfType<JsonObject>().Any(step => step["operation"]?.GetValue<string>() is "original-focus-snapshot" or "focus-restoration"),
                $"selected={selectedForBackground}; background={backgroundForSingle}; result={notForegroundProperties["result"]?.GetValue<string>()}; restoration={notForegroundProperties["restoration"]?.ToJsonString()}");

            bool globalFileSelected = SelectFixturePolicyRow(target, "Global Object Access Auditing", "File system");
            int globalFileInvocationsBefore = form.PropertiesInvocations;
            int globalFileCancelsBefore = form.CancelInvocations;
            globalFileProperties = SecpolProperties.CaptureFixture(target, "global-object-access", "File system");
            Check("exact File system GOU row opens only its Properties sheet, Cancels, and restores selection",
                globalFileSelected
                    && globalFileProperties["result"]?.GetValue<string>() == "captured"
                    && globalFileProperties["request"]?["family"]?.GetValue<string>() == "global-object-access"
                    && Restored(globalFileProperties)
                    && globalFileProperties["restoration"]?["propertyDialogClosedByCancel"]?.GetValue<bool>() == true
                    && form.PropertiesInvocations == globalFileInvocationsBefore + 1
                    && form.LastInvokedRow == "File system"
                    && form.CancelInvocations == globalFileCancelsBefore + 1,
                $"selected={globalFileSelected}; result={globalFileProperties["result"]?.GetValue<string>()}; restored={Restored(globalFileProperties)}");

            bool globalRegistrySelected = SelectFixturePolicyRow(target, "Global Object Access Auditing", "Registry");
            int globalRegistryInvocationsBefore = form.PropertiesInvocations;
            int globalRegistryCancelsBefore = form.CancelInvocations;
            globalRegistryProperties = SecpolProperties.CaptureFixture(target, "global-object-access", "Registry");
            Check("exact Registry GOU row is independently routed and restored",
                globalRegistrySelected
                    && globalRegistryProperties["result"]?.GetValue<string>() == "captured"
                    && globalRegistryProperties["request"]?["family"]?.GetValue<string>() == "global-object-access"
                    && Restored(globalRegistryProperties)
                    && form.PropertiesInvocations == globalRegistryInvocationsBefore + 1
                    && form.LastInvokedRow == "Registry"
                    && form.CancelInvocations == globalRegistryCancelsBefore + 1,
                $"selected={globalRegistrySelected}; result={globalRegistryProperties["result"]?.GetValue<string>()}; restored={Restored(globalRegistryProperties)}");

            bool wrongGouRowSelected = SelectFixturePolicyRow(target, "Global Object Access Auditing", "File system");
            int wrongGouRowInvocationsBefore = form.PropertiesInvocations;
            globalWrongRow = SecpolProperties.CaptureFixture(target, "global-object-access", "File server");
            Check("unrecognized row caption is refused before the row's default action",
                wrongGouRowSelected
                    && globalWrongRow["result"]?.GetValue<string>() == "partial"
                    && !Invoked(globalWrongRow)
                    && HasFailure(globalWrongRow, "request-validation")
                    && form.PropertiesInvocations == wrongGouRowInvocationsBefore,
                $"selected={wrongGouRowSelected}; result={globalWrongRow["result"]?.GetValue<string>()}; invoked={Invoked(globalWrongRow)}");

            bool wrongGouPathSelected = SelectFixturePolicyRow(target, "Password Policy", RowCaption);
            int wrongGouPathInvocationsBefore = form.PropertiesInvocations;
            globalWrongPath = SecpolProperties.CaptureFixture(target, "global-object-access", "File system");
            Check("valid GOU row is refused at the wrong tree path without a default action",
                wrongGouPathSelected
                    && globalWrongPath["result"]?.GetValue<string>() == "partial"
                    && Restored(globalWrongPath)
                    && !Invoked(globalWrongPath)
                    && HasFailure(globalWrongPath, "family-scope")
                    && form.PropertiesInvocations == wrongGouPathInvocationsBefore,
                $"selected={wrongGouPathSelected}; result={globalWrongPath["result"]?.GetValue<string>()}; invoked={Invoked(globalWrongPath)}");

            bool autoEnrollmentSelected = SelectFixturePolicyRow(target, "Public Key Policies", AutoEnrollmentCaption);
            int autoEnrollmentInvocationsBefore = form.PropertiesInvocations;
            int autoEnrollmentCancelsBefore = form.CancelInvocations;
            autoEnrollmentProperties = SecpolProperties.CaptureFixture(target, "public-key-auto-enrollment", AutoEnrollmentCaption);
            Check("exact Public Key Auto-Enrollment row opens its Properties sheet, Cancels, and restores selection",
                autoEnrollmentSelected
                    && autoEnrollmentProperties["result"]?.GetValue<string>() == "captured"
                    && autoEnrollmentProperties["request"]?["family"]?.GetValue<string>() == "public-key-auto-enrollment"
                    && Restored(autoEnrollmentProperties)
                    && autoEnrollmentProperties["restoration"]?["propertyDialogClosedByCancel"]?.GetValue<bool>() == true
                    && form.PropertiesInvocations == autoEnrollmentInvocationsBefore + 1
                    && form.LastInvokedRow == AutoEnrollmentCaption
                    && form.CancelInvocations == autoEnrollmentCancelsBefore + 1,
                $"selected={autoEnrollmentSelected}; result={autoEnrollmentProperties["result"]?.GetValue<string>()}; restored={Restored(autoEnrollmentProperties)}");

            bool wrongAutoEnrollmentCaseSelected = SelectFixturePolicyRow(target, "Public Key Policies", AutoEnrollmentCaption);
            int wrongAutoEnrollmentCaseInvocationsBefore = form.PropertiesInvocations;
            autoEnrollmentWrongCase = SecpolProperties.CaptureFixture(target, "public-key-auto-enrollment", "certificate Services Client - Auto-Enrollment");
            Check("case-mismatched Auto-Enrollment caption is rejected before the row's default action",
                wrongAutoEnrollmentCaseSelected
                    && autoEnrollmentWrongCase["result"]?.GetValue<string>() == "partial"
                    && !Invoked(autoEnrollmentWrongCase)
                    && HasFailure(autoEnrollmentWrongCase, "request-validation")
                    && form.PropertiesInvocations == wrongAutoEnrollmentCaseInvocationsBefore,
                $"selected={wrongAutoEnrollmentCaseSelected}; result={autoEnrollmentWrongCase["result"]?.GetValue<string>()}; invoked={Invoked(autoEnrollmentWrongCase)}");

            bool wrongAutoEnrollmentPathSelected = SelectFixturePolicyRow(target, "Global Object Access Auditing", "Registry");
            int wrongAutoEnrollmentPathInvocationsBefore = form.PropertiesInvocations;
            autoEnrollmentWrongPath = SecpolProperties.CaptureFixture(target, "public-key-auto-enrollment", AutoEnrollmentCaption);
            Check("Auto-Enrollment row is rejected at a different tree path without a default action",
                wrongAutoEnrollmentPathSelected
                    && autoEnrollmentWrongPath["result"]?.GetValue<string>() == "partial"
                    && Restored(autoEnrollmentWrongPath)
                    && !Invoked(autoEnrollmentWrongPath)
                    && HasFailure(autoEnrollmentWrongPath, "family-scope")
                    && form.PropertiesInvocations == wrongAutoEnrollmentPathInvocationsBefore,
                $"selected={wrongAutoEnrollmentPathSelected}; result={autoEnrollmentWrongPath["result"]?.GetValue<string>()}; invoked={Invoked(autoEnrollmentWrongPath)}");

            // Only the hosted pane shows a table: no result list is visible, so the row action is refused before it runs.
            bool selectedForHostedOnly = SelectFixturePolicyRow(target, "Password Policy", RowCaption);
            int hostedOnlyBefore = form.PropertiesInvocations;
            JsonObject hostedOnly;
            form.SetListVisible(false);
            try
            {
                hostedOnly = SecpolProperties.CaptureFixture(target, "password", RowCaption);
            }
            finally
            {
                form.SetListVisible(true);
            }
            Check("a view whose only visible table is in the hosted pane is refused before any default action",
                selectedForHostedOnly
                    && hostedOnly["result"]?.GetValue<string>() == "partial"
                    && !Invoked(hostedOnly)
                    && HasFailure(hostedOnly, "named-row-identity")
                    && form.PropertiesInvocations == hostedOnlyBefore
                    && !hostedOnly.ToJsonString().Contains(HostedRowSentinel, StringComparison.Ordinal),
                $"selected={selectedForHostedOnly}; result={hostedOnly["result"]?.GetValue<string>()}; invoked={Invoked(hostedOnly)}; failures={hostedOnly["failures"]?.ToJsonString()}");

            // Two visible direct lists: only the first holds the exact selected row, so the selection alone cannot disambiguate the view.
            bool selectedForTwoLists = SelectFixturePolicyRow(target, "Password Policy", RowCaption);
            int twoListsBefore = form.PropertiesInvocations;
            form.SetSecondDirectListVisible(true);
            try
            {
                int twoListsVisibleCount = SecpolInventory.FindViewRootLists(target.ViewRoot, DateTime.UtcNow.AddSeconds(10)).Matches
                    .Count(list => !list.Current.IsOffscreen);
                twoVisibleLists = SecpolProperties.CaptureFixture(target, "password", RowCaption);
                Check("two visible direct lists with one matching selected row are refused before the row's default action",
                    selectedForTwoLists && twoListsVisibleCount == 2
                        && twoVisibleLists["result"]?.GetValue<string>() == "partial"
                        && !Invoked(twoVisibleLists)
                        && HasFailure(twoVisibleLists, "named-row-identity")
                        && form.PropertiesInvocations == twoListsBefore
                        && twoVisibleLists.ToJsonString().Contains("multiple-visible-policy-lists", StringComparison.Ordinal),
                    $"selected={selectedForTwoLists}; visibleDirectLists={twoListsVisibleCount}; result={twoVisibleLists["result"]?.GetValue<string>()}; invoked={Invoked(twoVisibleLists)}; failures={twoVisibleLists["failures"]?.ToJsonString()}");
            }
            finally
            {
                form.SetSecondDirectListVisible(false);
            }

            // The Services route check runs the same single-sheet code against the frame, once with a row selected and once without.
            bool routeRowSelected = SelectFixturePolicyRow(target, "Password Policy", RowCaption);
            int routeBefore = form.PropertiesInvocations;
            int routeCancelsBefore = form.CancelInvocations;
            routeCheckWithRow = SecpolProperties.RouteCheckFixture(target);
            JsonArray routeChecks = routeCheckWithRow["checks"] as JsonArray ?? [];
            bool routeRowKept = form.SelectedRowCount == 1 && form.SelectedTreeNodeName == "Password Policy";
            Check("the route check opens the first visible and the last row through their default actions, Cancels both, and restores the selected row",
                routeRowSelected
                    && routeCheckWithRow["result"]?.GetValue<string>() == "captured"
                    && routeChecks.Count == 2
                    && routeChecks[0]?["role"]?.GetValue<string>() == "first-visible"
                    && routeChecks[1]?["role"]?.GetValue<string>() == "last"
                    && routeChecks.OfType<JsonObject>().All(check => check["result"]?.GetValue<string>() == "captured")
                    && routeCheckWithRow["restoration"]?["rowSelectionRestored"]?.GetValue<bool>() == true
                    && routeCheckWithRow["initialState"]?["rowSelection"]?.GetValue<string>() == "one"
                    && routeRowKept
                    && form.PropertiesInvocations == routeBefore + 2
                    && form.CancelInvocations == routeCancelsBefore + 2
                    && form.ActionToolbarClicks == 0
                    && routeCheckWithRow["evidenceKind"]?.GetValue<string>()?.Contains("not policy evidence", StringComparison.Ordinal) == true
                    && BuildsRecorded(routeCheckWithRow),
                $"result={routeCheckWithRow["result"]?.GetValue<string>()}; checks={routeChecks.Count}; rowKept={routeRowKept}; failures={routeCheckWithRow["failures"]?.ToJsonString()}");
            form.ClearRowSelection();
            routeCheckNoRow = SecpolProperties.RouteCheckFixture(target);
            Check("the route check restores a start with no selected row to no selected row",
                routeCheckNoRow["result"]?.GetValue<string>() == "captured"
                    && routeCheckNoRow["initialState"]?["rowSelection"]?.GetValue<string>() == "none"
                    && routeCheckNoRow["restoration"]?["rowSelectionRestored"]?.GetValue<bool>() == true
                    && form.SelectedRowCount == 0,
                $"result={routeCheckNoRow["result"]?.GetValue<string>()}; restoration={routeCheckNoRow["restoration"]?.ToJsonString()}; selectedAfter={form.SelectedRowCount}");

            // Target death with a sheet open, in a second process killed by this one.
            (lossSingle, string singleLine) = RunLossFixture(batch: false, consoleBuild, oracleBuild, Check);
            (lossBatch, string batchLine) = RunLossFixture(batch: true, consoleBuild, oracleBuild, Check);
            Console.WriteLine("fixture-e2e: " + singleLine);
            Console.WriteLine("fixture-e2e: " + batchLine);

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
                ["refusedDecoySheets"] = decoys,
                ["propertiesObservation"] = properties,
                ["notForegroundObservation"] = notForegroundProperties,
                ["globalObjectAccessFileSystemObservation"] = globalFileProperties,
                ["globalObjectAccessRegistryObservation"] = globalRegistryProperties,
                ["globalObjectAccessWrongPathRefusal"] = globalWrongPath,
                ["globalObjectAccessWrongRowRefusal"] = globalWrongRow,
                ["publicKeyAutoEnrollmentObservation"] = autoEnrollmentProperties,
                ["publicKeyAutoEnrollmentWrongPathRefusal"] = autoEnrollmentWrongPath,
                ["publicKeyAutoEnrollmentWrongCaseRefusal"] = autoEnrollmentWrongCase,
                ["propertiesBatchObservation"] = propertiesBatch?.DeepClone(),
                ["propertiesBatchNoRowBackgroundObservation"] = propertiesBatchNoRow?.DeepClone(),
                ["twoVisibleDirectListsRefusal"] = twoVisibleLists,
                ["routeCheckWithSelectedRow"] = routeCheckWithRow,
                ["routeCheckWithoutSelectedRow"] = routeCheckNoRow,
                ["targetLostSingleSheet"] = lossSingle,
                ["targetLostBatch"] = lossBatch,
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

    // A second process hosts the frame; the parent kills it only once its sheet is visible, then reads what the tool recorded.
    private static (JsonObject Result, string ConsoleLine) RunLossFixture(bool batch, JsonObject consoleBuild, JsonObject oracleBuild, Action<string, bool, string> check)
    {
        string kind = batch ? "batch" : "single-sheet";
        HostChild child = HostChild.Start(HostMaxSeconds);
        JsonObject result;
        TimeSpan elapsed;
        uint? truthExitCode = null;
        string consoleLine;
        try
        {
            FixtureHandles childHandles = child.Handles;
            var log = new SecpolOperationLog();
            using IDisposable logScope = log.Install();
            using var health = new SecpolTargetHealth(child.Process.Id, childHandles.Window, "Bwc.Oracle.Capture.exe", LossExitWait);
            var guard = new SecpolTargetGuard(health, log);
            SecpolProperties.Target childTarget = MakeTarget(child.Process, childHandles, guard, consoleBuild, oracleBuild);
            bool selected = batch || SelectFixturePolicyRow(childTarget, "Password Policy", RowCaption);
            using var stop = new ManualResetEventSlim();
            bool sheetSeen = false;
            var killer = new Thread(() =>
            {
                while (!stop.IsSet)
                {
                    if (ProbeWindows.Dialogs(child.Process.Id, childHandles.Window).Count > 0)
                    {
                        sheetSeen = true;
                        child.Kill();
                        return;
                    }
                    Thread.Sleep(5);
                }
            })
            {
                IsBackground = true,
                Name = "Bwc Secpol properties fixture killer",
            };
            killer.Start();
            var clock = Stopwatch.StartNew();
            result = batch ? SecpolProperties.CaptureBatchFixture(childTarget) : SecpolProperties.CaptureFixture(childTarget, "password", RowCaption);
            elapsed = clock.Elapsed;
            stop.Set();
            killer.Join(TimeSpan.FromSeconds(5));
            if (child.Process.HasExited) truthExitCode = (uint)child.Process.ExitCode;
            SecpolTargetLoss? loss = guard.Loss;
            consoleLine = loss is null ? "no loss recorded" : SecpolProperties.LossLine(batch ? "properties-batch" : "properties", loss, "<artifact>");

            JsonObject? lossJson = result["targetLoss"] as JsonObject;
            JsonObject? operation = lossJson?["operationInProgress"] as JsonObject;
            JsonArray failures = result["failures"] as JsonArray ?? [];
            JsonObject? restoration = result["restoration"] as JsonObject;
            bool restorationImpossible = restoration?["impossible"]?.GetValue<bool>() == true
                && restoration["restored"]?.GetValue<bool>() == false
                && restoration["attempted"]?.GetValue<bool>() == false;
            bool builds = result["consoleBuild"]?[SecpolBuildIdentity.ConsoleImageName]?["sha256"]?.GetValue<string>() is { Length: 64 }
                && result["oracleBuild"]?["sha256"]?.GetValue<string>() is { Length: 64 };
            check($"a console that exits with its sheet open is a target-lost {kind} result with the exit code the parent read",
                selected && sheetSeen
                    && result["result"]?.GetValue<string>() == "target-lost"
                    && lossJson?["status"]?.GetValue<string>() == "exited"
                    && truthExitCode is { } code && lossJson["exitCode"]?.GetValue<string>() == "0x" + code.ToString("X8")
                    && elapsed < LossTimeBound,
                $"selected={selected}; sheetSeen={sheetSeen}; result={result["result"]?.GetValue<string>()}; loss={lossJson?.ToJsonString()}; elapsed={elapsed.TotalSeconds:0.0}s");
            check($"the {kind} target-lost artifact names the read in progress and the row, and the console line says so",
                operation?["label"]?.GetValue<string>() is { Length: > 0 }
                    && lossJson?["node"]?.GetValue<string>()?.Contains(RowCaption, StringComparison.Ordinal) == true
                    && consoleLine.Contains(RowCaption, StringComparison.Ordinal)
                    && consoleLine.Contains(operation["label"]!.GetValue<string>(), StringComparison.Ordinal)
                    && consoleLine.StartsWith(batch ? "secpol properties-batch: target-lost;" : "secpol properties: target-lost;", StringComparison.Ordinal),
                $"line={consoleLine}; operation={operation?.ToJsonString()}; node={lossJson?["node"]?.GetValue<string>()}");
            check($"the {kind} target-lost result stops at once: restoration is impossible and no failure follows the loss",
                restorationImpossible
                    && failures.Count == 1
                    && failures[0]?["stage"]?.GetValue<string>() == "target-lost"
                    && (!batch || (result["rowsAttempted"]?.GetValue<int>() == 1
                        && (result["rows"] as JsonArray)?.OfType<JsonObject>().Count(row => row["propertiesObservation"] is not null) == 1
                        && (result["rows"] as JsonArray)?.OfType<JsonObject>().Last()["status"]?.GetValue<string>() == "target-lost")),
                $"restoration={restoration?.ToJsonString()}; failures={failures.ToJsonString()}; rowsAttempted={result["rowsAttempted"]}");
            check($"the {kind} target-lost artifact records the console and oracle build identities", builds,
                "consoleBuild or oracleBuild is missing a hash");
            check($"the parent stops the {kind} child it started by its own process handle", EnsureStopped(child),
                "the child process was still running after the parent stopped it");
        }
        finally
        {
            child.Dispose();
        }
        return (result, consoleLine);
    }

    private static bool EnsureStopped(HostChild child)
    {
        child.Kill();
        return child.Process.HasExited;
    }

    private static SecpolProperties.Target MakeTarget(Process process, FixtureHandles handles, SecpolTargetGuard guard, JsonObject consoleBuild, JsonObject oracleBuild)
    {
        AutomationElement main = AutomationElement.FromHandle(handles.Window);
        AutomationElement tree = AutomationElement.FromHandle(handles.Tree);
        AutomationElement view = AutomationElement.FromHandle(handles.View);
        string expectedClass = ProbeWindows.ClassOf(handles.Window);
        string expectedTitle = ProbeWindows.TitleOf(handles.Window);
        WinInfo targetWindow = ReadWindow(handles.Window);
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
        return new SecpolProperties.Target(process, targetWindow, main, tree, view, true, VerifyIdentity)
        {
            Guard = guard,
            ConsoleBuild = consoleBuild,
            OracleBuild = oracleBuild,
        };
    }

    // Closes only windows of the fixture process other than the frame, which are the decoy sheets the tool must have left alone.
    private static bool CloseSheets(int processId, IntPtr frame)
    {
        foreach (WinInfo sheet in ProbeWindows.Dialogs(processId, frame))
        {
            IntPtr hwnd = sheet.Hwnd;
            if (Sheets.TryGetValue(hwnd, out Control? content))
            {
                try { content.BeginInvoke(new Action(() => Native.DestroyWindow(hwnd))); }
                catch (InvalidOperationException) { }
            }
        }
        DateTime until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until)
        {
            if (ProbeWindows.Dialogs(processId, frame).Count == 0) return true;
            Thread.Sleep(25);
        }
        return false;
    }

    // The fixture cannot force another window forward, so it asks a few times and reports whether the frame is really in the background.
    private static bool MakeBackground(IntPtr original, IntPtr frame)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (DriverNative.GetForegroundWindow() != frame) return true;
            RestoreForeground(original);
            Thread.Sleep(100);
        }
        return DriverNative.GetForegroundWindow() != frame;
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

        var (lists, truncated) = SecpolInventory.FindViewRootLists(target.ViewRoot, deadline);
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
        return ((SelectionItemPattern)rowSelection).Current.IsSelected;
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
        uint currentThread = Native.GetCurrentThreadId();
        uint targetThread = Win32.GetWindowThreadProcessId(hwnd, out _);
        bool attached = targetThread != 0 && Native.AttachThreadInput(currentThread, targetThread, true);
        try
        {
            Native.SetForegroundWindow(hwnd);
            return DriverNative.GetForegroundWindow() == hwnd;
        }
        finally
        {
            if (attached) Native.AttachThreadInput(currentThread, targetThread, false);
        }
    }
}

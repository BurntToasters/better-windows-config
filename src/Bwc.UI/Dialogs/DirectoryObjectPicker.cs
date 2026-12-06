using System.Runtime.InteropServices;
using System.Collections.Immutable;
using Bwc.Core;

namespace Bwc.UI.Dialogs;

/// <summary>Outcome of showing the shared Windows directory-object picker.</summary>
public enum DirectoryObjectPickerOutcome
{
    /// <summary>The picker returned at least one selected object.</summary>
    Selected,

    /// <summary>The user canceled the picker or it returned an empty selection.</summary>
    Cancelled,

    /// <summary>The picker could not be initialized, shown, or read.</summary>
    Unavailable,
}

/// <summary>A scope and filter tuple matching the fields of DSOP_SCOPE_INIT_INFO.</summary>
/// <param name="ScopeType">DSOP_SCOPE_TYPE flags that describe the scope.</param>
/// <param name="ScopeFlags">DSOP_SCOPE_INIT_INFO flags for the scope.</param>
/// <param name="UplevelBothModes">Uplevel filter flags for mixed or native mode.</param>
/// <param name="UplevelMixedModeOnly">Uplevel filter flags for mixed mode only.</param>
/// <param name="UplevelNativeModeOnly">Uplevel filter flags for native mode only.</param>
/// <param name="Downlevel">Downlevel filter flags.</param>
public readonly record struct DirectoryObjectPickerScope(
    uint ScopeType,
    uint ScopeFlags,
    uint UplevelBothModes,
    uint UplevelMixedModeOnly,
    uint UplevelNativeModeOnly,
    uint Downlevel);

/// <summary>The first item returned by the shared Windows directory-object picker.</summary>
/// <param name="Name">The display or relative name returned by the provider.</param>
/// <param name="AdsPath">The provider path for the selected object.</param>
/// <param name="ClassName">The directory class returned for the object.</param>
/// <param name="Upn">The user principal name, when the provider supplies one.</param>
/// <param name="ScopeType">The single scope type from which the selection came.</param>
public sealed record DirectoryObjectPickerSelection(
    string? Name,
    string? AdsPath,
    string? ClassName,
    string? Upn,
    uint ScopeType)
{
    /// <summary>The requested native objectSid value, decoded to its canonical SID string.</summary>
    public string? ObjectSid { get; init; }
}

/// <summary>The picker outcome, number of selections, and first selection when available.</summary>
/// <param name="Outcome">Whether the picker selected, canceled, or could not run.</param>
/// <param name="SelectionCount">The selection count reported by the picker.</param>
/// <param name="Selection">The first selection, copied from the returned data object.</param>
public readonly record struct DirectoryObjectPickerResult(
    DirectoryObjectPickerOutcome Outcome,
    uint SelectionCount,
    DirectoryObjectPickerSelection? Selection)
{
    /// <summary>All selected entries when the caller used <see cref="DirectoryObjectPicker.ShowMultiple"/>.</summary>
    public ImmutableArray<DirectoryObjectPickerSelection> Selections { get; init; }
}

/// <summary>Shared COM and data-object transport for Windows directory-object pickers.</summary>
public static partial class DirectoryObjectPicker
{
    private static readonly Guid ObjectPickerClsid = new("17d6ccd8-3b7b-11d2-b9e0-00c04fd8dbf7");
    private const int SFalse = 1;
    private const string SelectionListFormat = "CFSTR_DSOP_DS_SELECTION_LIST";

    /// <summary>Shows a single-select picker configured with the supplied scopes.</summary>
    /// <param name="ownerHwnd">The owner window handle.</param>
    /// <param name="scopes">Scopes and filters from the Windows SDK ObjSel.h.</param>
    /// <returns>The outcome, reported selection count, and copied first selection.</returns>
    public static DirectoryObjectPickerResult Show(
        nint ownerHwnd,
        IReadOnlyList<DirectoryObjectPickerScope> scopes) => ShowCore(ownerHwnd, scopes, multiSelect: false, requestObjectSid: false);

    /// <summary>Shows a multi-select picker and requests each selected object's objectSid directly.</summary>
    public static DirectoryObjectPickerResult ShowMultiple(
        nint ownerHwnd,
        IReadOnlyList<DirectoryObjectPickerScope> scopes) => ShowCore(ownerHwnd, scopes, multiSelect: true, requestObjectSid: true);

    private static DirectoryObjectPickerResult ShowCore(
        nint ownerHwnd,
        IReadOnlyList<DirectoryObjectPickerScope> scopes,
        bool multiSelect,
        bool requestObjectSid)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        if (scopes.Count == 0)
        {
            throw new ArgumentException("At least one picker scope is required.", nameof(scopes));
        }

        IDsObjectPicker? picker = null;
        nint nativeScopes = nint.Zero;
        nint initialization = nint.Zero;
        nint attributeName = nint.Zero;
        nint attributeNames = nint.Zero;
        try
        {
            Type? pickerType;
            try
            {
                pickerType = Type.GetTypeFromCLSID(ObjectPickerClsid);
                if (pickerType is null)
                {
                    Log.Warn("The Windows directory-object picker class could not be found.");
                    return Unavailable();
                }

                picker = (IDsObjectPicker?)Activator.CreateInstance(pickerType);
                if (picker is null)
                {
                    Log.Warn("The Windows directory-object picker could not be created.");
                    return Unavailable();
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
            {
                Log.Warn($"The Windows directory-object picker could not be created ({exception.GetType().Name}).");
                return Unavailable();
            }

            DirectoryObjectPickerScope[] scopeSpecifications = scopes.ToArray();
            int scopeSize = Marshal.SizeOf<DsopScopeInitInfo>();
            int initializationSize = Marshal.SizeOf<DsopInitInfo>();
            int selectionSize = Marshal.SizeOf<DsSelection>();
#if BWC_E2E
            if (scopeSize != ExpectedScopeSize || initializationSize != ExpectedInitializationSize || selectionSize != ExpectedSelectionSize)
            {
                throw new InvalidOperationException("The Windows directory-object picker structure layout is unsupported.");
            }
#endif

            nativeScopes = Marshal.AllocHGlobal(scopeSize * scopeSpecifications.Length);
            for (int index = 0; index < scopeSpecifications.Length; index++)
            {
                DsopScopeInitInfo nativeScope = CreateNativeScope(scopeSpecifications[index], scopeSize);
                Marshal.StructureToPtr(nativeScope, nint.Add(nativeScopes, index * scopeSize), fDeleteOld: false);
            }

            if (requestObjectSid)
            {
                attributeName = Marshal.StringToHGlobalUni("objectSid");
                attributeNames = Marshal.AllocHGlobal(IntPtr.Size);
                Marshal.WriteIntPtr(attributeNames, attributeName);
            }

            var nativeInitialization = new DsopInitInfo
            {
                CbSize = (uint)initializationSize,
                TargetComputer = nint.Zero,
                ScopeCount = (uint)scopeSpecifications.Length,
                ScopeInfos = nativeScopes,
                Options = multiSelect ? DsopFlagMultiSelect : 0,
                AttributeCount = requestObjectSid ? 1u : 0u,
                AttributeNames = attributeNames,
            };
            initialization = Marshal.AllocHGlobal(initializationSize);
            Marshal.StructureToPtr(nativeInitialization, initialization, fDeleteOld: false);

            int initializeResult = picker.Initialize(initialization);
            if (initializeResult < 0)
            {
                Log.Warn($"The Windows directory-object picker could not be initialized (HRESULT 0x{initializeResult:X8}).");
                return Unavailable();
            }

            System.Runtime.InteropServices.ComTypes.IDataObject? selections = null;
            try
            {
                int dialogResult = picker.InvokeDialog(ownerHwnd, out selections);
                if (dialogResult < 0)
                {
                    Log.Warn($"The Windows directory-object picker could not be shown (HRESULT 0x{dialogResult:X8}).");
                    return Unavailable();
                }

                if (dialogResult == SFalse || selections is null)
                {
                    return new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Cancelled, 0, null);
                }

                return ReadSelection(selections, selectionSize, requestObjectSid);
            }
            finally
            {
                if (selections is not null && Marshal.IsComObject(selections))
                {
                    _ = Marshal.ReleaseComObject(selections);
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
        {
            Log.Warn($"The Windows directory-object picker could not be used ({exception.GetType().Name}).");
            return Unavailable();
        }
        finally
        {
            // Initialize copies the scopes, but retain both buffers until the modal picker returns.
            if (initialization != nint.Zero)
            {
                Marshal.FreeHGlobal(initialization);
            }

            if (nativeScopes != nint.Zero)
            {
                Marshal.FreeHGlobal(nativeScopes);
            }

            if (attributeNames != nint.Zero)
            {
                Marshal.FreeHGlobal(attributeNames);
            }

            if (attributeName != nint.Zero)
            {
                Marshal.FreeHGlobal(attributeName);
            }

            if (picker is not null && Marshal.IsComObject(picker))
            {
                _ = Marshal.ReleaseComObject(picker);
            }
        }
    }

    private static DirectoryObjectPickerResult ReadSelection(
        System.Runtime.InteropServices.ComTypes.IDataObject selections,
        int selectionSize,
        bool hasObjectSid)
    {
        uint formatId = RegisterClipboardFormat(SelectionListFormat);
        if (formatId == 0)
        {
            return Unavailable();
        }

        var format = new System.Runtime.InteropServices.ComTypes.FORMATETC
        {
            cfFormat = unchecked((short)formatId),
            dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT,
            lindex = -1,
            tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL,
        };

        selections.GetData(ref format, out System.Runtime.InteropServices.ComTypes.STGMEDIUM medium);
        try
        {
            if (medium.tymed != System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL
                || medium.unionmember == nint.Zero)
            {
                return Unavailable();
            }

            nuint memorySize = GlobalSize(medium.unionmember);
            if (memorySize < (nuint)(sizeof(uint) * 2))
            {
                return Unavailable();
            }

            nint memory = GlobalLock(medium.unionmember);
            if (memory == nint.Zero)
            {
                return Unavailable();
            }

            try
            {
                uint selectionCount = unchecked((uint)Marshal.ReadInt32(memory));
                if (selectionCount == 0)
                {
                    return new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Cancelled, 0, null);
                }

                if (selectionCount > 2048 || memorySize < (nuint)(sizeof(uint) * 2 + selectionSize * selectionCount))
                {
                    return Unavailable();
                }

                uint fetchedAttributeCount = unchecked((uint)Marshal.ReadInt32(memory, sizeof(uint)));
                if (hasObjectSid && fetchedAttributeCount < 1)
                {
                    return Unavailable();
                }

                var picked = ImmutableArray.CreateBuilder<DirectoryObjectPickerSelection>(checked((int)selectionCount));
                nint first = nint.Add(memory, sizeof(uint) * 2);
                for (int index = 0; index < selectionCount; index++)
                {
                    nint selected = nint.Add(first, checked(index * selectionSize));
                    string? objectSid = null;
                    if (hasObjectSid)
                    {
                        nint fetchedAttributes = Marshal.ReadIntPtr(selected, IntPtr.Size * 4);
                        object? fetched = fetchedAttributes == nint.Zero ? null : Marshal.GetObjectForNativeVariant(fetchedAttributes);
                        if (fetched is not byte[] sidBytes || sidBytes.Length is < 8 or > 68)
                        {
                            return Unavailable();
                        }

                        try
                        {
                            objectSid = new System.Security.Principal.SecurityIdentifier(sidBytes, 0).Value;
                        }
                        catch (ArgumentException)
                        {
                            return Unavailable();
                        }
                    }

                    picked.Add(new DirectoryObjectPickerSelection(
                        ReadString(selected, 0),
                        ReadString(selected, IntPtr.Size),
                        ReadString(selected, IntPtr.Size * 2),
                        ReadString(selected, IntPtr.Size * 3),
                        unchecked((uint)Marshal.ReadInt32(selected, IntPtr.Size * 5)))
                    {
                        ObjectSid = objectSid,
                    });
                }

                DirectoryObjectPickerSelection firstSelection = picked[0];
                return new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Selected, selectionCount, firstSelection)
                {
                    Selections = picked.ToImmutable(),
                };
            }
            finally
            {
                _ = GlobalUnlock(medium.unionmember);
            }
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    private static string? ReadString(nint selection, int offset)
    {
        nint value = Marshal.ReadIntPtr(selection, offset);
        return value == nint.Zero ? null : Marshal.PtrToStringUni(value);
    }

    private static DsopScopeInitInfo CreateNativeScope(DirectoryObjectPickerScope scope, int size) => new()
    {
        CbSize = (uint)size,
        ScopeType = scope.ScopeType,
        ScopeFlags = scope.ScopeFlags,
        Filter = new DsopFilterFlags
        {
            UplevelBothModes = scope.UplevelBothModes,
            UplevelMixedModeOnly = scope.UplevelMixedModeOnly,
            UplevelNativeModeOnly = scope.UplevelNativeModeOnly,
            Downlevel = scope.Downlevel,
        },
        DcName = nint.Zero,
        AdsPath = nint.Zero,
        HResult = 0,
    };

    private static DirectoryObjectPickerResult Unavailable() =>
        new(DirectoryObjectPickerOutcome.Unavailable, 0, null);

    private static int ExpectedScopeSize => IntPtr.Size == 8 ? 56 : 40;

    private static int ExpectedInitializationSize => IntPtr.Size == 8 ? 48 : 28;

    private static int ExpectedSelectionSize => IntPtr.Size == 8 ? 48 : 24;

    private const uint DsopFlagMultiSelect = 0x00000001;

    [LibraryImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormat(string format);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalLock(nint hMem);

    [LibraryImport("kernel32.dll")]
    private static partial nuint GlobalSize(nint hMem);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(nint hMem);

#pragma warning disable SYSLIB1054 // STGMEDIUM is unsupported by the source-generated P/Invoke marshaller.
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void ReleaseStgMedium(ref System.Runtime.InteropServices.ComTypes.STGMEDIUM medium);
#pragma warning restore SYSLIB1054

    [ComImport]
    [Guid("0c87e64e-3b7a-11d2-b9e0-00c04fd8dbf7")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDsObjectPicker
    {
        [PreserveSig]
        int Initialize(nint initInfo);

        [PreserveSig]
        int InvokeDialog(
            nint ownerHwnd,
            [MarshalAs(UnmanagedType.Interface)] out System.Runtime.InteropServices.ComTypes.IDataObject? selections);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DsopFilterFlags
    {
        public uint UplevelBothModes;
        public uint UplevelMixedModeOnly;
        public uint UplevelNativeModeOnly;
        public uint Downlevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DsopScopeInitInfo
    {
        public uint CbSize;
        public uint ScopeType;
        public uint ScopeFlags;
        public DsopFilterFlags Filter;
        public nint DcName;
        public nint AdsPath;
        public int HResult;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DsopInitInfo
    {
        public uint CbSize;
        public nint TargetComputer;
        public uint ScopeCount;
        public nint ScopeInfos;
        public uint Options;
        public uint AttributeCount;
        public nint AttributeNames;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DsSelection
    {
        public nint Name;
        public nint AdsPath;
        public nint ClassName;
        public nint Upn;
        public nint FetchedAttributes;
        public uint ScopeType;
    }
}

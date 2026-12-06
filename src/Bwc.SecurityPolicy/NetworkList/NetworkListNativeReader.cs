using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Bwc.SecurityPolicy.NetworkList;

internal sealed class NetworkListNativeReader
{
    private const int CoInitializeMultithreaded = 0;
    private const int S_OK = 0;
    private const int S_FALSE = 1;
    private const int E_UNEXPECTED = unchecked((int)0x8000FFFF);
    private const uint EnumNetworkAll = 0x00000003;
    private const int MaximumNetworks = 4096;
    private const int NativeVariantBufferSize = 32;
    private static readonly Guid NetworkListManagerClassId = new("DCB00C01-570F-4A9B-8D69-199FDBA5723B");
    private const string NetworkClassProperty = "NA_NetworkClass";

    private static readonly string[] BooleanPropertyNames =
    [
        "NA_NameSetByPolicy",
        "NA_IconSetByPolicy",
        "NA_DescriptionSetByPolicy",
        "NA_CategorySetByPolicy",
        "NA_NameReadOnly",
        "NA_IconReadOnly",
        "NA_DescriptionReadOnly",
        "NA_CategoryReadOnly",
    ];

    public NetworkListRuntimeReadResult Read(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Failed("CreateNetworkListManager", "WindowsRequired", null);
        }

        cancellationToken.ThrowIfCancellationRequested();
        int initialize = CoInitializeEx(IntPtr.Zero, CoInitializeMultithreaded);
        if (initialize < 0)
        {
            return Failed("CoInitializeEx", "ComInitializationFailed", initialize);
        }

        try
        {
            return ReadInitialized(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return Failed("EnumerateRuntimeNetworks", "NetworkEnumerationFailed", error.HResult, error);
        }
        finally
        {
            // CoInitializeEx succeeded with S_OK or S_FALSE; balance this call's reference.
            CoUninitialize();
        }
    }

    private static NetworkListRuntimeReadResult ReadInitialized(CancellationToken cancellationToken)
    {
        object? managerObject = null;
        INetworkListManagerNative? manager = null;
        INetworkEnumeratorNative? enumerator = null;
        try
        {
            try
            {
                Type managerType = Type.GetTypeFromCLSID(NetworkListManagerClassId, throwOnError: true)!;
                managerObject = Activator.CreateInstance(managerType)
                    ?? throw new COMException("The Network List Manager class did not create an object.", E_UNEXPECTED);
                manager = (INetworkListManagerNative)managerObject;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                return Failed("CreateNetworkListManager", "ComActivationFailed", error.HResult, error);
            }

            int getNetworks = manager.GetNetworks(EnumNetworkAll, out enumerator);
            if (getNetworks < 0 || enumerator is null)
            {
                return Failed("GetNetworks", enumerator is null && getNetworks >= 0 ? "MissingEnumerator" : "GetNetworksFailed", getNetworks);
            }

            var networks = ImmutableArray.CreateBuilder<NetworkListRuntimeValue>();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var values = new INetworkNative[1];
                int next = enumerator.Next(1, values, out uint fetched);
                if (next == S_FALSE && fetched == 0)
                {
                    ReleaseComObject(values[0]);
                    break;
                }

                if (next < 0)
                {
                    ReleaseComObject(values[0]);
                    return Failed("EnumerateNetworks.Next", "EnumerationFailed", next);
                }

                if (next != S_OK || fetched != 1 || values[0] is null)
                {
                    ReleaseComObject(values[0]);
                    return Failed("EnumerateNetworks.Next", "MalformedFetchedCount", E_UNEXPECTED);
                }

                if (networks.Count >= MaximumNetworks)
                {
                    ReleaseComObject(values[0]);
                    return Failed("EnumerateNetworks.Next", "EnumerationLimitExceeded", E_UNEXPECTED);
                }

                try
                {
                    networks.Add(ReadNetwork(values[0], networks.Count, cancellationToken));
                }
                finally
                {
                    ReleaseComObject(values[0]);
                }
            }

            return new NetworkListRuntimeReadResult(networks.ToImmutable());
        }
        finally
        {
            ReleaseComObject(enumerator);
            ReleaseComObject(manager);
            if (managerObject is not null && manager is null)
            {
                ReleaseComObject(managerObject);
            }
        }
    }

    private static NetworkListRuntimeValue ReadNetwork(
        INetworkNative network,
        int ordinal,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var errors = ImmutableArray.CreateBuilder<SecurityPolicyException>();

        int networkIdResult = network.GetNetworkId(out Guid rawNetworkId);
        Guid? networkId = networkIdResult >= 0 ? rawNetworkId : null;
        AddFailure(errors, "GetNetworkId", networkIdResult, ordinal);

        int nameResult = network.GetName(out string? name);
        if (nameResult < 0) AddFailure(errors, "GetName", nameResult, ordinal);

        int descriptionResult = network.GetDescription(out string? description);
        if (descriptionResult < 0) AddFailure(errors, "GetDescription", descriptionResult, ordinal);

        int categoryResult = network.GetCategory(out uint category);
        uint? categoryValue = categoryResult >= 0 ? category : null;
        AddFailure(errors, "GetCategory", categoryResult, ordinal);

        int domainResult = network.GetDomainType(out uint domainType);
        uint? domainValue = domainResult >= 0 ? domainType : null;
        AddFailure(errors, "GetDomainType", domainResult, ordinal);

        int connectedResult = network.GetIsConnected(out short connected);
        bool? isConnected = connectedResult >= 0 ? connected != 0 : null;
        AddFailure(errors, "GetIsConnected", connectedResult, ordinal);

        int internetResult = network.GetIsConnectedToInternet(out short internet);
        bool? isConnectedToInternet = internetResult >= 0 ? internet != 0 : null;
        AddFailure(errors, "GetIsConnectedToInternet", internetResult, ordinal);

        var properties = ImmutableArray.CreateBuilder<NetworkListPropertyObservation>(BooleanPropertyNames.Length + 1);
        IPropertyBagNative? propertyBag = null;
        try
        {
            try
            {
                propertyBag = (IPropertyBagNative)network;
            }
            catch (Exception error) when (error is InvalidCastException or COMException)
            {
                errors.Add(NetworkListPolicyProvider.ProviderError(
                    "QueryNetworkPropertyBag",
                    "PropertyBagUnavailable",
                    error.HResult,
                    error,
                    EntryId(networkId, ordinal)));
            }

            if (propertyBag is null)
            {
                foreach (string propertyName in new[] { NetworkClassProperty }.Concat(BooleanPropertyNames))
                {
                    properties.Add(new NetworkListPropertyObservation(
                        propertyName,
                        NetworkListPropertyReadStatus.Failed,
                        null,
                        null,
                        null));
                }
            }
            else
            {
                properties.Add(ReadProperty(propertyBag, NetworkClassProperty, networkId, ordinal, errors));
                foreach (string propertyName in BooleanPropertyNames)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    properties.Add(ReadProperty(propertyBag, propertyName, networkId, ordinal, errors));
                }
            }
        }
        finally
        {
            ReleaseComObject(propertyBag);
        }

        return new NetworkListRuntimeValue(
            networkId,
            name ?? string.Empty,
            description ?? string.Empty,
            categoryValue,
            domainValue,
            isConnected,
            isConnectedToInternet,
            properties.ToImmutable(),
            errors.ToImmutable());
    }

    private static NetworkListPropertyObservation ReadProperty(
        IPropertyBagNative propertyBag,
        string propertyName,
        Guid? networkId,
        int ordinal,
        ImmutableArray<SecurityPolicyException>.Builder errors)
    {
        int hresult = 0;
        int clearHresult = 0;
        ushort variantType = (ushort)VarEnum.VT_EMPTY;
        object? value;
        NetworkListPropertyObservation? observation = null;
        Exception? readError = null;
        IntPtr nativeVariant = Marshal.AllocCoTaskMem(NativeVariantBufferSize);
        try
        {
            Marshal.Copy(new byte[NativeVariantBufferSize], 0, nativeVariant, NativeVariantBufferSize);
            VariantInit(nativeVariant);
            try
            {
                hresult = propertyBag.Read(propertyName, nativeVariant, IntPtr.Zero);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                hresult = error.HResult;
                readError = error;
            }

            value = null;
            if (hresult >= 0)
            {
                observation = NetworkListPropertyVariantDecoder.DecodeNative(propertyName, nativeVariant, out value);
                variantType = observation.VariantType ?? (ushort)VarEnum.VT_EMPTY;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            hresult = error.HResult;
            value = null;
            readError = error;
        }
        finally
        {
            try
            {
                clearHresult = VariantClear(nativeVariant);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                clearHresult = error.HResult;
            }

            Marshal.FreeCoTaskMem(nativeVariant);
        }

        if (hresult < 0)
        {
            errors.Add(NetworkListPolicyProvider.ProviderError(
                "ReadNetworkProperty." + propertyName,
                "PropertyReadFailed",
                hresult,
                inner: readError,
                entryId: EntryId(networkId, ordinal)));
            return new NetworkListPropertyObservation(propertyName, NetworkListPropertyReadStatus.Failed, null, null, hresult);
        }

        if (clearHresult < 0)
        {
            errors.Add(NetworkListPolicyProvider.ProviderError(
                "ClearNetworkProperty." + propertyName,
                "VariantClearFailed",
                clearHresult,
                entryId: EntryId(networkId, ordinal)));
            return new NetworkListPropertyObservation(
                propertyName,
                NetworkListPropertyReadStatus.Failed,
                variantType,
                value,
                clearHresult);
        }

        if (observation is null)
        {
            return new NetworkListPropertyObservation(
                propertyName,
                NetworkListPropertyReadStatus.Failed,
                variantType,
                value,
                hresult);
        }

        if (observation.Status == NetworkListPropertyReadStatus.Unsupported)
        {
            errors.Add(NetworkListPolicyProvider.ProviderError(
                "ReadNetworkProperty." + propertyName,
                "UnsupportedVariant",
                hresult: null,
                inner: null,
                entryId: EntryId(networkId, ordinal)));
        }

        return observation;
    }

    private static void AddFailure(
        ImmutableArray<SecurityPolicyException>.Builder errors,
        string operation,
        int hresult,
        int ordinal)
    {
        if (hresult < 0)
        {
            errors.Add(NetworkListPolicyProvider.ProviderError(
                operation,
                "RuntimeValueReadFailed",
                hresult,
                entryId: RuntimeEntryIdForError(ordinal)));
        }
    }

    private static string EntryId(Guid? networkId, int ordinal) =>
        networkId is { } id && id != Guid.Empty
            ? NetworkListPolicyProvider.GetRuntimeEntryId(id)
            : RuntimeEntryIdForError(ordinal);

    private static string RuntimeEntryIdForError(int ordinal) =>
        NetworkListPolicyProvider.RuntimeEntryPrefix + "unidentified-" + ordinal.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);

    private static NetworkListRuntimeReadResult Failed(string operation, string code, int? hresult, Exception? inner = null) =>
        new(
            System.Collections.Immutable.ImmutableArray<NetworkListRuntimeValue>.Empty,
            NetworkListPolicyProvider.ProviderError(operation, code, hresult, inner));

    private static void ReleaseComObject(object? value)
    {
        if (value is null || !Marshal.IsComObject(value)) return;
        try
        {
            _ = Marshal.ReleaseComObject(value);
        }
        catch (InvalidComObjectException)
        {
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(IntPtr reserved, int coInit);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern void VariantInit(IntPtr variant);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern int VariantClear(IntPtr variant);

    [ComImport]
    [Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkListManagerNative
    {
        [PreserveSig]
        int GetNetworks(uint flags, [MarshalAs(UnmanagedType.Interface)] out INetworkEnumeratorNative? networks);
    }

    [ComImport]
    [Guid("DCB00003-570F-4A9B-8D69-199FDBA5723B")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkEnumeratorNative
    {
        [PreserveSig]
        int GetNewEnum([MarshalAs(UnmanagedType.IUnknown)] out object? enumerator);

        [PreserveSig]
        int Next(
            uint count,
            [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0, ArraySubType = UnmanagedType.Interface)] INetworkNative[] networks,
            out uint fetched);

        [PreserveSig]
        int Skip(uint count);

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int Clone([MarshalAs(UnmanagedType.Interface)] out INetworkEnumeratorNative? networks);
    }

    [ComImport]
    [Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkNative
    {
        [PreserveSig]
        int GetName([MarshalAs(UnmanagedType.BStr)] out string? name);

        [PreserveSig]
        int SetName([MarshalAs(UnmanagedType.BStr)] string name);

        [PreserveSig]
        int GetDescription([MarshalAs(UnmanagedType.BStr)] out string? description);

        [PreserveSig]
        int SetDescription([MarshalAs(UnmanagedType.BStr)] string description);

        [PreserveSig]
        int GetNetworkId(out Guid networkId);

        [PreserveSig]
        int GetDomainType(out uint domainType);

        [PreserveSig]
        int GetNetworkConnections([MarshalAs(UnmanagedType.Interface)] out object? connections);

        [PreserveSig]
        int GetTimeCreatedAndConnected(out uint createdLow, out uint createdHigh, out uint connectedLow, out uint connectedHigh);

        [PreserveSig]
        int GetIsConnectedToInternet(out short connected);

        [PreserveSig]
        int GetIsConnected(out short connected);

        [PreserveSig]
        int GetConnectivity(out uint connectivity);

        [PreserveSig]
        int GetCategory(out uint category);

        [PreserveSig]
        int SetCategory(uint category);
    }

    [ComImport]
    [Guid("55272A00-42CB-11CE-8135-00AA004BB851")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyBagNative
    {
        [PreserveSig]
        int Read(
            [MarshalAs(UnmanagedType.LPWStr)] string propertyName,
            IntPtr value,
            IntPtr errorLog);
    }
}

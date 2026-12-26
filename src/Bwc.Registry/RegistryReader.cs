using System.Runtime.InteropServices.ComTypes;
using Bwc.Registry.Privileges;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Registry;

namespace Bwc.Registry;

/// <summary>
/// Synchronous, read-only registry access. Every key is opened with KEY_READ and
/// KEY_WOW64_64KEY. The reader keeps no handles between calls and may be used from any thread.
/// </summary>
public sealed class RegistryReader
{
    private const string OpenKeyOperation = "OpenKey";
    private const string QueryInfoKeyOperation = "QueryInfoKey";
    private const string EnumKeyOperation = "EnumKey";
    private const string EnumValueOperation = "EnumValue";
    private const string QueryValueOperation = "QueryValue";
    private const string GetKeySecurityOperation = "GetKeySecurity";
    private const uint ReadControlStandardRight = 0x00020000;
    private const uint AccessSystemSecurityRight = 0x01000000;
    private const int ErrorNotEnoughMemory = 8;
    private const int ErrorInvalidSecurityDescriptor = 1338;

    /// <summary>The largest FILETIME count DateTime can hold, which is 9999-12-31 23:59:59.9999999 UTC.</summary>
    private static readonly long MaxFileTime = DateTime.MaxValue.ToFileTimeUtc();
    private const int MaxSecurityDescriptorAttempts = 8;
    private const int MaxEnumerationAttempts = 16;
    private const int MaxValueNameChars = 32768;
    private const int ErrorMoreData = 234;

    private readonly RemoteRegistryConnection? _remote;

    public RegistryReader()
    {
    }

    public RegistryReader(RemoteRegistryConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _remote = connection;
    }

    public RegistryKeyInfo GetKeyInfo(RegistryPath path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();

        using SafeRegistryKeyHandle handle = OpenKey(path, cancellationToken);

        char[] classBuffer = new char[256];
        uint classLength = (uint)classBuffer.Length;
        uint subKeyCount;
        uint maxSubKeyNameLength;
        uint valueCount;
        uint maxValueNameLength;
        uint maxValueDataLength;
        FILETIME lastWriteTime;
        WIN32_ERROR error;

        while (true)
        {
            error = PInvoke.RegQueryInfoKey(
                handle,
                classBuffer,
                ref classLength,
                out subKeyCount,
                out maxSubKeyNameLength,
                out _,
                out valueCount,
                out maxValueNameLength,
                out maxValueDataLength,
                out _,
                out lastWriteTime);

            if (error != WIN32_ERROR.ERROR_MORE_DATA)
            {
                break;
            }

            int requiredLength = classLength > (uint)int.MaxValue
                ? int.MaxValue
                : (int)classLength;
            int nextLength = Math.Max(requiredLength, classBuffer.Length * 2);
            Array.Resize(ref classBuffer, Math.Max(nextLength, classBuffer.Length + 1));
            classLength = (uint)classBuffer.Length;
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (error != WIN32_ERROR.ERROR_SUCCESS)
        {
            throw new RegistryOperationException(QueryInfoKeyOperation, path, (int)error);
        }

        int classNameLength = classLength > (uint)classBuffer.Length
            ? classBuffer.Length
            : (int)classLength;
        string className = classNameLength == 0
            ? string.Empty
            : new string(classBuffer, 0, classNameLength);

        long fileTime = ((long)(uint)lastWriteTime.dwHighDateTime << 32)
            | (uint)lastWriteTime.dwLowDateTime;

        return new RegistryKeyInfo(
            path.IsRoot ? path.Root.DisplayName() : path.Components[^1],
            path,
            checked((int)subKeyCount),
            checked((int)valueCount),
            LastWriteTimeFromFileTime(fileTime),
            checked((int)maxSubKeyNameLength),
            checked((int)maxValueNameLength),
            checked((int)maxValueDataLength),
            className);
    }

    /// <summary>
    /// Converts a last write time to UTC. A count that <see cref="DateTime"/> cannot hold, negative or past
    /// 9999-12-31, maps to <see cref="DateTime.MinValue"/> so that one bad time does not fail the key. See
    /// docs/failure-modes/registry-reader.md section 19.
    /// </summary>
    internal static DateTime LastWriteTimeFromFileTime(long fileTime)
    {
        if (fileTime < 0 || fileTime > MaxFileTime)
        {
            return DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        }

        return DateTime.FromFileTimeUtc(fileTime);
    }

    public IReadOnlyList<string> EnumerateSubKeyNames(
        RegistryPath path,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();

        using SafeRegistryKeyHandle handle = OpenKey(path, cancellationToken);
        QueryMetadata(
            handle,
            path,
            out _,
            out uint maxSubKeyNameLength,
            out _,
            out _,
            out _);

        int bufferLength = maxSubKeyNameLength >= (uint)int.MaxValue
            ? int.MaxValue
            : (int)maxSubKeyNameLength + 1;
        return CollectSubKeyNames(
            path,
            bufferLength,
            (uint index, char[] buffer, ref uint length) =>
                (int)PInvoke.RegEnumKeyEx(handle, index, buffer, ref length, Span<char>.Empty),
            cancellationToken);
    }

    /// <summary>Reads one subkey name by index into a buffer. Returns a Win32 error code, or 0 on success.</summary>
    internal delegate int SubKeyNameReader(uint index, char[] buffer, ref uint length);

    /// <summary>
    /// Collects every subkey name in index order through <paramref name="readName"/>. A name that does
    /// not fit makes the reader return <c>ERROR_MORE_DATA</c>; the buffer then grows and the same index is
    /// read again. At most 16 attempts are made for one index, the same bound the value readers use, so a
    /// registry that keeps reporting a larger name fails with <c>ERROR_MORE_DATA</c> instead of looping.
    /// </summary>
    internal static IReadOnlyList<string> CollectSubKeyNames(
        RegistryPath path,
        int initialCapacity,
        SubKeyNameReader readName,
        CancellationToken cancellationToken = default)
    {
        char[] buffer = new char[Math.Max(1, initialCapacity)];
        var names = new List<string>();
        uint index = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int attempt = 0;
            while (true)
            {
                uint nameLength = (uint)buffer.Length;
                int error = readName(index, buffer, ref nameLength);

                if (error == 0)
                {
                    names.Add(new string(buffer, 0, (int)nameLength));
                    index += 1;
                    break;
                }

                if (error == (int)WIN32_ERROR.ERROR_NO_MORE_ITEMS)
                {
                    return names;
                }

                if (error != ErrorMoreData)
                {
                    throw new RegistryOperationException(EnumKeyOperation, path, error);
                }

                attempt += 1;
                if (attempt >= MaxEnumerationAttempts)
                {
                    throw new RegistryOperationException(
                        EnumKeyOperation,
                        path,
                        ErrorMoreData,
                        "The subkey name kept growing between reads.");
                }

                buffer = new char[GrowBuffer(nameLength, buffer.Length)];
            }
        }
    }

    public IReadOnlyList<RegistryValueInfo> EnumerateValues(
        RegistryPath path,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();

        using SafeRegistryKeyHandle handle = OpenKey(path, cancellationToken);
        QueryMetadata(
            handle,
            path,
            out _,
            out _,
            out uint valueCount,
            out uint maxValueNameLength,
            out uint maxValueDataLength);

        // The name and data come from the same RegEnumValueW call, so a name with an embedded NUL
        // is never re-queried by its truncated form. Buffers start at the reported maximums and grow
        // only on ERROR_MORE_DATA.
        char[] nameBuffer = new char[(int)Math.Min(maxValueNameLength, (uint)MaxValueNameChars) + 1];
        byte[] dataBuffer = new byte[Math.Max(1, ClampDataLength(maxValueDataLength, path))];
        var values = new List<RegistryValueInfo>(
            valueCount > (uint)int.MaxValue ? 0 : (int)valueCount);
        uint index = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            RegistryValueInfo? value = ReadValueAtIndex(
                handle,
                path,
                index,
                ref nameBuffer,
                ref dataBuffer,
                cancellationToken);

            if (value is null)
            {
                break;
            }

            values.Add(value);
            index += 1;
        }

        return values;
    }

    public RegistryValueInfo? ReadValue(
        RegistryPath key,
        string valueName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(valueName);
        RejectEmbeddedNul(valueName);
        cancellationToken.ThrowIfCancellationRequested();

        using SafeRegistryKeyHandle handle = OpenKey(key, cancellationToken);
        return QueryValueData(handle, key, valueName, cancellationToken);
    }

    /// <summary>
    /// A name-based call cannot address a value whose name has an embedded NUL: the Win32 call stops at the NUL and
    /// reads another value. Enumeration still returns such a value with its own data.
    /// </summary>
    private static void RejectEmbeddedNul(string valueName)
    {
        if (valueName.Contains('\0'))
        {
            throw new ArgumentException("A value name with an embedded NUL cannot be read by name.", nameof(valueName));
        }
    }

    public RegistryValueInfo? ReadDefaultValue(
        RegistryPath key,
        CancellationToken cancellationToken = default) =>
        ReadValue(key, string.Empty, cancellationToken);

    public bool KeyExists(RegistryPath path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();

        WIN32_ERROR error = TryOpen(path, REG_SAM_FLAGS.KEY_READ, out SafeRegistryKeyHandle? handle);

        try
        {
            if (error == WIN32_ERROR.ERROR_SUCCESS)
            {
                return true;
            }

            // The writer's KeyExists treats the same two codes as missing (reader section 18).
            if (error is WIN32_ERROR.ERROR_FILE_NOT_FOUND or WIN32_ERROR.ERROR_PATH_NOT_FOUND)
            {
                return false;
            }

            throw new RegistryOperationException(OpenKeyOperation, path, (int)error);
        }
        finally
        {
            handle?.Dispose();
        }
    }

    /// <summary>
    /// The path of the stored key that <paramref name="path"/> opens. It differs only below HKEY_CLASSES_ROOT, a view of
    /// the classes of the user and of the computer. What shows or changes the security of a key asks for it once and
    /// keeps it, so the key, its parent and its subkeys are in one hive. See docs/failure-modes/permissions.md section 49.
    /// </summary>
    public RegistryPath FindStoredPath(RegistryPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return _remote is null ? ClassesRootView.StoredPath(path) : path;
    }

    public byte[] GetKeySecurity(
        RegistryPath path,
        RegistrySecurityInformation information,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();

        if (information == RegistrySecurityInformation.None)
        {
            throw new ArgumentException(
                "At least one security information flag is required.",
                nameof(information));
        }

        // A SACL read needs ACCESS_SYSTEM_SECURITY, which the system grants only to a token that holds an enabled
        // SeSecurityPrivilege. A token that holds it disabled gets it enabled for this read. Nothing is elevated, so an
        // ordinary user is refused with ERROR_ACCESS_DENIED (permissions.md sections 4 and 42).
        bool wantsSacl = (information & RegistrySecurityInformation.Sacl) != 0;
        using OptionalPrivilegeScope privileges = OptionalPrivilegeScope.Enable(
            wantsSacl ? [OptionalPrivilegeScope.SecurityPrivilege] : []);
        uint access = ReadControlStandardRight | (wantsSacl ? AccessSystemSecurityRight : 0);
        WIN32_ERROR error = TryOpen(path, (REG_SAM_FLAGS)access, out SafeRegistryKeyHandle? handle);

        if (error != WIN32_ERROR.ERROR_SUCCESS)
        {
            handle?.Dispose();
            throw new RegistryOperationException(GetKeySecurityOperation, path, (int)error);
        }

        using SafeRegistryKeyHandle ownedHandle = handle!;
        var requested = (OBJECT_SECURITY_INFORMATION)(uint)information;
        uint size = 0;

        error = PInvoke.RegGetKeySecurity(ownedHandle, requested, default, ref size);

        if (error != WIN32_ERROR.ERROR_SUCCESS && error != WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER)
        {
            throw new RegistryOperationException(GetKeySecurityOperation, path, (int)error);
        }

        for (var attempt = 0; attempt < MaxSecurityDescriptorAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (size == 0)
            {
                throw InvalidSecurityDescriptor(path);
            }

            if (size > int.MaxValue)
            {
                throw new RegistryOperationException(
                    GetKeySecurityOperation,
                    path,
                    ErrorNotEnoughMemory,
                    "The security descriptor reported by the registry is too large.");
            }

            byte[] buffer = new byte[(int)size];
            uint actualLength = size;

            unsafe
            {
                fixed (byte* pointer = buffer)
                {
                    error = PInvoke.RegGetKeySecurity(
                        ownedHandle,
                        requested,
                        new PSECURITY_DESCRIPTOR(pointer),
                        ref actualLength);
                }
            }

            if (error == WIN32_ERROR.ERROR_SUCCESS)
            {
                if (actualLength == 0 || actualLength > buffer.Length)
                {
                    throw InvalidSecurityDescriptor(path);
                }

                byte[] descriptor = buffer.AsSpan(0, (int)actualLength).ToArray();
                if (!RegistrySecurityDescriptor.TryGetLength(descriptor, out int declaredLength) ||
                    declaredLength != descriptor.Length)
                {
                    throw InvalidSecurityDescriptor(path);
                }

                return descriptor;
            }

            if (error != WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER)
            {
                throw new RegistryOperationException(GetKeySecurityOperation, path, (int)error);
            }

            if (actualLength <= size)
            {
                throw new RegistryOperationException(
                    GetKeySecurityOperation,
                    path,
                    (int)WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER,
                    "The security descriptor did not grow between size queries.");
            }

            size = actualLength;
        }

        throw new RegistryOperationException(
            GetKeySecurityOperation,
            path,
            (int)WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER,
            "The security descriptor kept changing between size queries.");
    }

    public bool ValueExists(
        RegistryPath path,
        string valueName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(valueName);
        RejectEmbeddedNul(valueName);
        cancellationToken.ThrowIfCancellationRequested();

        WIN32_ERROR openError = TryOpen(path, REG_SAM_FLAGS.KEY_READ, out SafeRegistryKeyHandle? handle);

        if (openError != WIN32_ERROR.ERROR_SUCCESS)
        {
            handle?.Dispose();

            if (openError == WIN32_ERROR.ERROR_FILE_NOT_FOUND)
            {
                return false;
            }

            throw new RegistryOperationException(OpenKeyOperation, path, (int)openError);
        }

        using SafeRegistryKeyHandle ownedHandle = handle!;
        cancellationToken.ThrowIfCancellationRequested();

        uint size = 0;
        WIN32_ERROR error = PInvoke.RegQueryValueEx(
            ownedHandle,
            valueName,
            out _,
            Span<byte>.Empty,
            ref size);

        if (error == WIN32_ERROR.ERROR_SUCCESS || error == WIN32_ERROR.ERROR_MORE_DATA)
        {
            return true;
        }

        if (error == WIN32_ERROR.ERROR_FILE_NOT_FOUND)
        {
            return false;
        }

        throw new RegistryOperationException(QueryValueOperation, path, (int)error);
    }

    private static RegistryValueInfo? QueryValueData(
        SafeRegistryKeyHandle handle,
        RegistryPath path,
        string valueName,
        CancellationToken cancellationToken)
    {
        uint size = 0;
        WIN32_ERROR error = PInvoke.RegQueryValueEx(
            handle,
            valueName,
            out _,
            Span<byte>.Empty,
            ref size);

        if (error == WIN32_ERROR.ERROR_FILE_NOT_FOUND)
        {
            return null;
        }

        if (error != WIN32_ERROR.ERROR_SUCCESS && error != WIN32_ERROR.ERROR_MORE_DATA)
        {
            throw new RegistryOperationException(QueryValueOperation, path, (int)error);
        }

        byte[] data = new byte[Math.Max(1, ClampDataLength(size, path, QueryValueOperation))];

        for (int attempt = 0; attempt < MaxEnumerationAttempts; attempt += 1)
        {
            cancellationToken.ThrowIfCancellationRequested();

            uint dataLength = (uint)data.Length;
            error = PInvoke.RegQueryValueEx(handle, valueName, out REG_VALUE_TYPE type, data, ref dataLength);

            if (error == WIN32_ERROR.ERROR_SUCCESS)
            {
                if (LostItsLastByte(type, dataLength, data.Length))
                {
                    data = new byte[dataLength];
                    continue;
                }

                byte[] result = dataLength == 0
                    ? Array.Empty<byte>()
                    : data.AsSpan(0, (int)dataLength).ToArray();

                return new RegistryValueInfo(valueName, (uint)type, result);
            }

            if (error == WIN32_ERROR.ERROR_FILE_NOT_FOUND)
            {
                return null;
            }

            if (error == WIN32_ERROR.ERROR_MORE_DATA)
            {
                data = new byte[GrownDataLength(dataLength, data.Length, path, QueryValueOperation)];
                continue;
            }

            throw new RegistryOperationException(QueryValueOperation, path, (int)error);
        }

        throw new RegistryOperationException(
            QueryValueOperation,
            path,
            ErrorMoreData,
            "The value kept changing size between reads.");
    }

    /// <summary>
    /// Reads the value at <paramref name="index"/> with <c>RegEnumValueW</c>, which returns the
    /// name, type, and data together. Returns null when the index is past the last value.
    /// </summary>
    private static unsafe RegistryValueInfo? ReadValueAtIndex(
        SafeRegistryKeyHandle handle,
        RegistryPath path,
        uint index,
        ref char[] nameBuffer,
        ref byte[] dataBuffer,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < MaxEnumerationAttempts; attempt += 1)
        {
            cancellationToken.ThrowIfCancellationRequested();

            uint nameLength = (uint)nameBuffer.Length;
            uint dataLength = (uint)dataBuffer.Length;
            uint type = 0;
            WIN32_ERROR error;

            fixed (char* namePointer = nameBuffer)
            fixed (byte* dataPointer = dataBuffer)
            {
                error = PInvoke.RegEnumValue(
                    new HKEY(handle.DangerousGetHandle()),
                    index,
                    new PWSTR(namePointer),
                    &nameLength,
                    null,
                    &type,
                    dataPointer,
                    &dataLength);
            }

            if (error == WIN32_ERROR.ERROR_SUCCESS)
            {
                if (LostItsLastByte((REG_VALUE_TYPE)type, dataLength, dataBuffer.Length))
                {
                    dataBuffer = new byte[dataLength];
                    continue;
                }

                // The lengths are counted, so an embedded NUL stays inside the name.
                int nameChars = (int)Math.Min(nameLength, (uint)nameBuffer.Length);
                int dataBytes = (int)Math.Min(dataLength, (uint)dataBuffer.Length);
                string name = new(nameBuffer, 0, nameChars);
                byte[] data = dataBytes == 0
                    ? Array.Empty<byte>()
                    : dataBuffer.AsSpan(0, dataBytes).ToArray();

                return new RegistryValueInfo(name, (uint)type, data);
            }

            if (error == WIN32_ERROR.ERROR_NO_MORE_ITEMS)
            {
                return null;
            }

            if (error != WIN32_ERROR.ERROR_MORE_DATA)
            {
                throw new RegistryOperationException(EnumValueOperation, path, (int)error);
            }

            // Grow whichever buffer the call reports as too small. When it reports neither,
            // double both so the attempt cap, not the loop, decides when to stop.
            bool grew = false;

            if ((long)nameLength + 1 > nameBuffer.Length)
            {
                nameBuffer = new char[GrownNameLength(nameLength + 1L, nameBuffer.Length, path)];
                grew = true;
            }

            if (dataLength > dataBuffer.Length)
            {
                dataBuffer = new byte[GrownDataLength(dataLength, dataBuffer.Length, path, EnumValueOperation)];
                grew = true;
            }

            if (!grew)
            {
                nameBuffer = new char[GrownNameLength(nameBuffer.Length + 1L, nameBuffer.Length, path)];
                dataBuffer = new byte[GrownDataLength(dataBuffer.Length + 1L, dataBuffer.Length, path, EnumValueOperation)];
            }
        }

        throw new RegistryOperationException(
            EnumValueOperation,
            path,
            ErrorMoreData,
            "The value kept changing size between reads.");
    }

    /// <summary>
    /// Windows writes a zero over the last byte of string data with an odd length when the buffer has room behind
    /// the data. A buffer of the exact size gets the data as it is stored.
    /// </summary>
    private static bool LostItsLastByte(REG_VALUE_TYPE type, uint dataLength, int bufferLength) =>
        type is REG_VALUE_TYPE.REG_SZ or REG_VALUE_TYPE.REG_EXPAND_SZ or REG_VALUE_TYPE.REG_MULTI_SZ
        && dataLength % 2 != 0
        && dataLength < (uint)bufferLength;

    private static int ClampDataLength(uint length, RegistryPath path, string operation = EnumValueOperation)
    {
        if (length > (uint)Array.MaxLength)
        {
            throw new RegistryOperationException(
                operation,
                path,
                ErrorNotEnoughMemory,
                "The registry reported a value too large to read.");
        }

        return (int)length;
    }

    private static int GrownDataLength(long required, int current, RegistryPath path, string operation)
    {
        long next = Math.Max(required, Math.Max((long)current * 2, current + 1L));
        if (next > Array.MaxLength)
        {
            throw new RegistryOperationException(
                operation,
                path,
                ErrorNotEnoughMemory,
                "The registry reported a value too large to read.");
        }

        return (int)next;
    }

    private static int GrownNameLength(long required, int current, RegistryPath path)
    {
        long next = Math.Max(required, Math.Max((long)current * 2, current + 1L));
        if (next > MaxValueNameChars + 1L)
        {
            throw new RegistryOperationException(
                EnumValueOperation,
                path,
                ErrorMoreData,
                "The registry reported a value name longer than the reader accepts.");
        }

        return (int)next;
    }

    private SafeRegistryKeyHandle OpenKey(
        RegistryPath path,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        WIN32_ERROR error = TryOpen(path, REG_SAM_FLAGS.KEY_READ, out SafeRegistryKeyHandle? handle);

        if (error != WIN32_ERROR.ERROR_SUCCESS)
        {
            handle?.Dispose();
            throw new RegistryOperationException(OpenKeyOperation, path, (int)error);
        }

        return handle!;
    }

    /// <summary>
    /// Opens <paramref name="path"/> under the connection's root, if any. The root is pinned for the
    /// duration of the open and released afterwards. A key returned from a predefined root keeps its own
    /// pin, so the caller's handle stays valid after this method returns.
    /// </summary>
    private WIN32_ERROR TryOpen(RegistryPath path, REG_SAM_FLAGS access, out SafeRegistryKeyHandle? handle)
    {
        using SafeRegistryKeyHandle? pin = _remote?.GetRoot(path.Root);
        return NativeRegistry.TryOpenKey(path, access, pin, out handle);
    }

    private static void QueryMetadata(
        SafeRegistryKeyHandle handle,
        RegistryPath path,
        out uint subKeyCount,
        out uint maxSubKeyNameLength,
        out uint valueCount,
        out uint maxValueNameLength,
        out uint maxValueDataLength)
    {
        // Only GetKeyInfo needs the class name. A class longer than this buffer makes the call
        // return ERROR_MORE_DATA, but the count and length outputs are still usable here.
        Span<char> classBuffer = stackalloc char[256];
        uint classLength = 256;

        WIN32_ERROR error = PInvoke.RegQueryInfoKey(
            handle,
            classBuffer,
            ref classLength,
            out subKeyCount,
            out maxSubKeyNameLength,
            out _,
            out valueCount,
            out maxValueNameLength,
            out maxValueDataLength,
            out _,
            out _);

        if (error != WIN32_ERROR.ERROR_SUCCESS && error != WIN32_ERROR.ERROR_MORE_DATA)
        {
            throw new RegistryOperationException(QueryInfoKeyOperation, path, (int)error);
        }
    }

    private static int GrowBuffer(uint required, int current)
    {
        int requiredLength = required > (uint)int.MaxValue
            ? int.MaxValue
            : (int)required;
        int doubled = current > int.MaxValue / 2 ? int.MaxValue : current * 2;
        int next = Math.Max(requiredLength, doubled);

        return current == int.MaxValue ? int.MaxValue : Math.Max(next, current + 1);
    }

    private static RegistryOperationException InvalidSecurityDescriptor(RegistryPath path) =>
        new(
            GetKeySecurityOperation,
            path,
            ErrorInvalidSecurityDescriptor,
            "The registry returned a security descriptor that is not valid self-relative data.");
}

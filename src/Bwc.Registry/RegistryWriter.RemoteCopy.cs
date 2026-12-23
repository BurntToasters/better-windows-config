using Windows.Win32.System.Registry;

namespace Bwc.Registry;

/// <summary>
/// Managed tree copy for a remote root. RegCopyTree fails with ERROR_INVALID_HANDLE on a remote handle, so the copy
/// reads the source with the connection's reader and writes each key through the public write methods, so every
/// write still passes the policy. The copy merges into an existing destination, as RegCopyTree does.
/// </summary>
public sealed partial class RegistryWriter
{
    private void CopyTreeByHand(RegistryPath source, RegistryPath destination, string operation)
    {
        RegistryReader reader = _reader ?? throw new InvalidOperationException(
            "A remote writer needs its reader to copy a key tree.");

        if (_policy.RejectsSymbolicLinks)
        {
            // Refuse before the first key is written, as the native copy does.
            using (SafeRegistryKeyHandle sourceHandle = OpenKey(source, REG_SAM_FLAGS.KEY_READ, operation, source))
            {
                EnsureSubtreeHasNoSymbolicLinks(sourceHandle, source.ToAbbreviatedString(), operation, source, depth: 0);
            }

            using SafeRegistryKeyHandle destinationHandle = OpenKey(destination, REG_SAM_FLAGS.KEY_READ, operation, destination);
            EnsureSubtreeHasNoSymbolicLinks(destinationHandle, destination.ToAbbreviatedString(), operation, destination, depth: 0);
        }

        var failures = new List<RegistryOperationException>();
        CopyKeyContents(reader, source, destination, depth: 0, operation, failures);

        // The walk reached every sibling first. The copy is still incomplete, so it is not reported as done. The caller
        // then removes the partial copy and keeps the source.
        if (failures.Count > 0)
        {
            throw new RegistryOperationException(
                operation,
                destination,
                ErrorInvalidName,
                $"The copy is incomplete: {failures.Count} subkey name(s) below the source cannot hold a NUL or a separator.");
        }
    }

    private void CopyKeyContents(
        RegistryReader reader,
        RegistryPath source,
        RegistryPath destination,
        int depth,
        string operation,
        List<RegistryOperationException> failures)
    {
        if (depth >= MaxSubtreeDepth)
        {
            throw new RegistryOperationException(
                operation,
                destination,
                ErrorAccessDenied,
                $"The copy stops at '{destination.ToAbbreviatedString()}' because it is nested {MaxSubtreeDepth} levels deep.");
        }

        foreach (RegistryValueInfo value in reader.EnumerateValues(source))
        {
            SetValue(destination, value.Name, value.Type, value.Data);
        }

        foreach (string name in reader.EnumerateSubKeyNames(source))
        {
            RegistryPath sourceChild;
            RegistryPath destinationChild;
            try
            {
                sourceChild = source.AppendEnumeratedName(name);
                destinationChild = destination.AppendEnumeratedName(name);
            }
            catch (ArgumentException)
            {
                // A name the path cannot hold, such as one with a NUL (error 123). The siblings are still copied.
                failures.Add(new RegistryOperationException(
                    operation,
                    destination,
                    ErrorInvalidName,
                    "A subkey name that the registry path cannot hold was not copied."));
                continue;
            }

            CreateKey(destinationChild, reader.GetKeyInfo(sourceChild).ClassName);
            CopyKeyContents(reader, sourceChild, destinationChild, depth + 1, operation, failures);
        }

        // The owner is written before the DACL, and the DACL is written last. A restrictive copied DACL then cannot stop
        // the children from being created, and the owner write runs under the rights the key was created with.
        CopyOwnerBestEffort(reader, source, destination);
        byte[] descriptor = reader.GetKeySecurity(source, RegistrySecurityInformation.Dacl);
        SetKeySecurity(destination, RegistrySecurityInformation.Dacl, descriptor);
    }

    /// <summary>
    /// Copies the owner when the token may set it (writer section J3). A source owner that cannot be read, or an owner
    /// change that is refused (another SID without SeRestorePrivilege, for example), leaves the owner the destination
    /// was created with. The refusal is not reported, which is a declared difference.
    /// </summary>
    private void CopyOwnerBestEffort(RegistryReader reader, RegistryPath source, RegistryPath destination)
    {
        byte[] owner;
        try
        {
            owner = reader.GetKeySecurity(source, RegistrySecurityInformation.Owner);
        }
        catch (RegistryOperationException)
        {
            return;
        }

        try
        {
            SetKeySecurity(destination, RegistrySecurityInformation.Owner, owner);
        }
        catch (RegistryOperationException)
        {
            // The owner stays as created.
        }
    }
}

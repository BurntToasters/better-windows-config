using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Bwc.Update;

namespace Bwc.Policy.Store;

/// <summary>Serializes one template-store transaction in this process and across Windows sessions.</summary>
internal static class TemplateStoreSynchronization
{
    private static readonly ConcurrentDictionary<string, object> Gates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

    internal static IDisposable Acquire(
        string storeFolder,
        ProtectedAcl acl,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(acl);
        if (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        string root = TemplateStoreChecks.Normalize(storeFolder)
            ?? throw TemplateStoreException.Refused(
                TemplateStoreFailure.StoreRootForbidden,
                "Lock",
                storeFolder ?? string.Empty,
                "the store folder is not an absolute path");
        object gate = Gates.GetOrAdd(root, static _ => new object());
        var timer = Stopwatch.StartNew();
        bool gateEntered = false;
        bool ownsMutex = false;
        Mutex? mutex = null;

        try
        {
            WaitForGate(gate, root, timer, cancellationToken);
            gateEntered = true;
            mutex = MutexAcl.Create(initiallyOwned: false, MutexName(root), out _, NewSecurity(acl));
            if (!IsProtectedFor(mutex.GetAccessControl(), acl))
            {
                throw TemplateStoreException.Refused(
                    TemplateStoreFailure.StoreAclRejected,
                    "Lock",
                    root,
                    "the named store lock has an owner or access list outside the protected ACL rules");
            }

            WaitForMutex(mutex, root, timer, cancellationToken);
            ownsMutex = true;
            return new Lease(gate, mutex);
        }
        catch (TemplateStoreException)
        {
            Cleanup(gate, gateEntered, mutex, ownsMutex);
            throw;
        }
        catch (UnauthorizedAccessException e)
        {
            Cleanup(gate, gateEntered, mutex, ownsMutex);
            throw TemplateStoreException.Refused(
                TemplateStoreFailure.StoreAclRejected,
                "Lock",
                root,
                "the protected store lock cannot be opened: " + e.Message);
        }
        catch (Exception e) when (e is System.Security.SecurityException or InvalidOperationException)
        {
            Cleanup(gate, gateEntered, mutex, ownsMutex);
            throw TemplateStoreException.Refused(
                TemplateStoreFailure.StoreAclRejected,
                "Lock",
                root,
                "the protected store lock security descriptor cannot be accepted: " + e.Message);
        }
        catch (Exception e) when (e is IOException or WaitHandleCannotBeOpenedException or ArgumentException or PlatformNotSupportedException)
        {
            Cleanup(gate, gateEntered, mutex, ownsMutex);
            throw TemplateStoreException.FromIo("Lock", root, e);
        }
        catch
        {
            Cleanup(gate, gateEntered, mutex, ownsMutex);
            throw;
        }
    }

    private static void WaitForGate(object gate, string root, Stopwatch timer, CancellationToken cancellationToken)
    {
        while (true)
        {
            ThrowIfCancelledWhileWaiting(root, cancellationToken);
            TimeSpan remaining = WaitTimeout - timer.Elapsed;
            TimeSpan slice = remaining < PollInterval ? Max(remaining, TimeSpan.Zero) : PollInterval;
            if (Monitor.TryEnter(gate, slice))
            {
                return;
            }

            ThrowIfCancelledWhileWaiting(root, cancellationToken);
            ThrowIfTimedOut(root, timer);
        }
    }

    private static void WaitForMutex(Mutex mutex, string root, Stopwatch timer, CancellationToken cancellationToken)
    {
        while (true)
        {
            ThrowIfCancelledWhileWaiting(root, cancellationToken);
            TimeSpan remaining = WaitTimeout - timer.Elapsed;
            TimeSpan slice = remaining < PollInterval ? Max(remaining, TimeSpan.Zero) : PollInterval;
            try
            {
                if (mutex.WaitOne(slice))
                {
                    return;
                }
            }
            catch (AbandonedMutexException)
            {
                // The previous process exited during a transaction. It no longer owns the mutex, so this caller does.
                return;
            }

            ThrowIfCancelledWhileWaiting(root, cancellationToken);
            ThrowIfTimedOut(root, timer);
        }
    }

    private static void ThrowIfCancelledWhileWaiting(string root, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            throw TemplateStoreException.Refused(
                TemplateStoreFailure.LockCancelled,
                "Lock",
                root,
                "the store transaction lock wait was cancelled");
        }
    }

    private static void ThrowIfTimedOut(string root, Stopwatch timer)
    {
        if (timer.Elapsed >= WaitTimeout)
        {
            throw TemplateStoreException.Refused(
                TemplateStoreFailure.LockTimeout,
                "Lock",
                root,
                "the store transaction lock was not available within " + WaitTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture) + " seconds");
        }
    }

    private static TimeSpan Max(TimeSpan left, TimeSpan right) => left > right ? left : right;

    private static void Cleanup(object gate, bool gateEntered, Mutex? mutex, bool ownsMutex)
    {
        try
        {
            if (ownsMutex)
            {
                try
                {
                    mutex!.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // Continue releasing the local gate and handle if a wait handle failed during exceptional cleanup.
                }
            }
        }
        finally
        {
            try
            {
                mutex?.Dispose();
            }
            finally
            {
                if (gateEntered)
                {
                    Monitor.Exit(gate);
                }
            }
        }
    }

    private static MutexSecurity NewSecurity(ProtectedAcl acl)
    {
        var security = new MutexSecurity();
        security.SetOwner(acl.Owner);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (SecurityIdentifier sid in acl.FullControl)
        {
            security.AddAccessRule(new MutexAccessRule(sid, MutexRights.FullControl, AccessControlType.Allow));
        }

        return security;
    }

    private static bool IsProtectedFor(MutexSecurity security, ProtectedAcl acl)
    {
        if (!security.AreAccessRulesProtected || !acl.IsTrustedOwner(security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier))
        {
            return false;
        }

        var allowed = new HashSet<SecurityIdentifier>(acl.FullControl);
        var granted = new HashSet<SecurityIdentifier>();
        AuthorizationRuleCollection rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        foreach (MutexAccessRule rule in rules)
        {
            if (rule.IsInherited
                || rule.AccessControlType != AccessControlType.Allow
                || rule.IdentityReference is not SecurityIdentifier sid
                || !allowed.Contains(sid)
                || (rule.MutexRights & MutexRights.FullControl) != MutexRights.FullControl)
            {
                return false;
            }

            granted.Add(sid);
        }

        return acl.FullControl.All(granted.Contains);
    }

    private static string MutexName(string storeFolder)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(storeFolder.ToUpperInvariant()));
        return @"Global\BwcTemplateStore_" + Convert.ToHexString(hash);
    }

    private sealed class Lease(object gate, Mutex mutex) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            try
            {
                mutex.ReleaseMutex();
            }
            finally
            {
                try
                {
                    mutex.Dispose();
                }
                finally
                {
                    Monitor.Exit(gate);
                }
            }
        }
    }
}

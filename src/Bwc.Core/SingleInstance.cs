using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

// The accept-attempt counter is the observable the backoff test checks (docs/failure-modes/core.md).
[assembly: InternalsVisibleTo("Bwc.Core.Tests")]

namespace Bwc.Core;

/// <summary>Describes how a message send ended. Only <see cref="Sent"/> means delivery.</summary>
public enum SingleInstanceSendResult
{
    /// <summary>The server accepted and read the complete message.</summary>
    Sent,

    /// <summary>No server is listening, the pipe is busy, or the pipe broke.</summary>
    ServerUnavailable,

    /// <summary>The connect or write did not finish before the timeout.</summary>
    TimedOut,

    /// <summary>The pipe ACL rejected this process.</summary>
    AccessDenied,

    /// <summary>This instance object has already been disposed.</summary>
    Disposed,

    /// <summary>The pipe could not be opened for another reason.</summary>
    Failed,
}

/// <summary>
/// A per-tool, per-user, per-integrity-level, per-install-folder single-instance gate. The first instance owns a
/// mutex and serves activation messages over a named pipe; later instances only send.
/// </summary>
public sealed partial class SingleInstance : IDisposable
{
    private const int MaxMessageBytes = 64 * 1024;
    private const int ConnectTimeoutMilliseconds = 3000;
    private const int ServerReadTimeoutMilliseconds = 1500;
    private const int AcceptRetryInitialDelayMilliseconds = 50;
    private const int AcceptRetryMaximumDelayMilliseconds = 1000;
    private const int AbnormalClientDelayMilliseconds = 25;
    private const string LocalServerName = ".";

    private readonly string _pipeName;
    private readonly Mutex? _mutex;
    private readonly bool _ownsMutex;
    private readonly bool _isFirst;
    private readonly IntegrityLevel _serverLevel;
    private readonly Func<SafePipeHandle, IntegrityLevel> _readClientLevel;
    private readonly int _ownerThreadId;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly object _serverGate = new();
    private readonly Task? _acceptTask;

    private NamedPipeServerStream? _activeServer;
    private int _disposed;
    private int _acceptAttempts;
    private int _refusedClients;

    private SingleInstance(
        string instanceName,
        string pipeName,
        Mutex? mutex,
        bool ownsMutex,
        bool isFirst,
        IntegrityLevel serverLevel,
        Func<SafePipeHandle, IntegrityLevel> readClientLevel)
    {
        InstanceName = instanceName;
        _pipeName = pipeName;
        _mutex = mutex;
        _ownsMutex = ownsMutex;
        _isFirst = isFirst;
        _serverLevel = serverLevel;
        _readClientLevel = readClientLevel;
        _ownerThreadId = Environment.CurrentManagedThreadId;

        if (isFirst)
        {
            _acceptTask = Task.Run(() => AcceptLoopAsync(_cancellation.Token));
            ObserveFaults(_acceptTask);
        }
    }

    public event Action<string>? MessageReceived;

    public bool IsFirstInstance => _isFirst;

    public string InstanceName { get; }

    /// <summary>
    /// The number of attempts the accept loop has made to create its pipe server, successful or not. Tests read it to
    /// check the backoff. It is not a product signal.
    /// </summary>
    internal int AcceptAttempts => Volatile.Read(ref _acceptAttempts);

    /// <summary>
    /// The number of clients the server disconnected because their integrity level was below its own, or could not be
    /// read. Tests read it. It is not a product signal.
    /// </summary>
    internal int RefusedClients => Volatile.Read(ref _refusedClients);

    /// <summary>
    /// The test seam: <paramref name="serverLevel"/> replaces this process's level in the client comparison, and
    /// <paramref name="readClientLevel"/> (when set) replaces the read of the connected client's level. The identity
    /// suffix still comes from the real level.
    /// </summary>
    internal static SingleInstance Create(
        string toolId,
        IntegrityLevel serverLevel,
        Func<SafePipeHandle, IntegrityLevel>? readClientLevel)
    {
        return CreateCore(toolId, serverLevel, readClientLevel ?? IntegrityNative.ReadPipeClient);
    }

    public static SingleInstance Create(string toolId)
    {
        return CreateCore(toolId, IntegrityNative.ReadCurrent(), IntegrityNative.ReadPipeClient);
    }

    private static SingleInstance CreateCore(
        string toolId,
        IntegrityLevel serverLevel,
        Func<SafePipeHandle, IntegrityLevel> readClientLevel)
    {
        AppPaths.ValidateToolId(toolId);

        string suffix = BuildIdentitySuffix();
        string instanceName = @"Local\Bwc." + toolId + "." + suffix;
        // The session id keeps two sessions of one user, or two sessions of different users, on different pipe names.
        string pipeName = "Bwc." + toolId + "." + suffix + ".s" + GetSessionId();

        Mutex? mutex = OpenMutex(instanceName, out bool createdNew);
        try
        {
            // A mutex that already exists proves nothing: any process of this user can create the name first. This
            // launch is a later instance only when the existing instance answers on the pipe.
            bool isFirst = createdNew || !ExistingInstanceAnswers(pipeName);
            if (mutex is not null && !createdNew && isFirst)
            {
                Log.Warn(
                    "SingleInstance mutex " + instanceName + " was held and nothing answered on the pipe within " +
                    ConnectTimeoutMilliseconds.ToString(CultureInfo.InvariantCulture) +
                    " ms. This launch starts as the first instance.");
            }

            return new SingleInstance(instanceName, pipeName, mutex, createdNew, isFirst, serverLevel, readClientLevel);
        }
        catch
        {
            if (createdNew)
            {
                try
                {
                    mutex?.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // The mutex was already released or is not owned by this thread.
                }
            }

            mutex?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The mutex of this instance name. Null when the name is taken by another kind of object, or by a mutex that this user may
    /// not open. Another process of the user can do that, and it must not end the start with an error: the pipe decides then.
    /// </summary>
    private static Mutex? OpenMutex(string instanceName, out bool createdNew)
    {
        try
        {
            return new Mutex(initiallyOwned: true, instanceName, out createdNew);
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException)
        {
            Log.Warn("SingleInstance mutex " + instanceName + " cannot be used, so the pipe alone decides: " + ex.Message);
            createdNew = false;
            return null;
        }
    }

    /// <summary>
    /// Sends one message to the first instance and reports a named result. The client only
    /// targets the local machine with the per-user, per-session pipe name, and it requires a
    /// server owned by the current user. It never tries the global pipe namespace, a remote
    /// server, or an impersonation token.
    /// </summary>
    public SingleInstanceSendResult TrySendMessage(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Length > MaxMessageBytes)
        {
            throw new ArgumentException(
                "Messages may not exceed " + MaxMessageBytes.ToString(CultureInfo.InvariantCulture) + " UTF-8 bytes.",
                nameof(message));
        }

        byte[] payload = Encoding.UTF8.GetBytes(message);
        if (payload.Length > MaxMessageBytes)
        {
            throw new ArgumentException(
                "Messages may not exceed " + MaxMessageBytes.ToString(CultureInfo.InvariantCulture) + " UTF-8 bytes.",
                nameof(message));
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            return SingleInstanceSendResult.Disposed;
        }

        byte[] packet = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(packet, payload.Length);
        payload.CopyTo(packet, 4);

        try
        {
            // CurrentUserOnly makes the client refuse a server that another user owns, so a squatter gets nothing.
            using var client = new NamedPipeClientStream(
                LocalServerName,
                _pipeName,
                PipeDirection.Out,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            client.Connect(ConnectTimeoutMilliseconds);
            client.Write(packet, 0, packet.Length);
            client.Flush();
            return SingleInstanceSendResult.Sent;
        }
        catch (TimeoutException ex)
        {
            SafeTrace.WriteLine("SingleInstance send timed out: " + ex.Message);
            return SingleInstanceSendResult.TimedOut;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            SafeTrace.WriteLine("SingleInstance send was denied: " + ex.Message);
            return SingleInstanceSendResult.AccessDenied;
        }
        catch (ObjectDisposedException ex)
        {
            SafeTrace.WriteLine("SingleInstance send used a disposed pipe: " + ex.Message);
            return SingleInstanceSendResult.Disposed;
        }
        catch (IOException ex)
        {
            SafeTrace.WriteLine("SingleInstance server is unavailable: " + ex.Message);
            return SingleInstanceSendResult.ServerUnavailable;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            SafeTrace.WriteLine("SingleInstance could not send a message: " + ex.Message);
            return SingleInstanceSendResult.Failed;
        }
    }

    /// <summary>
    /// Sends one message and returns true only when the first instance received it. Prefer
    /// <see cref="TrySendMessage"/> when the caller needs to distinguish failure reasons.
    /// </summary>
    public bool SendMessage(string message)
    {
        return TrySendMessage(message) == SingleInstanceSendResult.Sent;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _cancellation.Cancel();
        }
        catch (Exception ex)
        {
            SafeTrace.WriteLine("SingleInstance cancellation failed: " + ex.Message);
        }

        NamedPipeServerStream? active;
        lock (_serverGate)
        {
            active = _activeServer;
            _activeServer = null;
        }

        if (active is not null)
        {
            try
            {
                active.Dispose();
            }
            catch (Exception ex)
            {
                SafeTrace.WriteLine("SingleInstance server dispose failed: " + ex.Message);
            }
        }

        // True when the accept loop has ended, or never ran. Only then may the cancellation source be disposed now.
        bool acceptLoopEnded = _acceptTask is null;
        if (_acceptTask is not null)
        {
            try
            {
                acceptLoopEnded = _acceptTask.Wait(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                // The task completed with a fault, so the loop has ended.
                acceptLoopEnded = true;
                SafeTrace.WriteLine("SingleInstance accept loop did not stop cleanly: " + ex.Message);
            }
        }

        try
        {
            if (_ownsMutex && _ownerThreadId == Environment.CurrentManagedThreadId)
            {
                try
                {
                    _mutex?.ReleaseMutex();
                }
                catch (ApplicationException ex)
                {
                    SafeTrace.WriteLine("SingleInstance mutex release skipped: " + ex.Message);
                }
            }

            _mutex?.Dispose();
        }
        catch (Exception ex)
        {
            SafeTrace.WriteLine("SingleInstance mutex dispose failed: " + ex.Message);
        }

        if (acceptLoopEnded)
        {
            DisposeCancellationSource();
        }
        else
        {
            // The loop outlived the wait. Its token must stay valid until the loop returns, so the source is disposed
            // by a continuation when the task ends (docs/failure-modes/core.md, "Dispose ordering").
            _ = _acceptTask!.ContinueWith(
                _ => DisposeCancellationSource(),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
    }

    private void DisposeCancellationSource()
    {
        try
        {
            _cancellation.Dispose();
        }
        catch (Exception ex)
        {
            SafeTrace.WriteLine("SingleInstance cancellation dispose failed: " + ex.Message);
        }
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        int retryDelay = AcceptRetryInitialDelayMilliseconds;
        while (!token.IsCancellationRequested)
        {
            Interlocked.Increment(ref _acceptAttempts);
            NamedPipeServerStream? server = null;
            bool connectionAccepted = false;
            bool messageCompleted = false;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                lock (_serverGate)
                {
                    _activeServer = server;
                }

                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                connectionAccepted = true;
                retryDelay = AcceptRetryInitialDelayMilliseconds;

                // Read the client first, before it can exit. A client below this server's level, or one that cannot be
                // read, is disconnected without reading a byte.
                IntegrityLevel clientLevel = _readClientLevel(server.SafePipeHandle);
                if (!IntegrityPolicy.Accepts(_serverLevel, clientLevel))
                {
                    Interlocked.Increment(ref _refusedClients);
                    Log.Warn(
                        "SingleInstance refused a client of integrity level " + IntegrityPolicy.ToSuffix(clientLevel) +
                        " on a " + IntegrityPolicy.ToSuffix(_serverLevel) + " server.");

                    // Dropping the connection happens in the finally block. Pause first so a stream of refused
                    // clients cannot drive a tight loop.
                    if (!await DelayAsync(AbnormalClientDelayMilliseconds, token).ConfigureAwait(false))
                    {
                        break;
                    }

                    continue;
                }

                Task<string?> readTask = ReadMessageAsync(server, token);
                ObserveFaults(readTask);
                string? message = await readTask
                    .WaitAsync(TimeSpan.FromMilliseconds(ServerReadTimeoutMilliseconds), token)
                    .ConfigureAwait(false);

                if (message is not null)
                {
                    RaiseMessage(message);
                    messageCompleted = true;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (TimeoutException)
            {
                SafeTrace.WriteLine(
                    "SingleInstance disconnected a client that did not send a complete message within " +
                    ServerReadTimeoutMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms.");
            }
            catch (ObjectDisposedException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                SafeTrace.WriteLine("SingleInstance pipe server error: " + ex.Message);
            }
            finally
            {
                lock (_serverGate)
                {
                    if (ReferenceEquals(_activeServer, server))
                    {
                        _activeServer = null;
                    }
                }

                if (server is not null)
                {
                    try
                    {
                        server.Dispose();
                    }
                    catch (Exception ex)
                    {
                        SafeTrace.WriteLine("SingleInstance server cleanup failed: " + ex.Message);
                    }
                }
            }

            if (token.IsCancellationRequested)
            {
                break;
            }

            if (connectionAccepted && messageCompleted)
            {
                continue;
            }

            if (connectionAccepted)
            {
                // A client connected but did not deliver a complete message. Do not let a fast
                // connect and disconnect stream drive an unbounded tight loop.
                if (!await DelayAsync(AbnormalClientDelayMilliseconds, token).ConfigureAwait(false))
                {
                    break;
                }

                continue;
            }

            // Creating the server failed, most often because another process owns the pipe name.
            // Back off so the loop cannot saturate a core while the name is unavailable.
            if (!await DelayAsync(retryDelay, token).ConfigureAwait(false))
            {
                break;
            }

            retryDelay = Math.Min(retryDelay * 2, AcceptRetryMaximumDelayMilliseconds);
        }
    }

    private static void ObserveFaults(Task task)
    {
        // A timed-out read is abandoned after the server is disposed. Observe its eventual
        // fault so TaskScheduler.UnobservedTaskException cannot turn cleanup into a report.
        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static async Task<bool> DelayAsync(int milliseconds, CancellationToken token)
    {
        try
        {
            await Task.Delay(milliseconds, token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task<string?> ReadMessageAsync(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4];
        if (!await TryReadExactlyAsync(stream, header, token).ConfigureAwait(false))
        {
            return null;
        }

        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 0 || length > MaxMessageBytes)
        {
            throw new ArgumentException(
                "Pipe message length " + length.ToString(CultureInfo.InvariantCulture) + " is outside the allowed range.");
        }

        if (length == 0)
        {
            return string.Empty;
        }

        byte[] payload = new byte[length];
        if (!await TryReadExactlyAsync(stream, payload, token).ConfigureAwait(false))
        {
            return null;
        }

        return Encoding.UTF8.GetString(payload);
    }

    private static async Task<bool> TryReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken token)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset), token).ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }

    private void RaiseMessage(string message)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                MessageReceived?.Invoke(message);
            }
            catch (Exception ex)
            {
                SafeTrace.WriteLine("SingleInstance message handler failed: " + ex);
            }
        });
    }

    private static string BuildIdentitySuffix()
    {
        string sid = GetUserSid();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sid));
        string sidHash = Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
        return sidHash + "." + BuildScopeHash() + "." + GetIntegrityLevel();
    }

    /// <summary>
    /// Hashes the install folder and the effective data root chosen by <see cref="AppPaths"/>. Two copies
    /// from different folders, or two runs with different effective roots, have different keys and do not
    /// forward to each other. Two launches from the same folder and effective root share a key, so the
    /// second one activates the first.
    /// </summary>
    private static string BuildScopeHash()
    {
        string installFolder = NormalizeFolder(AppContext.BaseDirectory);
        string dataRoot = NormalizeFolder(AppPaths.BaseDirectory);
        string scope = "install=" + installFolder + "\nroot=" + dataRoot;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(scope));
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    /// <summary>The full path without a trailing separator, in upper case. Windows paths are case-insensitive.</summary>
    private static string NormalizeFolder(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant();

    /// <summary>The id of this process's session. "unknown" only if the query fails, which is not expected.</summary>
    private static string GetSessionId()
    {
        try
        {
            using Process self = Process.GetCurrentProcess();
            return self.SessionId.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            SafeTrace.WriteLine("SingleInstance could not read the session id: " + ex.Message);
            return "unknown";
        }
    }

    private static string GetUserSid()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value ?? identity.Name;
        }
        catch (Exception ex)
        {
            SafeTrace.WriteLine("SingleInstance could not read the user SID: " + ex.Message);
            return Environment.UserName;
        }
    }

    private static string GetIntegrityLevel() => IntegrityPolicy.ToSuffix(IntegrityNative.ReadCurrent());

    /// <summary>
    /// True when a server answers on the pipe: a connect with no message, bounded by the connect timeout. The server
    /// treats it as a client that sent nothing. A missing, busy, or foreign-owned pipe counts as no answer.
    /// </summary>
    private static bool ExistingInstanceAnswers(string pipeName)
    {
        try
        {
            using var probe = new NamedPipeClientStream(
                LocalServerName,
                pipeName,
                PipeDirection.Out,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            probe.Connect(ConnectTimeoutMilliseconds);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException
            or System.Security.SecurityException or InvalidOperationException or ObjectDisposedException)
        {
            SafeTrace.WriteLine("SingleInstance probe got no answer: " + ex.Message);
            return false;
        }
    }
}

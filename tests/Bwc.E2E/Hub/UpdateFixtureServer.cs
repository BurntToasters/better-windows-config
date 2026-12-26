using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Bwc.E2E.Hub;

/// <summary>
/// A loopback HTTP/1.1 server for the update fixture. It serves one manifest at a time, so a test
/// can offer a newer or an equal version between checks, and it can delay the manifest to hold the
/// progress window open. It can also stop in the middle of an installer, and answer the manifest with an error status.
/// It listens only on 127.0.0.1 and runs inside the test process.
/// </summary>
internal sealed class UpdateFixtureServer : IDisposable
{
    private const string ManifestPath = "/manifest.json";
    private const string SignaturePath = "/manifest.json.minisig";
    private static readonly TimeSpan HoldLimit = TimeSpan.FromSeconds(60);

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, byte[]> _routes = new(StringComparer.Ordinal);
    private readonly Task _accepting;
    private readonly TaskCompletionSource _firstManifestRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _manifestRequestCount;
    private volatile int _manifestDelayMilliseconds;
    private volatile TaskCompletionSource? _manifestHold;
    private volatile string? _manifestError;
    private volatile InstallerHold? _installerHold;

    public UpdateFixtureServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }

    public string BaseUrl => "http://127.0.0.1:" + Port.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The URL the Hub is pointed at. The signature URL is this URL with .minisig appended.</summary>
    public string ManifestUrl => BaseUrl + ManifestPath;

    public int ManifestRequestCount => Volatile.Read(ref _manifestRequestCount);

    /// <summary>Waits until a Hub check or download asks this fixture for its manifest.</summary>
    public bool WaitForManifestRequests(int count, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        do
        {
            if (ManifestRequestCount >= count)
            {
                return true;
            }

            if (!_firstManifestRequest.Task.Wait(TimeSpan.FromMilliseconds(100)))
            {
                continue;
            }

            Thread.Sleep(25);
        }
        while (DateTime.UtcNow < deadline);

        return ManifestRequestCount >= count;
    }

    /// <summary>How long the manifest response waits. Zero serves at once.</summary>
    public int ManifestDelayMilliseconds
    {
        get => _manifestDelayMilliseconds;
        set => _manifestDelayMilliseconds = value;
    }

    /// <summary>
    /// Holds every manifest response until <see cref="ReleaseManifest"/> is called, or until the hold limit
    /// (60 seconds) passes, so a test controls when the check can finish. The hold is for the progress window,
    /// which closes when the check ends.
    /// </summary>
    public void HoldManifest()
    {
        _manifestHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Lets the held manifest responses go out now, and later ones too, until the next hold.</summary>
    public void ReleaseManifest()
    {
        _manifestHold?.TrySetResult();
    }

    /// <summary>The status for every manifest request, such as "503 Service Unavailable". Null serves the manifest.</summary>
    public string? ManifestError
    {
        get => _manifestError;
        set => _manifestError = value;
    }

    /// <summary>
    /// Sends the first half of the next installers and then waits for <see cref="ReleaseInstaller"/>, or for the hold limit
    /// (60 seconds, which is also the limit of the helper for a silent server).
    /// </summary>
    public void HoldInstallerAtHalf()
    {
        _installerHold = new InstallerHold();
    }

    /// <summary>Waits until the first half of an installer has been sent and the rest is held back.</summary>
    public bool WaitForHeldInstaller(TimeSpan timeout) => _installerHold is { } hold && hold.Reached.Task.Wait(timeout);

    /// <summary>Lets the rest of the held installer go out now, and later installers without a stop.</summary>
    public void ReleaseInstaller()
    {
        InstallerHold? hold = _installerHold;
        _installerHold = null;
        hold?.Release.TrySetResult();
    }

    /// <summary>
    /// Serves a manifest and its signature for the next checks, and the installer file for each architecture. A test
    /// that serves bytes other than the signed ones (the refusal case) passes the changed bytes here.
    /// </summary>
    public void Offer(byte[] manifest, byte[] signature, byte[] installerX64, byte[] installerArm64)
    {
        _routes[ManifestPath] = manifest;
        _routes[SignaturePath] = signature;
        _routes["/installer-" + UpdateFixture.ArchX64 + ".exe"] = installerX64;
        _routes["/installer-" + UpdateFixture.ArchArm64 + ".exe"] = installerArm64;
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _listener.Stop();
        }
        catch (SocketException)
        {
            // The listener is already stopped.
        }

        try
        {
            _accepting.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // The accept loop ends with a cancellation when the listener stops.
        }

        _stop.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using NetworkStream stream = client.GetStream();
                string? requestLine = await ReadLineAsync(stream);
                string? line;
                do
                {
                    line = await ReadLineAsync(stream);
                }
                while (!string.IsNullOrEmpty(line));

                string target = requestLine?.Split(' ') is [_, var path, ..] ? path : string.Empty;
                int query = target.IndexOf('?', StringComparison.Ordinal);
                if (query >= 0)
                {
                    target = target[..query];
                }

                if (target == ManifestPath && ManifestDelayMilliseconds > 0)
                {
                    await Task.Delay(ManifestDelayMilliseconds, _stop.Token);
                }

                if (target == ManifestPath)
                {
                    Interlocked.Increment(ref _manifestRequestCount);
                    _firstManifestRequest.TrySetResult();
                    await WaitForReleaseAsync();
                }

                if (target == ManifestPath && ManifestError is { } error)
                {
                    await WriteResponseAsync(stream, error, Encoding.ASCII.GetBytes("no manifest"));
                }
                else if (_routes.TryGetValue(target, out byte[]? body))
                {
                    InstallerHold? hold = target.EndsWith(".exe", StringComparison.Ordinal) ? _installerHold : null;
                    await WriteResponseAsync(stream, "200 OK", body, hold);
                }
                else
                {
                    await WriteResponseAsync(stream, "404 Not Found", Encoding.ASCII.GetBytes("not found"));
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
            {
                // The client closed the connection, for example when a check is canceled.
            }
        }
    }

    /// <summary>Waits for the test to release a held manifest, until the hold limit or the server stopping.</summary>
    private async Task WaitForReleaseAsync()
    {
        TaskCompletionSource? hold = _manifestHold;
        if (hold is null)
        {
            return;
        }

        _ = await Task.WhenAny(hold.Task, Task.Delay(HoldLimit, _stop.Token));
    }

    private async Task WriteResponseAsync(NetworkStream stream, string status, byte[] body, InstallerHold? hold = null)
    {
        string header =
            "HTTP/1.1 " + status + "\r\n" +
            "Content-Type: application/octet-stream\r\n" +
            "Content-Length: " + body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\r\n" +
            "Connection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes);
        int sent = 0;
        if (hold is not null)
        {
            sent = body.Length / 2;
            await stream.WriteAsync(body.AsMemory(0, sent));
            await stream.FlushAsync();
            hold.Reached.TrySetResult();
            _ = await Task.WhenAny(hold.Release.Task, Task.Delay(HoldLimit, _stop.Token));
        }

        await stream.WriteAsync(body.AsMemory(sent));
        await stream.FlushAsync();
    }

    /// <summary>One stop in the middle of an installer: reached by the server, and released by the test.</summary>
    private sealed class InstallerHold
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static async Task<string?> ReadLineAsync(NetworkStream stream)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            int read = await stream.ReadAsync(one);
            if (read == 0)
            {
                return bytes.Count == 0 ? null : Encoding.ASCII.GetString(bytes.ToArray());
            }

            if (one[0] == '\n')
            {
                return Encoding.ASCII.GetString(bytes.ToArray()).TrimEnd('\r');
            }

            bytes.Add(one[0]);
            if (bytes.Count > 8192)
            {
                return null;
            }
        }
    }
}

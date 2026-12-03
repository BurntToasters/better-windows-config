#if BWC_E2E
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Bwc.Scm.Fake;

internal sealed class FakeScmJournal
{
    private static readonly ConcurrentDictionary<string, object> PathLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _path;
    private readonly object _sync;

    public FakeScmJournal(string? path, bool enabled = true)
    {
        _path = string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
        Enabled = enabled;
        _sync = _path is null ? new object() : PathLocks.GetOrAdd(_path, static _ => new object());
        TryInitializeEvidenceFile();
    }

    public bool Enabled { get; set; }

    public void Append(string operation, string? computerName, string? serviceName, object? recoveryProjection = null)
    {
        if (!Enabled)
        {
            return;
        }
        if (_path is null)
        {
            throw new InvalidOperationException("The E2E SCM journal path is not configured.");
        }

        // Keep entries intentionally narrow. In particular, account-change objects and password
        // characters are never passed to serialization.
        string line = JsonSerializer.Serialize(new
        {
            timestampUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            operation,
            computerName,
            serviceName,
            recoveryProjection,
        });
        lock (_sync)
        {
            File.AppendAllText(_path, line + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
    }

    private void TryInitializeEvidenceFile()
    {
        if (_path is null || Directory.Exists(_path))
        {
            return;
        }

        try
        {
            string? parent = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }
            using FileStream stream = new(_path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
        }
        catch (IOException)
        {
            // Preserve setup as non-mutating. The first operation reports the journal failure
            // before invoking a fake backend operation.
        }
        catch (UnauthorizedAccessException)
        {
            // The operation path performs the same fail-closed append before dispatch.
        }
    }
}
#endif

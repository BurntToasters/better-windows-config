namespace Bwc.Oracle.Capture.Mmc;

// The shared MMC driver needs cancellation, while session paths and restoration stay with each tool.
internal interface IMmcContext
{
    CancellationToken Token { get; }

    void ThrowIfCancelled();
}

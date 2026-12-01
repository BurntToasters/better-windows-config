namespace Bwc.UI.Console.Host;

/// <summary>One modal reservation for the console owner window.</summary>
public sealed class ConsoleModalSlot
{
    /// <summary>Whether a command currently owns the slot.</summary>
    public bool IsReserved { get; private set; }

    /// <summary>Reserves the slot when the host-specific conditions allow a modal command.</summary>
    public bool TryReserve(Func<bool> canReserve)
    {
        ArgumentNullException.ThrowIfNull(canReserve);
        if (IsReserved || !canReserve())
        {
            return false;
        }

        IsReserved = true;
        return true;
    }

    /// <summary>Releases the slot. Returns false if it was already free.</summary>
    public bool Release()
    {
        if (!IsReserved)
        {
            return false;
        }

        IsReserved = false;
        return true;
    }
}

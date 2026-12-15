using Bwc.Core;
using Bwc.UI.Console.Host;

namespace Bwc.Gpedit;

/// <summary>
/// The single modal slot owned by the editor window (docs/failure-modes/gpedit-commands.md, section 5).
/// A command reserves it before asynchronous setup and releases it after its dialog returns. A Refresh held
/// behind the reservation starts one fresh load after the last dialog closes.
/// </summary>
public sealed partial class GpeditRootView
{
    private readonly ConsoleModalSlot _modalSlot = new();

    /// <summary>Whether an entrypoint may reserve the modal owner.</summary>
    private bool ModalCommandsAllowed => !_closed && !_modalSlot.IsReserved && (!IsEditorHost || _model is not null);

    /// <summary>
    /// Reserves the owner for one policy, filter, template, frame or Help dialog. Help passes <paramref name="requireModel"/>
    /// false, so F1 gives the same Help before the first model load as after it.
    /// </summary>
    private bool TryReserveModal(bool requireModel = true)
    {
        return _modalSlot.TryReserve(() => !_closed && (!requireModel || !IsEditorHost || _model is not null));
    }

    /// <summary>Releases one dialog's reservation and starts any reload queued behind it.</summary>
    private void ReleaseModal()
    {
        if (!_modalSlot.Release())
        {
            return;
        }

        if (_closed)
        {
            _reloadPending = false;
            return;
        }

        if (_reloadPending && !_loadInFlight)
        {
            _reloadPending = false;
            try
            {
                _ = BeginLoad(initial: false);
                UpdateReadout();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _reloadPending = true;
                Log.Warn("The queued Local Group Policy Editor reload could not start: " + ex.Message);
            }
        }
    }
}

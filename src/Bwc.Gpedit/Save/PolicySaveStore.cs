using System.Diagnostics;
using Bwc.Gpedit.Editor.Dialog;
using Bwc.Gpo.Comments;
using Bwc.Gpo.Pol;
using Bwc.Gpo.Store;
using Bwc.Policy.Model;

namespace Bwc.Gpedit.Save;

/// <summary>
/// The store of the setting dialog that saves (piece G4): an edit goes through <see cref="PolicySave.Save"/> into the side
/// of the policy it was opened from, and the files are read again after every successful save, so <see cref="PolFor"/> and
/// <see cref="CommentsFor"/> always give what is on disk. A class Both policy is saved into the side of the node it was
/// opened from, because the side comes from the request and never from the class of the policy. The failure modes are in
/// docs/failure-modes/gpedit-dialog.md, section 15.
/// </summary>
internal sealed class PolicySaveStore : IPolicyEditStore
{
    private readonly GpoStore? _store;
    private readonly bool _readOnly;
    private GpoSnapshot? _snapshot;

    /// <summary>Creates the store over the policy object that the editor loaded.</summary>
    /// <param name="store">The one store of the window (it keeps the session backup), or null when none was made.</param>
    /// <param name="snapshot">The files as the editor read them, or null when the policy object could not be opened.</param>
    /// <param name="readOnly">True when the policy object cannot be changed.</param>
    internal PolicySaveStore(GpoStore? store, GpoSnapshot? snapshot, bool readOnly)
    {
        _store = store;
        _snapshot = snapshot;
        _readOnly = readOnly || store is null;
    }

    /// <summary>The files as last read: at the start, or after a successful save or partial failure.</summary>
    internal GpoSnapshot? Snapshot => Volatile.Read(ref _snapshot);

    /// <inheritdoc />
    public bool IsReadOnly => _readOnly;

    /// <inheritdoc />
    public PolDocument? PolFor(GpoSide side) => Snapshot?.Side(side).Pol;

    /// <inheritdoc />
    public CmtxDocument? CommentsFor(GpoSide side) => Snapshot?.Side(side).Comments;

    /// <inheritdoc />
    public PolicyApplyOutcome Apply(PolicyRef target, PolicyEdit? edit, string comment)
        => Apply(target, edit, comment, new PolicySaveIntent(edit is not null, Comment: true));

    /// <inheritdoc />
    public PolicyApplyOutcome Apply(PolicyRef target, PolicyEdit? edit, string comment, PolicySaveIntent intent)
        => ApplyCore(target, edit, comment, intent, baseline: null);

    /// <inheritdoc />
    public PolicyApplyOutcome Apply(PolicyRef target, PolicyEdit? edit, string comment, PolicySaveIntent intent, PolicySaveBaseline baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        return ApplyCore(target, edit, comment, intent, baseline);
    }

    private PolicyApplyOutcome ApplyCore(PolicyRef target, PolicyEdit? edit, string comment, PolicySaveIntent intent, PolicySaveBaseline? baseline)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(comment);
        if (_readOnly || _store is null)
        {
            throw new InvalidOperationException("The policy object is read-only.");
        }

        PolicySaveOutcome outcome;
        try
        {
            outcome = baseline is null
                ? PolicySave.SaveWithIntent(_store, target.Side, target.Policy, edit, comment, intent)
                : PolicySave.SaveWithBaseline(_store, target.Side, target.Policy, edit, comment, intent, baseline);
        }
        catch (GpoStoreException failure) when (failure.WrittenFiles.Count > 0)
        {
            try
            {
                // There is no rollback: publish the files that reached disk but keep the partial failure and its metadata.
                Volatile.Write(ref _snapshot, _store.Open());
            }
            catch (Exception rereadFailure) when (rereadFailure is not OutOfMemoryException)
            {
                Trace.TraceWarning($"The GPO snapshot could not be reread after a partial save: {rereadFailure.Message}");
            }

            throw;
        }

        if (outcome.Conflicts.Count > 0)
        {
            // Nothing was written, but another editor changed the field. Read the files again, so the next dialog opens on what is
            // on disk and not on the snapshot from before the conflict. A failed reread is traced and does not hide the conflict.
            try
            {
                Volatile.Write(ref _snapshot, _store.Open());
            }
            catch (Exception rereadFailure) when (rereadFailure is not OutOfMemoryException)
            {
                Trace.TraceWarning($"The GPO snapshot could not be reread after a conflict: {rereadFailure.Message}");
            }

            return new PolicyApplyOutcome([], false) { Conflicts = outcome.Conflicts };
        }

        if (!outcome.IsValid)
        {
            return new PolicyApplyOutcome(outcome.Problems, false);
        }

        if (outcome.Result is { } result)
        {
            // Re-read even after a no-op: another editor may have committed a field that this dialog did not touch.
            Volatile.Write(ref _snapshot, _store.Open());

            return new PolicyApplyOutcome([], result.Wrote, result.RefreshFailure);
        }

        return new PolicyApplyOutcome([], false);
    }
}

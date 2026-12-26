using Bwc.Gpo.Pol;
using Bwc.Gpo.Store;
using Bwc.Policy.Admx;

namespace Bwc.Policy.Model;

/// <summary>The outcome of <see cref="PolicySave.Save"/>.</summary>
/// <param name="Problems">The problems found before anything was read or written. Empty when the edit was
/// valid.</param>
/// <param name="Changed">True when the save changed a model and so wrote at least one file. False with
/// problems.</param>
/// <param name="Result">What the store wrote and refreshed, or null when there were problems.</param>
public sealed record PolicySaveOutcome(IReadOnlyList<PolicyEditProblem> Problems, bool Changed, GpoSaveResult? Result)
{
    /// <summary>True when the edit was valid and the save ran.</summary>
    public bool IsValid => Problems.Count == 0 && Conflicts.Count == 0;

    /// <summary>The fields whose current values diverged from both the baseline and the requested values.</summary>
    public IReadOnlyList<PolicySaveConflictField> Conflicts { get; init; } = [];
}

/// <summary>The original state and comment shown when an editor opened a policy.</summary>
/// <param name="State">The original state and options, or null when the policy could not be read.</param>
/// <param name="Comment">The original comment.</param>
public sealed record PolicySaveBaseline(PolicyStateSnapshot? State, string Comment);

/// <summary>A policy field that changed since the editor opened it.</summary>
public enum PolicySaveConflictField
{
    /// <summary>The policy state or one of its options changed.</summary>
    StateOptions,

    /// <summary>The policy comment changed.</summary>
    Comment,
}

/// <summary>
/// The policy fields the editor intends to replace. Each selected field uses the submitted value; each unselected field is
/// read from the fresh models under the GPO lock and is left as it is. A baseline-aware save detects divergent edits to a
/// selected field while still allowing an unchanged value or an already-applied value.
/// </summary>
public readonly record struct PolicySaveIntent(bool State, bool Comment);

/// <summary>
/// The one save every store uses for a policy edit (docs/failure-modes/policy-save.md). The contract:
/// <list type="number">
/// <item>An edit that has problems under <see cref="PolicyEditValidator"/> returns them. Nothing is read,
/// locked or written.</item>
/// <item>Otherwise one <see cref="GpoStore.Save"/> of the side runs. Inside it the edit is applied with
/// <see cref="PolicyStateWriter.Apply"/> to the models read under the lock, then the comment is set.</item>
/// <item>When the state the dialog shows, a record or the comment changed, <c>RestrictNamespacesTo</c> of the
/// policy namespace runs, as classic does on a save, so the first save writes comment.cmtx with one using
/// line even with no comment. When nothing changed it does not run, so a save that changes nothing writes
/// nothing.</item>
/// <item>An exception inside the edit (a template fault, a malformed file) leaves the files as they were,
/// because the store writes only after the edit returns.</item>
/// <item>A baseline-aware save compares each selected field with its opening value and requested value under the lock. A
/// divergent value returns the conflicting fields before any models are changed.</item>
/// <item>The files written, their order, the gpt.ini rules and the empty Registry.pol of a first save
/// follow the store.</item>
/// </list>
/// </summary>
public static class PolicySave
{
    /// <summary>Validates an edit and saves it with its comment into one side of the GPO.</summary>
    /// <param name="store">The store of the GPO folder.</param>
    /// <param name="side">The side being saved; a class Both policy is saved once per side.</param>
    /// <param name="policy">The policy definition.</param>
    /// <param name="edit">The new state and element values; null saves the comment alone.</param>
    /// <param name="comment">The comment text; empty removes the comment.</param>
    /// <param name="cancellationToken">Passed to the store; checked before its first write.</param>
    /// <returns>The problems, or whether the save changed anything and what it wrote.</returns>
    /// <exception cref="GpoStoreException">The store refused or failed (read-only, lock, malformed file,
    /// write).</exception>
    public static PolicySaveOutcome Save(
        GpoStore store,
        GpoSide side,
        PolicyDefinition policy,
        PolicyEdit? edit,
        string comment,
        CancellationToken cancellationToken = default) =>
        SaveCore(store, side, policy, edit, comment, new PolicySaveIntent(edit is not null, Comment: true), baseline: null, cancellationToken);

    /// <summary>Validates and saves only the fields selected in <paramref name="intent"/>.</summary>
    /// <param name="store">The store of the GPO folder.</param>
    /// <param name="side">The side being saved; a class Both policy is saved once per side.</param>
    /// <param name="policy">The policy definition.</param>
    /// <param name="edit">The submitted state and element values, when <see cref="PolicySaveIntent.State"/> is true.</param>
    /// <param name="comment">The submitted comment, when <see cref="PolicySaveIntent.Comment"/> is true.</param>
    /// <param name="intent">The fields changed in the editor relative to its last snapshot.</param>
    /// <param name="cancellationToken">Passed to the store; checked before its first write.</param>
    /// <returns>The problems, or whether the save changed anything and what it wrote.</returns>
    public static PolicySaveOutcome SaveWithIntent(
        GpoStore store,
        GpoSide side,
        PolicyDefinition policy,
        PolicyEdit? edit,
        string comment,
        PolicySaveIntent intent,
        CancellationToken cancellationToken = default) =>
        SaveCore(store, side, policy, edit, comment, intent, baseline: null, cancellationToken);

    /// <summary>Validates and saves selected fields, refusing a same-field edit that diverged from its baseline.</summary>
    /// <param name="store">The store of the GPO folder.</param>
    /// <param name="side">The side being saved.</param>
    /// <param name="policy">The policy definition.</param>
    /// <param name="edit">The new state and element values, when selected by <paramref name="intent"/>.</param>
    /// <param name="comment">The new comment, when selected by <paramref name="intent"/>.</param>
    /// <param name="intent">The fields changed in the editor.</param>
    /// <param name="baseline">The state and comment the editor showed when it opened this policy.</param>
    /// <param name="cancellationToken">Passed to the store; checked before its first write.</param>
    /// <returns>The validation problems, conflicting fields, or the save result.</returns>
    public static PolicySaveOutcome SaveWithBaseline(
        GpoStore store,
        GpoSide side,
        PolicyDefinition policy,
        PolicyEdit? edit,
        string comment,
        PolicySaveIntent intent,
        PolicySaveBaseline baseline,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(baseline.Comment);
        return SaveCore(store, side, policy, edit, comment, intent, baseline, cancellationToken);
    }

    private static PolicySaveOutcome SaveCore(
        GpoStore store,
        GpoSide side,
        PolicyDefinition policy,
        PolicyEdit? edit,
        string comment,
        PolicySaveIntent intent,
        PolicySaveBaseline? baseline,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(comment);
        if (intent.State && edit is null)
        {
            throw new ArgumentException("A state edit is required when the state field is selected.", nameof(edit));
        }

        if (intent.State)
        {
            var problems = PolicyEditValidator.Validate(policy, edit!);
            if (problems.Count > 0)
            {
                return new PolicySaveOutcome(problems, false, null);
            }
        }

        try
        {
            var result = store.Save(
                side,
                session => ApplyWithPolicyWriter(session, policy, edit, comment, intent, baseline),
                cancellationToken);
            return new PolicySaveOutcome([], result.Wrote, result);
        }
        catch (EditRefusedException refused)
        {
            // The writer found problems after the models were read under the lock. The throw leaves the store before its first
            // write, so no file changes (S17).
            return new PolicySaveOutcome(refused.Problems, false, null);
        }
        catch (EditConflictException conflict)
        {
            return new PolicySaveOutcome([], false, null) { Conflicts = conflict.Fields };
        }
    }

    private static void ApplyWithPolicyWriter(
        GpoEditSession session,
        PolicyDefinition policy,
        PolicyEdit? edit,
        string comment,
        PolicySaveIntent intent,
        PolicySaveBaseline? baseline)
    {
        // The policy file is always read, so a malformed one refuses a comment-only save too.
        var pol = session.Pol;
        if (baseline is not null)
        {
            IReadOnlyList<PolicySaveConflictField> conflicts = FindConflicts(session, policy, edit, comment, intent, baseline);
            if (conflicts.Count > 0)
            {
                throw new EditConflictException(conflicts);
            }
        }

        var dirty = false;
        if (intent.State)
        {
            // Classic saves when the state the dialog shows changes, even if no record is written: capture
            // K/KeyLeadingBackslash_Enable. The state it shows is read before the edit.
            var shown = PolicyStateReader.Read(policy, pol).State;
            var storedComment = intent.Comment ? session.Comments.GetComment(policy.Namespace, policy.Name) ?? string.Empty : string.Empty;
            var commentChanged = intent.Comment && !SameComment(storedComment, comment);
            var applied = PolicyStateWriter.Apply(policy, pol, edit!, commentChanged);
            if (!applied.IsValid)
            {
                throw new EditRefusedException(applied.Problems);
            }

            dirty = applied.Changed || shown != edit!.State;
        }

        if (intent.Comment)
        {
            var comments = session.Comments;
            var stored = comments.GetComment(policy.Namespace, policy.Name) ?? string.Empty;
            if (!SameComment(stored, comment))
            {
                comments.SetComment(policy.Namespace, policy.Name, comment.Length == 0 ? null : comment);
                dirty = true;
            }
        }

        // Classic rewrites the namespace list on a save that changes something (captures A/Machine_Enabled and
        // A/User_Enabled: one using line, no comment); a save that changes nothing writes nothing
        // (A/Machine_NotConfigured). A comment file that is damaged has no list to keep, so a save that leaves the comment alone
        // goes on without it and leaves the file as it is.
        if (dirty && (intent.Comment || !HasDamagedComments(session)))
        {
            session.Comments.RestrictNamespacesTo(policy.Namespace);
        }
    }

    // Only a damaged file counts. A file that another program holds can be read on the next try, and the save then keeps its
    // refusal and its reason.
    private static bool HasDamagedComments(GpoEditSession session)
    {
        try
        {
            _ = session.Comments;
            return false;
        }
        catch (GpoStoreException e) when (e.Reason == GpoStoreFailure.Malformed)
        {
            return true;
        }
    }

    private static IReadOnlyList<PolicySaveConflictField> FindConflicts(
        GpoEditSession session,
        PolicyDefinition policy,
        PolicyEdit? edit,
        string comment,
        PolicySaveIntent intent,
        PolicySaveBaseline baseline)
    {
        var conflicts = new List<PolicySaveConflictField>(2);
        if (intent.State)
        {
            PolicyStateSnapshot current = PolicyStateReader.Read(policy, session.Pol);
            PolicyStateSnapshot desired = DesiredSnapshot(policy, edit!);
            if (baseline.State is null || (!SameStateAndOptions(current, baseline.State) && !SameStateAndOptions(current, desired)))
            {
                conflicts.Add(PolicySaveConflictField.StateOptions);
            }
        }

        if (intent.Comment)
        {
            string current = session.Comments.GetComment(policy.Namespace, policy.Name) ?? string.Empty;
            if (!SameComment(current, baseline.Comment) && !SameComment(current, comment))
            {
                conflicts.Add(PolicySaveConflictField.Comment);
            }
        }

        return conflicts;
    }

    private static PolicyStateSnapshot DesiredSnapshot(PolicyDefinition policy, PolicyEdit edit)
    {
        var document = PolDocument.Create();
        var applied = PolicyStateWriter.Apply(policy, document, edit);
        if (!applied.IsValid)
        {
            throw new EditRefusedException(applied.Problems);
        }

        return PolicyStateReader.Read(policy, document);
    }

    private static bool SameStateAndOptions(PolicyStateSnapshot left, PolicyStateSnapshot right)
    {
        if (left.State != right.State || left.Elements.Count != right.Elements.Count)
        {
            return false;
        }

        foreach ((string id, ElementValue value) in left.Elements)
        {
            if (!right.Elements.TryGetValue(id, out ElementValue? other) || !SameElement(value, other))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameElement(ElementValue left, ElementValue right) => (left, right) switch
    {
        (BooleanValue a, BooleanValue b) => a.Checked == b.Checked,
        (NumberValue a, NumberValue b) => a.Number == b.Number,
        (TextValue a, TextValue b) => string.Equals(a.Text, b.Text, StringComparison.Ordinal),
        (MultiTextValue a, MultiTextValue b) => a.Lines.SequenceEqual(b.Lines, StringComparer.Ordinal),
        (ChoiceValue a, ChoiceValue b) => a.ItemIndex == b.ItemIndex,
        (ListValue a, ListValue b) => a.Entries.SequenceEqual(b.Entries),
        _ => false,
    };

    // The file holds a carriage return as it is (C/Comment_MultiLine) and an XML reader hands it back as a line feed, so a
    // comment typed with CR LF and the same comment read from the file are the same comment.
    private static bool SameComment(string stored, string typed) =>
        string.Equals(NormalizeLineEnds(stored), NormalizeLineEnds(typed), StringComparison.Ordinal);

    private static string NormalizeLineEnds(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private sealed class EditRefusedException(IReadOnlyList<PolicyEditProblem> problems) : Exception("The policy writer refused the edit.")
    {
        public IReadOnlyList<PolicyEditProblem> Problems { get; } = problems;
    }

    private sealed class EditConflictException(IReadOnlyList<PolicySaveConflictField> fields) : Exception("The policy changed since the editor opened it.")
    {
        public IReadOnlyList<PolicySaveConflictField> Fields { get; } = fields;
    }
}

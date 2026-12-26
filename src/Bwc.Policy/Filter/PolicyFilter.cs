using Bwc.Policy.Admx;
using Bwc.Policy.Model;

namespace Bwc.Policy.Filter;

/// <summary>One policy as the filter sees it: the definition, its state in one hive and its comment.</summary>
/// <param name="Policy">The definition.</param>
/// <param name="State">The state in the hive being listed, or null when it could not be read.</param>
/// <param name="Comment">The comment of the policy in that hive, or null when it has none or could not be read.</param>
public readonly record struct FilterSubject(PolicyDefinition Policy, PolicyStateSnapshot? State, string? Comment);

/// <summary>The subjects that match and the number given.</summary>
/// <param name="Shown">The matching subjects in the order given.</param>
/// <param name="Total">The number of subjects given, for the status line (Oracle admtmpl.dll.mui:3124 to 3126).</param>
public sealed record FilterResult(IReadOnlyList<FilterSubject> Shown, int Total);

/// <summary>
/// The predicate of the Filter Options dialog. Pure: it reads the subject and the options it was built from. The rules are
/// in docs/failure-modes/policy-filter.md.
/// </summary>
public sealed class PolicyFilter
{
    private const int CancellationStride = 256;

    private readonly FilterOptions options;
    private readonly IReadOnlyList<string> words;
    private readonly string phrase;
    private readonly HashSet<string> platforms;

    private PolicyFilter(FilterOptions options)
    {
        this.options = options;
        words = FilterRules.SplitWords(options.Keyword.Text);
        phrase = FilterRules.CollapseWhiteSpace(options.Keyword.Text ?? string.Empty);
        platforms = new HashSet<string>(options.Requirements.PlatformKeys ?? [], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The options this filter was built from.</summary>
    public FilterOptions Options => options;

    /// <summary>Builds a filter. Returns false and the problems when the options cannot be applied.</summary>
    public static bool TryCreate(FilterOptions options, out PolicyFilter? filter, out IReadOnlyList<FilterProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(options);
        problems = options.Validate();
        filter = problems.Count == 0 ? new PolicyFilter(options with { Requirements = Copy(options.Requirements) }) : null;
        return filter is not null;
    }

    /// <summary>True when the subject passes every enabled part.</summary>
    public bool Matches(FilterSubject subject)
    {
        var policy = subject.Policy ?? throw new ArgumentNullException(nameof(subject));
        return MatchesManaged(policy)
            && MatchesConfigured(subject.State)
            && MatchesCommented(subject.Comment)
            && MatchesKeyword(policy, subject.Comment)
            && MatchesRequirements(policy);
    }

    /// <summary>Filters the subjects. Checks the token once per 256 subjects and returns nothing when cancelled.</summary>
    public FilterResult Apply(IEnumerable<FilterSubject> subjects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subjects);
        var shown = new List<FilterSubject>();
        var total = 0;
        foreach (var subject in subjects)
        {
            if (total++ % CancellationStride == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (Matches(subject))
            {
                shown.Add(subject);
            }
        }

        return new FilterResult(shown, total);
    }

    private static RequirementsFilter Copy(RequirementsFilter requirements) =>
        requirements with { PlatformKeys = (requirements.PlatformKeys ?? []).ToArray() };

    private bool MatchesManaged(PolicyDefinition policy) =>
        options.Managed == FilterTriState.Any || FilterRules.IsManagedKey(policy.Key) == (options.Managed == FilterTriState.Yes);

    private bool MatchesConfigured(PolicyStateSnapshot? state)
    {
        if (options.Configured == FilterTriState.Any)
        {
            return true;
        }

        // A state that could not be read is neither Yes nor No.
        return state is not null && (state.State != PolicyState.NotConfigured) == (options.Configured == FilterTriState.Yes);
    }

    private bool MatchesCommented(string? comment) =>
        options.Commented == FilterTriState.Any || FilterRules.HasComment(comment) == (options.Commented == FilterTriState.Yes);

    private bool MatchesKeyword(PolicyDefinition policy, string? comment)
    {
        var keyword = options.Keyword;
        if (!keyword.Enabled)
        {
            return true;
        }

        var texts = new List<string>(3);
        AddText(texts, keyword.InTitle, policy.DisplayName);
        AddText(texts, keyword.InHelpText, policy.ExplainText);
        AddText(texts, keyword.InComment, comment);
        if (texts.Count == 0)
        {
            return false;
        }

        switch (keyword.Mode)
        {
            case KeywordMatchMode.Exact:
                return texts.Any(ExactContains);
            case KeywordMatchMode.All:
                // Every word in one text. F/Filter_Options operation 54 (words "policy sort" in the title and the help text)
                // hides every policy.
                return texts.Any(t => words.All(w => Contains(t, w)));
            default:
                return words.Any(w => texts.Any(t => Contains(t, w)));
        }
    }

    private bool ExactContains(string text) => Contains(FilterRules.CollapseWhiteSpace(text), phrase);

    // Case does not count (F/Filter_Options operation 34) and a word may stand inside a longer one.
    private static bool Contains(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);

    private static void AddText(List<string> texts, bool within, string? text)
    {
        if (within && !string.IsNullOrEmpty(text))
        {
            texts.Add(text);
        }
    }

    private bool MatchesRequirements(PolicyDefinition policy)
    {
        if (!options.Requirements.Enabled)
        {
            return true;
        }

        if (policy.SupportedOn is null)
        {
            return false;
        }

        // A policy has one platform, so All passes only when that one is the whole selection.
        var key = PlatformList.KeyOf(policy.SupportedOn);
        return options.Requirements.Mode == PlatformMatchMode.Any
            ? platforms.Contains(key)
            : platforms.All(p => string.Equals(p, key, StringComparison.OrdinalIgnoreCase));
    }
}

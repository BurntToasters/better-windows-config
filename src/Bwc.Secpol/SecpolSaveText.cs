using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AccountPolicies;

namespace Bwc.Secpol;

/// <summary>
/// The sentences for a save that did not work. Every sheet takes them from here, so that no page shows the name of a
/// status, an operation or an exception of the app. These names go to the log.
/// </summary>
internal static class SecpolSaveText
{
    /// <summary>
    /// Says why a save did not work. Check <see cref="SecurityPolicyApplyResult.RolledBack"/> before
    /// <see cref="SecurityPolicyApplyResult.Wrote"/>: after a rollback the old files are back, so the sheet keeps the edit
    /// and the page stays changed. For a stale revision a sheet that shows the new values says so itself.
    /// </summary>
    public static string Failure(SecurityPolicyApplyResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        SecurityPolicyValidationError? refusal = result.Validation?.Errors.FirstOrDefault();
        SecurityPolicyNativeErrorCode? code = result.Error?.NativeErrorCode;
        Log.Warn($"A save of {result.Family} ended with {result.Status}. Wrote={result.Wrote}, rolled back={result.RolledBack}, " +
            $"refusal={refusal?.Code}, error={result.Error?.Operation} {code?.Kind} {code?.Code}.");
        if (result.RolledBack)
        {
            return WithCode(SecpolStrings.Get("ApplyRolledBack"), code);
        }

        return WithCode(result.Status switch
        {
            // A provider gives this status also when Windows refused to write the file. The value is not to blame then.
            SecurityPolicyApplyStatus.ValidationRefused when refusal is null && code?.Kind is SecurityPolicyNativeErrorKind.Win32 =>
                SecpolStrings.Get("ApplyUnknownFailure"),
            SecurityPolicyApplyStatus.ValidationRefused => Refusal(refusal),
            SecurityPolicyApplyStatus.StaleRevision => SecpolStrings.Get("ApplyChangedElsewhere"),
            SecurityPolicyApplyStatus.AccessDenied => SecpolStrings.Get("ApplyAccessDenied"),
            SecurityPolicyApplyStatus.Cancelled => SecpolStrings.Get("ApplyCancelled"),
            SecurityPolicyApplyStatus.PartialFailure when !result.Wrote && IsAccessDenied(code) =>
                SecpolStrings.Get("ApplyAccessDenied"),
            SecurityPolicyApplyStatus.PartialFailure => SecpolStrings.Get(result.Wrote
                ? "ApplyPartialFailure"
                : "ApplyPartialFailureWithoutWrite"),
            _ => SecpolStrings.Get("ApplyUnknownFailure"),
        }, code);
    }

    /// <summary>Says why a save did not work when the provider threw instead of giving a result.</summary>
    public static string Failure(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        SecurityPolicyNativeErrorCode? code = (error as SecurityPolicyException)?.NativeErrorCode;
        Log.Warn($"A security policy save failed with {error.GetType().Name} {code?.Kind} {code?.Code}.");
        return WithCode(
            SecpolStrings.Get(error is OperationCanceledException ? "ApplyCancelled"
                : IsAccessDenied(code) ? "ApplyAccessDenied"
                : "ApplyUnknownFailure"),
            code);
    }

    /// <summary>
    /// Adds the error number of Windows. A code of the app itself is a name such as "FixtureReadbackFailed" and says
    /// nothing to a user, so it is left out.
    /// </summary>
    public static string WithCode(string text, SecurityPolicyNativeErrorCode? code) => code?.Kind switch
    {
        SecurityPolicyNativeErrorKind.Win32 => SecpolStrings.Format("ApplyErrorCodeFormat", text, code.Code),
        SecurityPolicyNativeErrorKind.HResult => SecpolStrings.Format(
            "ApplyErrorCodeFormat",
            text,
            code.Code.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? code.Code : "0x" + code.Code),
        _ => text,
    };

    private static string Refusal(SecurityPolicyValidationError? refusal)
    {
        if (refusal is not { Rule: { } rule, EntryId: { } entryId, RelatedEntryId: { } relatedEntryId })
        {
            return SecpolStrings.Get("ApplyValidationRefused");
        }

        // The rule could not be checked, because Windows did not say what one of the two settings is.
        if (refusal.Code == SecurityPolicyValidationErrorCode.MissingEntry)
        {
            return SecpolStrings.Format(
                "RuleNotCheckedFormat",
                AccountPolicyProvider.GetDisplayName(entryId),
                AccountPolicyProvider.GetDisplayName(relatedEntryId));
        }

        return rule switch
        {
            // The two settings come in the order in which the sentence names them, not in the order of the edit.
            SecurityPolicyCrossFieldRule.MinimumPasswordAgeBelowMaximum => SecpolStrings.Format(
                "RulePasswordAgeFormat",
                AccountPolicyProvider.GetDisplayName("password.minimum-age"),
                AccountPolicyProvider.GetDisplayName("password.maximum-age")),
            SecurityPolicyCrossFieldRule.LongPasswordNeedsRelaxedLimit => SecpolStrings.Format(
                "RulePasswordLengthFormat",
                AccountPolicyProvider.GetDisplayName("password.minimum-length"),
                AccountPolicyProvider.GetDisplayName("password.relax-minimum-length-limits")),
            SecurityPolicyCrossFieldRule.LockoutDurationNotBelowResetTime => SecpolStrings.Format(
                "RuleLockoutDurationFormat",
                AccountPolicyProvider.GetDisplayName("lockout.duration"),
                AccountPolicyProvider.GetDisplayName("lockout.reset-counter-after")),
            _ => SecpolStrings.Get("ApplyValidationRefused"),
        };
    }

    private static bool IsAccessDenied(SecurityPolicyNativeErrorCode? code) => code switch
    {
        { Kind: SecurityPolicyNativeErrorKind.Win32 } => code.Code == "5",
        { Kind: SecurityPolicyNativeErrorKind.HResult } => code.Code.EndsWith("80070005", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };
}

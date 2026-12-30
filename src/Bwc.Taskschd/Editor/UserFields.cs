using Bwc.TaskScheduler;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Taskschd.Editor;

/// <summary>"Any user" or one user, for a trigger that fires for a session.</summary>
internal sealed class UserFields
{
    internal const int ChangeCommand = 41;
    private readonly IClassicPageHost _host;
    private readonly string _prefix;
    private readonly RadioButton _any;
    private readonly RadioButton _specific;
    private readonly Button _change;
    private string _user = string.Empty;

    internal UserFields(IClassicPageHost host, string prefix)
    {
        _host = host;
        _prefix = prefix;
        _any = host.PageControl<RadioButton>(prefix + "AnyUser");
        _specific = host.PageControl<RadioButton>(prefix + "SpecificUser");
        _change = host.PageControl<Button>(prefix + "ChangeUser");
        _any.Checked += (_, _) => _change.IsEnabled = false;
        _specific.Checked += (_, _) => _change.IsEnabled = true;
    }

    /// <summary>The user of the choice, or an empty text for any user.</summary>
    internal string UserId => _specific.IsChecked == true ? _user : string.Empty;

    internal static ClassicControlDefinition[] Template(EditorLayout layout) =>
    [
        layout.Radio("AnyUser", 12, 6, 150),
        layout.Radio("SpecificUser", 12, 37, 143),
        layout.Shown("UserText", "SpecificUser", 168, 39, 221),
        layout.Push(ChangeCommand, "ChangeUser", 395, 34, 143, 27),
    ];

    /// <summary>
    /// Shows a stored user. The suggestion is the user that "Specific user" starts with. Without a stored choice (null) a
    /// normal user starts with that one, because Windows refuses "Any user" (failure mode C15).
    /// </summary>
    internal void Load(string? userId, string suggestion)
    {
        bool isSpecific = userId is null ? !Environment.IsPrivilegedProcess : userId.Length > 0;
        _any.IsChecked = !isSpecific;
        _specific.IsChecked = isSpecific;
        _change.IsEnabled = isSpecific;
        Show(userId is { Length: > 0 } ? userId : suggestion);
    }

    internal void Show(string userId)
    {
        _user = userId;
        _host.PageControl<TextBox>(_prefix + "UserText").Text = TaskText.Account(userId);
    }

    /// <summary>Keeps the choice when the kind of the trigger changes (failure mode C3).</summary>
    internal void TakeFrom(UserFields? other)
    {
        if (other is not null)
        {
            Load(other.UserId, other._user);
        }
    }

    internal EditProblem? Check() =>
        _specific.IsChecked == true && _user.Length == 0 ? EditProblem.From("TriggerProblemUser", _change) : null;
}

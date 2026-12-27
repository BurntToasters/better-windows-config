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

    /// <summary>Shows a stored user. The suggestion is the user that "Specific user" starts with.</summary>
    internal void Load(string userId, string suggestion)
    {
        _any.IsChecked = userId.Length == 0;
        _specific.IsChecked = userId.Length > 0;
        _change.IsEnabled = userId.Length > 0;
        Show(userId.Length > 0 ? userId : suggestion);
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

using Bwc.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Bwc.UI.Dialogs;

/// <summary>A classic dialog frame with independently scoped pages and Apply tracking.</summary>
public abstract class ClassicPropertySheet : ClassicDialog
{
    /// <summary>The Win32 control id used by the frame's Apply button.</summary>
    public const int ApplyButtonId = 12321;

    private readonly HashSet<int> _dirtyPages = [];
    private readonly Button _applyButton;
    private readonly Button _okButton;
    private readonly Button _cancelButton;
    private readonly int _pageCount;
    private bool _isApplying;

    /// <summary>Creates a property sheet from a frame template and its ordered page templates.</summary>
    protected ClassicPropertySheet(ClassicPropertySheetDefinition definition)
        : base(GetFrameTemplate(definition))
    {
        try
        {
            _pageCount = definition.Pages.Count;
            foreach (ClassicPropertySheetPageDefinition page in definition.Pages)
            {
                ArgumentNullException.ThrowIfNull(page);
                AddPage(page.Template, page.X, page.Y, page.Title);
            }

            _applyButton = RequireControl<Button>(ApplyButtonIdAutomationId(definition.FrameTemplate));
            _okButton = RequireControl<Button>(ButtonAutomationId(definition.FrameTemplate, 1));
            _cancelButton = RequireControl<Button>(ButtonAutomationId(definition.FrameTemplate, 2));
            _applyButton.IsEnabled = false;
        }
        catch
        {
            ReleaseAfterConstructorFailure();
            throw;
        }
    }

    /// <summary>Prevents title-bar close while an asynchronous page commit is running.</summary>
    protected override bool IsCloseAllowed() => !_isApplying;

    /// <summary>Returns whether the page has uncommitted changes.</summary>
    protected bool IsPageDirty(int pageIndex) => _dirtyPages.Contains(ValidatePageIndex(pageIndex));

    /// <summary>Marks one page dirty or clean and updates the frame's Apply button.</summary>
    protected void SetPageDirty(int pageIndex, bool dirty = true)
    {
        int validatedIndex = ValidatePageIndex(pageIndex);
        if (dirty)
        {
            _dirtyPages.Add(validatedIndex);
        }
        else
        {
            _dirtyPages.Remove(validatedIndex);
        }

        // During an apply the apply owns the Apply button and refreshes it when it ends.
        if (!_isApplying)
        {
            _applyButton.IsEnabled = _dirtyPages.Count > 0;
        }
    }

    /// <summary>Commits one dirty page. Return false to keep the page dirty and leave the sheet open.</summary>
    protected virtual bool OnApplyPage(int pageIndex) => true;

    /// <summary>Commits one dirty page without blocking the dialog dispatcher.</summary>
    protected virtual Task<bool> OnApplyPageAsync(int pageIndex) => Task.FromResult(OnApplyPage(pageIndex));

    /// <summary>Runs after dirty pages have applied when the user invokes OK. Return false to keep the sheet open.</summary>
    protected virtual bool OnOk() => true;

    /// <summary>Runs when the user invokes Cancel. Return false to keep the sheet open.</summary>
    protected virtual bool OnCancel() => true;

    /// <summary>Runs after an asynchronous apply completes and page controls have been reenabled.</summary>
    protected virtual void OnApplyCompleted()
    {
    }

    /// <summary>Routes the frame's OK, Cancel and Apply commands through the page hooks.</summary>
    protected override void OnCommand(int id, string automationId)
    {
        if (_isApplying)
        {
            return;
        }

        switch (id)
        {
            case 1:
                ApplyDirtyPagesAsync(closeAfterApply: true).Forget("property sheet OK");
                return;
            case 2:
                if (OnCancel())
                {
                    Cancel();
                }

                return;
            case ApplyButtonId:
                ApplyDirtyPagesAsync(closeAfterApply: false).Forget("property sheet Apply");
                return;
            default:
                base.OnCommand(id, automationId);
                return;
        }
    }

    /// <summary>Handles property-sheet page switching before the dialog's shared keyboard behavior.</summary>
    protected override bool OnDialogKey(VirtualKey key, bool control, bool shift)
    {
        if (_isApplying && control && key is VirtualKey.Tab or VirtualKey.PageUp or VirtualKey.PageDown)
        {
            return true;
        }

        if (!control || _pageCount < 2)
        {
            return false;
        }

        int direction;
        if (key == VirtualKey.Tab)
        {
            direction = shift ? -1 : 1;
        }
        else if (key == VirtualKey.PageUp)
        {
            direction = -1;
        }
        else if (key == VirtualKey.PageDown)
        {
            direction = 1;
        }
        else
        {
            return false;
        }

        ActivePageIndex = (ActivePageIndex + direction + _pageCount) % _pageCount;
        return true;
    }

    private async Task ApplyDirtyPagesAsync(bool closeAfterApply)
    {
        if (_isApplying)
        {
            return;
        }

        _isApplying = true;

        // The controls are off during the apply, and WinUI takes the focus away from a control that is turned off.
        ClassicHostedControl? focused = FocusedHosted();
        SetPagesEnabled(false);
        _okButton.IsEnabled = false;
        _cancelButton.IsEnabled = false;
        _applyButton.IsEnabled = false;
        bool accepted = false;
        int applyingPage = -1;
        Exception? failure = null;
        try
        {
            foreach (int pageIndex in _dirtyPages.Order().ToArray())
            {
                applyingPage = pageIndex;
                if (!await OnApplyPageAsync(pageIndex))
                {
                    return;
                }

                _dirtyPages.Remove(pageIndex);
            }

            accepted = closeAfterApply && OnOk();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            failure = exception;
            Log.Warn($"A property sheet page apply failed ({exception.GetType().Name}).");
        }
        finally
        {
            _isApplying = false;
            SetPagesEnabled(true);
            _okButton.IsEnabled = true;
            _cancelButton.IsEnabled = true;
            _applyButton.IsEnabled = _dirtyPages.Count > 0;
            if (!accepted)
            {
                RestoreFocus(focused);
            }

            OnApplyCompleted();
        }

        if (failure is not null)
        {
            // The sheet stays open. The page that failed is selected, so the message is about the page the user sees.
            await ShowApplyFailureAsync(applyingPage, failure);
            return;
        }

        if (accepted)
        {
            Accept();
        }
    }

    /// <summary>Gives the focus back after an apply that leaves the sheet open, or to OK when the control is off now.</summary>
    private void RestoreFocus(ClassicHostedControl? hosted)
    {
        if (hosted is null || !TryFocus(hosted))
        {
            _ = _okButton.Focus(FocusState.Programmatic);
        }
    }

    private async Task ShowApplyFailureAsync(int pageIndex, Exception failure)
    {
        if (pageIndex >= 0)
        {
            ActivePageIndex = pageIndex;
        }

        ErrorDialog error = ErrorDialog.ForMessage(Title, failure.Message);
        _ = await error.ShowAsync(DialogWindowHandle);
    }

    private int ValidatePageIndex(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= _pageCount)
        {
            throw new ArgumentOutOfRangeException(nameof(pageIndex));
        }

        return pageIndex;
    }

    private static ClassicDialogDefinition GetFrameTemplate(ClassicPropertySheetDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(definition.FrameTemplate);
        if (definition.Pages is null || definition.Pages.Count == 0)
        {
            throw new ArgumentException("A property sheet needs at least one page.", nameof(definition));
        }

        ValidateFrameButtons(definition.FrameTemplate);
        return definition.FrameTemplate;
    }

    private static void ValidateFrameButtons(ClassicDialogDefinition frame)
    {
        ClassicControlDefinition[] buttons = frame.Controls
            .Where(control => control.Kind == ClassicControlKind.Button)
            .ToArray();
        if (buttons.GroupBy(button => button.Id).Any(group => group.Count() > 1))
        {
            throw new ArgumentException("Property sheet frame button ids must be unique.", nameof(frame));
        }

        RequireButton(buttons, 1, isDefault: true);
        RequireButton(buttons, 2, isDefault: false);
        ClassicControlDefinition apply = RequireButton(buttons, ApplyButtonId, isDefault: false);
        if (!apply.Disabled)
        {
            throw new ArgumentException("A property sheet's Apply button must start disabled.", nameof(frame));
        }
    }

    private static ClassicControlDefinition RequireButton(
        IReadOnlyList<ClassicControlDefinition> buttons,
        int id,
        bool isDefault)
    {
        ClassicControlDefinition? button = buttons.FirstOrDefault(item => item.Id == id);
        if (button is null || button.IsDefault != isDefault || string.IsNullOrEmpty(button.AutomationId))
        {
            throw new ArgumentException($"A property sheet frame needs a {(isDefault ? "default " : string.Empty)}button with id {id}.");
        }

        return button;
    }

    private static string ApplyButtonIdAutomationId(ClassicDialogDefinition frame) =>
        frame.Controls.First(control => control.Kind == ClassicControlKind.Button && control.Id == ApplyButtonId).AutomationId;

    private static string ButtonAutomationId(ClassicDialogDefinition frame, int id) =>
        frame.Controls.First(control => control.Kind == ClassicControlKind.Button && control.Id == id).AutomationId;
}

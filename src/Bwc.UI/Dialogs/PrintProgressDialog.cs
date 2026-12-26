namespace Bwc.UI.Dialogs;

/// <summary>
/// Classic print progress dialog (RT_DIALOG 105). The client is 154 x 49 DLU. Cancel is the default button, as the
/// template declares. The host shows it owned by the main window while the job runs, and closes it when the job
/// ends. Cancel runs the callback once; the job then stops through its abort proc.
/// </summary>
public sealed class PrintProgressDialog : CancelProgressDialog
{
    /// <summary>Creates the progress dialog. The texts come from the caller's resources.</summary>
    public PrintProgressDialog(string caption, string printingText, string cancelText, Action? onCancel)
        : this(ClassicDialogTemplates.PrintProgress(caption, printingText, cancelText), onCancel)
    {
        ArgumentException.ThrowIfNullOrEmpty(caption);
        ArgumentNullException.ThrowIfNull(printingText);
        ArgumentNullException.ThrowIfNull(cancelText);
    }

    private PrintProgressDialog(ClassicDialogDefinition template, Action? onCancel)
        : base(template.Caption, template.WidthDlu, template.HeightDlu, onCancel)
    {
        _ = AddControl(template.Controls[1]);
        _ = AddControl(template.Controls[0]);
    }
}

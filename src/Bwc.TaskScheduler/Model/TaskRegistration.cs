namespace Bwc.TaskScheduler;

/// <summary>
/// Who made the task and what it is for. Author, Description and Source hold the stored text, which can be a reference to a
/// resource. The properties that end in Text hold the text for the user.
/// </summary>
public sealed class TaskRegistration
{
    private readonly XmlPart _part;

    internal TaskRegistration(XmlPart part) => _part = part;

    public string Author => _part.Text("Author");

    public string AuthorText => ResourceText.Resolve(Author);

    public string Description => _part.Text("Description");

    public string DescriptionText => ResourceText.Resolve(Description);

    public string Source => _part.Text("Source");

    /// <summary>The creation time, or null when the task does not name one.</summary>
    public TaskTime? Created => _part.Time("Date");

    public void SetAuthor(string text) => SetResolved("Author", text);

    public void SetDescription(string text) => SetResolved("Description", text);

    public void SetCreated(TaskTime time) => _part.SetTime("Date", time);

    // A reference stays as long as the user sees its text and types no other one (B21).
    private void SetResolved(string name, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string clean = XmlPart.Clean(name, text);
        if (clean != XmlPart.Clean(name, ResourceText.Resolve(_part.Text(name))))
        {
            _part.SetText(name, clean);
        }
    }
}

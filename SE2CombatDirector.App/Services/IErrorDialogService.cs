namespace SE2CombatDirector.App.Services;

/// <summary>
/// Presents user-facing non-silent error or warning dialogs without coupling ViewModels to WPF <c>MessageBox</c>.
/// </summary>
public interface IErrorDialogService
{
    void ShowError(string title, string message, string? details = null);

    void ShowWarning(string title, string message, string? details = null);

    bool Confirm(string title, string message);
}

/// <summary>
/// No-op error dialog implementation for headless unit tests and <c>--smoke-test</c> runs.
/// </summary>
public sealed class NullErrorDialogService : IErrorDialogService
{
    public static NullErrorDialogService Instance { get; } = new();

    public void ShowError(string title, string message, string? details = null)
    {
    }

    public void ShowWarning(string title, string message, string? details = null)
    {
    }

    public bool Confirm(string title, string message) => true;
}

using System.Windows;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// WPF modal <see cref="MessageBox"/> implementation of <see cref="IErrorDialogService"/>.
/// Degrades silently when no live <see cref="Application.Current"/> dispatcher exists (e.g. headless tests).
/// </summary>
public sealed class WpfErrorDialogService : IErrorDialogService
{
    public void ShowError(string title, string message, string? details = null) =>
        Show(title, message, details, MessageBoxImage.Error);

    public void ShowWarning(string title, string message, string? details = null) =>
        Show(title, message, details, MessageBoxImage.Warning);

    public bool Confirm(string title, string message)
    {
        var app = Application.Current;
        if (app is null || app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
        {
            return true;
        }

        MessageBoxResult Display()
        {
            var owner = app.MainWindow;
            return owner is not null && owner.IsLoaded
                ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question)
                : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question);
        }

        var result = app.Dispatcher.CheckAccess()
            ? Display()
            : app.Dispatcher.Invoke(Display);

        return result == MessageBoxResult.Yes;
    }

    private static void Show(string title, string message, string? details, MessageBoxImage image)
    {
        var fullMessage = string.IsNullOrWhiteSpace(details)
            ? message
            : $"{message}\n\n{details}";

        var app = Application.Current;
        if (app is null || app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
        {
            return;
        }

        void Display()
        {
            var owner = app.MainWindow;
            if (owner is not null && owner.IsLoaded)
            {
                MessageBox.Show(owner, fullMessage, title, MessageBoxButton.OK, image);
            }
            else
            {
                MessageBox.Show(fullMessage, title, MessageBoxButton.OK, image);
            }
        }

        if (app.Dispatcher.CheckAccess())
        {
            Display();
        }
        else
        {
            app.Dispatcher.Invoke(Display);
        }
    }
}

using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// MVVM abstraction over folder selection dialogs so ViewModels stay 100% decoupled from WPF <see cref="OpenFolderDialog"/>.
/// </summary>
public interface IFileDialogService
{
    string? PickFolder(string title, string? initialDirectory = null);
}

/// <summary>
/// Built-in .NET 10 WPF <see cref="OpenFolderDialog"/> implementation of <see cref="IFileDialogService"/>.
/// </summary>
public sealed class WpfFileDialogService : IFileDialogService
{
    public string? PickFolder(string title, string? initialDirectory = null)
    {
        var app = Application.Current;
        if (app is null || app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
        {
            return null;
        }

        string? ShowDialogOnSta()
        {
            var dlg = new OpenFolderDialog
            {
                Title = string.IsNullOrWhiteSpace(title) ? "Select Folder" : title,
                Multiselect = false
            };

            if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            {
                dlg.InitialDirectory = initialDirectory;
            }

            var owner = app.MainWindow;
            var accepted = owner is { IsLoaded: true }
                ? dlg.ShowDialog(owner)
                : dlg.ShowDialog();

            return accepted == true ? dlg.FolderName : null;
        }

        return app.Dispatcher.CheckAccess()
            ? ShowDialogOnSta()
            : app.Dispatcher.Invoke(ShowDialogOnSta);
    }
}

/// <summary>
/// Deterministic no-op <see cref="IFileDialogService"/> for headless unit tests and <c>--smoke-test</c> runs.
/// </summary>
public sealed class NullFileDialogService : IFileDialogService
{
    public static NullFileDialogService Instance { get; } = new();

    public string? PickFolder(string title, string? initialDirectory = null) => null;
}

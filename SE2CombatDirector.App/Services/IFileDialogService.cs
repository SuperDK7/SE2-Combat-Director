using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// MVVM abstraction over folder and file dialogs so ViewModels stay 100% decoupled from WPF dialogs (<c>A-06</c>).
/// </summary>
public interface IFileDialogService
{
    string? PickFolder(string title, string? initialDirectory = null);

    string? PickFile(string title, string filter, string? initialDirectory = null);

    string? SaveFile(string title, string filter, string defaultFileName, string? initialDirectory = null);
}

/// <summary>
/// Built-in .NET 10 WPF dialog implementation of <see cref="IFileDialogService"/>.
/// </summary>
public sealed class WpfFileDialogService : IFileDialogService
{
    public string? PickFolder(string title, string? initialDirectory = null)
    {
        return RunOnSta(() =>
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

            var owner = Application.Current?.MainWindow;
            var accepted = owner is { IsLoaded: true } ? dlg.ShowDialog(owner) : dlg.ShowDialog();
            return accepted == true ? dlg.FolderName : null;
        });
    }

    public string? PickFile(string title, string filter, string? initialDirectory = null)
    {
        return RunOnSta(() =>
        {
            var dlg = new OpenFileDialog
            {
                Title = string.IsNullOrWhiteSpace(title) ? "Select File" : title,
                Filter = string.IsNullOrWhiteSpace(filter) ? "All files (*.*)|*.*" : filter,
                CheckFileExists = true,
                Multiselect = false
            };

            if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            {
                dlg.InitialDirectory = initialDirectory;
            }

            var owner = Application.Current?.MainWindow;
            var accepted = owner is { IsLoaded: true } ? dlg.ShowDialog(owner) : dlg.ShowDialog();
            return accepted == true ? dlg.FileName : null;
        });
    }

    public string? SaveFile(string title, string filter, string defaultFileName, string? initialDirectory = null)
    {
        return RunOnSta(() =>
        {
            var dlg = new SaveFileDialog
            {
                Title = string.IsNullOrWhiteSpace(title) ? "Save File" : title,
                Filter = string.IsNullOrWhiteSpace(filter) ? "All files (*.*)|*.*" : filter,
                FileName = defaultFileName ?? string.Empty,
                AddExtension = true,
                OverwritePrompt = true
            };

            if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            {
                dlg.InitialDirectory = initialDirectory;
            }

            var owner = Application.Current?.MainWindow;
            var accepted = owner is { IsLoaded: true } ? dlg.ShowDialog(owner) : dlg.ShowDialog();
            return accepted == true ? dlg.FileName : null;
        });
    }

    private static string? RunOnSta(Func<string?> action)
    {
        var app = Application.Current;
        if (app is null || app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
        {
            return null;
        }

        return app.Dispatcher.CheckAccess()
            ? action()
            : app.Dispatcher.Invoke(action);
    }
}

/// <summary>
/// Deterministic no-op <see cref="IFileDialogService"/> for headless unit tests and <c>--smoke-test</c> runs.
/// </summary>
public sealed class NullFileDialogService : IFileDialogService
{
    public static NullFileDialogService Instance { get; } = new();

    public string? PickFolder(string title, string? initialDirectory = null) => null;

    public string? PickFile(string title, string filter, string? initialDirectory = null) => null;

    public string? SaveFile(string title, string filter, string defaultFileName, string? initialDirectory = null) => null;
}

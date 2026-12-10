using System.Windows;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// Abstracts UI-thread marshaling so ViewModels remain testable without a live WPF <see cref="Application"/> dispatcher.
/// </summary>
public interface IUiDispatcher
{
    bool CheckAccess();

    void InvokeOrPost(Action action);

    /// <summary>
    /// Always schedules <paramref name="action"/> asynchronously on the UI dispatcher when available;
    /// runs synchronously in headless test dispatchers.
    /// </summary>
    void Post(Action action);

    /// <summary>
    /// Executes <paramref name="action"/> synchronously if already on the UI thread (or when no
    /// dispatcher exists), otherwise dispatches it onto the UI thread and returns a task that
    /// completes once <paramref name="action"/> has finished.
    /// </summary>
    Task InvokeAsync(Action action);
}

public sealed class WpfUiDispatcher : IUiDispatcher
{
    public bool CheckAccess()
    {
        var dispatcher = Application.Current?.Dispatcher;
        return dispatcher is null || dispatcher.CheckAccess();
    }

    public void InvokeOrPost(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        _ = dispatcher.BeginInvoke(action);
    }

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            action();
            return;
        }

        _ = dispatcher.BeginInvoke(action);
    }

    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return dispatcher.InvokeAsync(action).Task;
    }
}

/// <summary>
/// Synchronous immediate dispatcher for headless unit tests when no UI thread marshaling is required.
/// </summary>
public sealed class NullUiDispatcher : IUiDispatcher
{
    public static NullUiDispatcher Instance { get; } = new();

    public bool CheckAccess() => true;

    public void InvokeOrPost(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        action();
    }

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        action();
    }

    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        action();
        return Task.CompletedTask;
    }
}

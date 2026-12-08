using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SE2CombatDirector.App.Services;
using Xunit;

namespace SE2CombatDirector.Tests.Infrastructure;

/// <summary>
/// Dedicated STA-thread WPF test harness that mounts real XAML views and windows with
/// <c>DarkTheme.xaml</c> and captures <see cref="PresentationTraceSources.DataBindingSource"/>
/// warnings/errors plus real <see cref="System.Windows.Controls.Primitives.RangeBase"/> slider behavior.
/// </summary>
internal static class WpfStaBindingHarness
{
    private static readonly object InitGate = new();
    private static Thread? s_staThread;
    private static Dispatcher? s_staDispatcher;
    private static ResourceDictionary? s_themeResources;

    private static Dispatcher EnsureStaDispatcher()
    {
        if (s_staDispatcher is { HasShutdownStarted: false, HasShutdownFinished: false } existing)
        {
            return existing;
        }

        lock (InitGate)
        {
            if (s_staDispatcher is { HasShutdownStarted: false, HasShutdownFinished: false } cached)
            {
                return cached;
            }

            using var ready = new ManualResetEventSlim(false);
            Dispatcher? createdDispatcher = null;

            var thread = new Thread(() =>
            {
                createdDispatcher = Dispatcher.CurrentDispatcher;
                if (Application.Current is null)
                {
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }

                s_staDispatcher = createdDispatcher;
                ready.Set();
                Dispatcher.Run();
            });

            thread.Name = "SE2CombatDirector.Tests.SingletonWpfSta";
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            ready.Wait();

            s_staThread = thread;
            return s_staDispatcher!;
        }
    }

    public static void RunOnStaThread(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _ = RunOnStaThread<object?>(() =>
        {
            action();
            return null;
        });
    }

    public static T RunOnStaThread<T>(Func<T> func)
    {
        ArgumentNullException.ThrowIfNull(func);

        var dispatcher = EnsureStaDispatcher();
        if (Thread.CurrentThread == s_staThread)
        {
            return func();
        }

        Exception? captured = null;
        T result = default!;

        dispatcher.Invoke(() =>
        {
            try
            {
                result = func();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });

        if (captured is not null)
        {
            ExceptionDispatchInfo.Capture(captured).Throw();
        }

        return result;
    }

    public static ResourceDictionary LoadDarkThemeResources()
    {
        if (Thread.CurrentThread != s_staThread)
        {
            return RunOnStaThread(LoadDarkThemeResources);
        }

        if (s_themeResources is not null)
        {
            return s_themeResources;
        }

        var uri = new Uri("/SE2CombatDirector.App;component/Styles/DarkTheme.xaml", UriKind.Relative);
        var dict = (ResourceDictionary)Application.LoadComponent(uri);
        s_themeResources = dict;
        return dict;
    }

    public static IReadOnlyList<string> MountControlAndCaptureBindingErrors(
        Func<FrameworkElement> controlFactory,
        object dataContext,
        Action<FrameworkElement>? interact = null)
    {
        ArgumentNullException.ThrowIfNull(controlFactory);

        return RunOnStaThread(() =>
        {
            var errors = new List<string>();
            var listener = new CollectingTraceListener(errors);
            var source = PresentationTraceSources.DataBindingSource;
            var prevLevel = source.Switch.Level;
            PresentationTraceSources.Refresh();
            source.Switch.Level = SourceLevels.Warning;
            source.Listeners.Add(listener);

            var host = new ContentControl
            {
                Width = 960,
                Height = 760
            };

            try
            {
                EnsureAppThemeMerged();
                host.Resources = LoadDarkThemeResources();

                var control = controlFactory();
                control.DataContext = dataContext;
                host.Content = control;

                host.Measure(new Size(960, 760));
                host.Arrange(new Rect(0, 0, 960, 760));
                host.UpdateLayout();
                FlushDispatcher();

                if (interact is not null)
                {
                    interact(control);
                    host.UpdateLayout();
                    FlushDispatcher();
                }

                return (IReadOnlyList<string>)errors;
            }
            finally
            {
                host.Content = null;
                FlushDispatcher();
                source.Listeners.Remove(listener);
                source.Switch.Level = prevLevel;
            }
        });
    }

    public static IReadOnlyList<string> MountWindowAndCaptureBindingErrors(
        Func<Window> windowFactory,
        Action<Window>? interact = null)
    {
        ArgumentNullException.ThrowIfNull(windowFactory);

        return RunOnStaThread(() =>
        {
            var errors = new List<string>();
            var listener = new CollectingTraceListener(errors);
            var source = PresentationTraceSources.DataBindingSource;
            var prevLevel = source.Switch.Level;
            PresentationTraceSources.Refresh();
            source.Switch.Level = SourceLevels.Warning;
            source.Listeners.Add(listener);

            Window? window = null;
            try
            {
                EnsureAppThemeMerged();
                window = windowFactory();
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -32000;
                window.Top = -32000;
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.Show();
                window.UpdateLayout();
                FlushDispatcher();

                if (interact is not null)
                {
                    interact(window);
                    window.UpdateLayout();
                    FlushDispatcher();
                }

                return (IReadOnlyList<string>)errors;
            }
            finally
            {
                if (window is not null)
                {
                    try
                    {
                        window.Close();
                    }
                    catch
                    {
                    }
                }

                FlushDispatcher();
                source.Listeners.Remove(listener);
                source.Switch.Level = prevLevel;
            }
        });
    }

    public static void AssertNoBindingErrors(IReadOnlyList<string> errors, string contextLabel)
    {
        Assert.True(
            errors.Count == 0,
            $"WPF data-binding warnings/errors detected in '{contextLabel}':\n{string.Join("\n", errors)}");
    }

    public static void WaitWithDispatcherPump(Task task)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.IsCompleted)
        {
            task.GetAwaiter().GetResult();
            return;
        }

        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        _ = task.ContinueWith(
            _ => dispatcher.BeginInvoke(() => frame.Continue = false),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    public static void FlushDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new DispatcherOperationCallback(_ =>
            {
                frame.Continue = false;
                return null;
            }),
            null);
        Dispatcher.PushFrame(frame);
    }

    private static void EnsureAppThemeMerged()
    {
        var theme = LoadDarkThemeResources();
        if (Application.Current is not null && !Application.Current.Resources.Contains("BoolToVis"))
        {
            Application.Current.Resources.MergedDictionaries.Add(theme);
        }
    }

    private sealed class CollectingTraceListener(List<string> messages) : TraceListener
    {
        private string _pending = string.Empty;

        public override void Write(string? message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                _pending += message;
            }
        }

        public override void WriteLine(string? message)
        {
            var full = _pending + (message ?? string.Empty);
            _pending = string.Empty;
            if (!string.IsNullOrWhiteSpace(full))
            {
                messages.Add(full.Trim());
            }
        }
    }
}

internal sealed class ImmediateUiDispatcher : IUiDispatcher
{
    public bool CheckAccess() => true;
    public void InvokeOrPost(Action action) => action();
    public void Post(Action action) => action();
    public Task InvokeAsync(Action action)
    {
        action();
        return Task.CompletedTask;
    }
}

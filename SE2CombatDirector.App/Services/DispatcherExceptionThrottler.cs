using System.Collections.Concurrent;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// Deduplicates and throttles repeated unhandled WPF dispatcher notifications per exception type
/// so cascading render or binding errors never flood the UI with repeated dialogs.
/// </summary>
public sealed class DispatcherExceptionThrottler
{
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _cooldown;
    private readonly ConcurrentDictionary<Type, long> _lastNotifiedByType = new();

    public DispatcherExceptionThrottler(TimeProvider? timeProvider = null, TimeSpan? cooldown = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _cooldown = cooldown ?? TimeSpan.FromSeconds(5);
    }

    public bool ShouldNotify(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var exceptionType = exception.GetType();
        var now = _timeProvider.GetTimestamp();

        while (true)
        {
            if (!_lastNotifiedByType.TryGetValue(exceptionType, out var previous))
            {
                if (_lastNotifiedByType.TryAdd(exceptionType, now))
                {
                    return true;
                }

                continue;
            }

            if (_timeProvider.GetElapsedTime(previous, now) < _cooldown)
            {
                return false;
            }

            if (_lastNotifiedByType.TryUpdate(exceptionType, now, previous))
            {
                return true;
            }
        }
    }
}

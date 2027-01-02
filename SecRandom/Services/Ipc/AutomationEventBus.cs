using System;
using System.Collections.Generic;
using System.Threading;

namespace SecRandom.Services.Ipc;

public sealed record AutomationEvent(long Seq, string Name, object? Data, DateTimeOffset At);

/// <summary>
/// Process-local event source for the automation event pipe. Core does not reference this:
/// only app-layer aggregation points publish here.
/// </summary>
public sealed class AutomationEventBus
{
    private long _sequence;
    private readonly HashSet<object> _visibleNotifications = new(ReferenceEqualityComparer.Instance);
    private readonly object _notificationLock = new();

    internal bool NotificationVisible
    {
        get { lock (_notificationLock) return _visibleNotifications.Count > 0; }
    }

    internal void SetNotificationVisible(object surface, bool visible)
    {
        lock (_notificationLock)
        {
            var before = _visibleNotifications.Count > 0;
            if (visible) _visibleNotifications.Add(surface);
            else _visibleNotifications.Remove(surface);
            if (before != (_visibleNotifications.Count > 0))
                Publish(NotificationVisibility.EventName, new { visible });
        }
    }

    // Capture the first state and install the handler without losing a simultaneous close.
    internal void Subscribe(Action<AutomationEvent> enqueue, bool includeNotificationState)
    {
        lock (_notificationLock)
        {
            if (includeNotificationState)
                enqueue(new AutomationEvent(Interlocked.Increment(ref _sequence), NotificationVisibility.EventName,
                    new { visible = _visibleNotifications.Count > 0 }, DateTimeOffset.Now));
            Published += enqueue;
        }
    }

    public long CurrentSequence => Interlocked.Read(ref _sequence);

    public event Action<AutomationEvent>? Published;

    public AutomationEvent Publish(string name, object? data = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var sequence = Interlocked.Increment(ref _sequence);
        var automationEvent = new AutomationEvent(sequence, name, data, DateTimeOffset.Now);
        try
        {
            Published?.Invoke(automationEvent);
        }
        catch
        {
            // An event subscriber must never break the operation that published the event.
        }

        return automationEvent;
    }
}
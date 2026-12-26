// Part of SSMP. Modified from the original by Extremelyd1 and contributors on their entity-sync branch,
// which this fork includes; not edited further in this fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-11-28: Store events in a thread-safe dictionary

using System;
using System.Collections.Concurrent;
using SSMP.Api.Eventing;

namespace SSMP.Eventing;

/// <inheritdoc />
internal class EventAggregator : IEventAggregator {
    /// <summary>
    /// Dictionary mapping event types to their <see cref="InterEvent"/> instances.
    /// </summary>
    private readonly ConcurrentDictionary<Type, InterEvent> _events = new();

    /// <inheritdoc />
    public TEventType GetEvent<TEventType>() where TEventType : InterEvent, new() {
        // GetOrAdd may run the factory more than once under contention, but only one instance is ever stored
        // and returned to all callers
        return (TEventType) _events.GetOrAdd(typeof(TEventType), _ => new TEventType());
    }
}

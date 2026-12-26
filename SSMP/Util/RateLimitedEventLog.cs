// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Diagnostics;
using System.Threading;

namespace SSMP.Util;

/// <summary>
/// Rate limited and deduplicated wrapper around <see cref="TestEventLog"/> for a single event name. At most a given
/// number of events is written per time window and an event that is identical to the previously written one within
/// the window is dropped. When events were dropped, a summary event <c>test_events_suppressed</c> with the counts is
/// written at the end of the window. Thread safe and free of Unity types, so it can be used from server code.
/// </summary>
internal class RateLimitedEventLog {
    /// <summary>
    /// The name of the event that is logged.
    /// </summary>
    private readonly string _eventName;

    /// <summary>
    /// The maximum number of events written per window.
    /// </summary>
    private readonly int _maxPerWindow;

    /// <summary>
    /// The window length in milliseconds.
    /// </summary>
    private readonly long _windowMs;

    /// <summary>
    /// Lock for the state below.
    /// </summary>
    private readonly object _lock = new();

    /// <summary>
    /// Monotonic clock.
    /// </summary>
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

    /// <summary>
    /// Start of the current window in milliseconds.
    /// </summary>
    private long _windowStart;

    /// <summary>
    /// Number of events written in the current window.
    /// </summary>
    private int _written;

    /// <summary>
    /// Number of events dropped in the current window because of the rate limit.
    /// </summary>
    private int _rateLimited;

    /// <summary>
    /// Number of events dropped in the current window because they duplicated the previous event.
    /// </summary>
    private int _duplicates;

    /// <summary>
    /// The JSON of the last written event, for deduplication.
    /// </summary>
    private string? _lastJson;

    /// <summary>
    /// Timer that writes the summary at the end of a window in which events were dropped.
    /// </summary>
    private Timer? _flushTimer;

    /// <summary>
    /// Create a rate limited event log.
    /// </summary>
    /// <param name="eventName">The name of the event.</param>
    /// <param name="maxPerSecond">The maximum number of events written per second.</param>
    public RateLimitedEventLog(string eventName, int maxPerSecond) {
        _eventName = eventName;
        _maxPerWindow = maxPerSecond;
        _windowMs = 1000;
    }

    /// <summary>
    /// Log the event with the given fields, unless it is rate limited or a duplicate.
    /// </summary>
    /// <param name="fields">The fields of the event.</param>
    public void Log(params (string Key, object? Value)[] fields) {
        string? json;
        try {
            json = TestEventLog.Build(_eventName, fields);
        } catch (Exception) {
            return;
        }

        string? summary;
        lock (_lock) {
            summary = RollWindowLocked();

            if (json == _lastJson) {
                _duplicates++;
                ScheduleFlushLocked();
                json = null;
            } else if (_written >= _maxPerWindow) {
                _rateLimited++;
                ScheduleFlushLocked();
                json = null;
            } else {
                _written++;
                _lastJson = json;
            }
        }

        if (summary != null) {
            TestEventLog.LogBuilt(summary);
        }

        if (json != null) {
            TestEventLog.LogBuilt(json);
        }
    }

    /// <summary>
    /// Start a new window if the current one has passed. Must be called with the lock held.
    /// </summary>
    /// <returns>The summary event JSON if events were dropped in the passed window, otherwise null.</returns>
    private string? RollWindowLocked() {
        var now = _stopwatch.ElapsedMilliseconds;
        if (now - _windowStart < _windowMs) {
            return null;
        }

        var summary = BuildSummaryLocked();
        _windowStart = now;
        _written = 0;
        _lastJson = null;
        return summary;
    }

    /// <summary>
    /// Build the summary event and reset the dropped counters. Must be called with the lock held.
    /// </summary>
    /// <returns>The summary event JSON, or null if nothing was dropped.</returns>
    private string? BuildSummaryLocked() {
        if (_rateLimited == 0 && _duplicates == 0) {
            return null;
        }

        var summary = TestEventLog.Build(
            "test_events_suppressed",
            ("name", _eventName),
            ("rateLimited", _rateLimited),
            ("duplicates", _duplicates),
            ("maxPerSecond", _maxPerWindow)
        );
        _rateLimited = 0;
        _duplicates = 0;
        return summary;
    }

    /// <summary>
    /// Make sure the summary is written at the end of the current window even if no further event arrives. Must be
    /// called with the lock held.
    /// </summary>
    private void ScheduleFlushLocked() {
        if (_flushTimer != null) {
            return;
        }

        var dueMs = System.Math.Max(1, _windowStart + _windowMs - _stopwatch.ElapsedMilliseconds);
        _flushTimer = new Timer(_ => Flush(), null, dueMs, Timeout.Infinite);
    }

    /// <summary>
    /// Write the summary of dropped events, if any. Called by the flush timer.
    /// </summary>
    private void Flush() {
        string? summary;
        lock (_lock) {
            _flushTimer?.Dispose();
            _flushTimer = null;
            summary = RollWindowLocked() ?? BuildSummaryLocked();
        }

        if (summary != null) {
            TestEventLog.LogBuilt(summary);
        }
    }
}

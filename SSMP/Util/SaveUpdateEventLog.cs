// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;

namespace SSMP.Util;

/// <summary>
/// Rate limited test events for save (world state) updates: <c>save_update_sent</c>, <c>save_update_received</c>
/// (client) and <c>save_update_relayed</c> (server). Each event is limited to 20 per second, with a
/// <c>test_events_suppressed</c> summary for dropped events. Free of Unity types, so it can be used from server code.
/// </summary>
internal static class SaveUpdateEventLog {
    /// <summary>
    /// The maximum number of events per second, per event name.
    /// </summary>
    private const int MaxPerSecond = 20;

    /// <summary>
    /// The maximum length of string values in the events.
    /// </summary>
    private const int MaxStringLength = 64;

    /// <summary>
    /// Log for save updates sent by this client.
    /// </summary>
    public static readonly RateLimitedEventLog Sent = new("save_update_sent", MaxPerSecond);

    /// <summary>
    /// Log for save updates received by this client.
    /// </summary>
    public static readonly RateLimitedEventLog Received = new("save_update_received", MaxPerSecond);

    /// <summary>
    /// Log for save updates processed by the server.
    /// </summary>
    public static readonly RateLimitedEventLog Relayed = new("save_update_relayed", MaxPerSecond);

    /// <summary>
    /// Convert a save value into a compact value for logging: primitives and short strings as is, enums as their name,
    /// collections as <c>"TypeName[count]"</c> and anything else as its string representation.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The value for logging.</returns>
    public static object? FormatValue(object? value) {
        switch (value) {
            case null:
                return null;
            case string str:
                return str.Length > MaxStringLength ? str.Substring(0, MaxStringLength) + "..." : str;
            case bool:
            case byte:
            case sbyte:
            case short:
            case ushort:
            case int:
            case uint:
            case long:
            case ulong:
            case float:
            case double:
                return value;
            case Enum:
                return value.ToString();
            case byte[] bytes:
                return $"byte[{bytes.Length}]";
            case IEnumerable enumerable: {
                var count = 0;
                foreach (var _ in enumerable) {
                    count++;
                }

                return $"{value.GetType().Name}[{count}]";
            }
            default:
                return value.ToString();
        }
    }
}

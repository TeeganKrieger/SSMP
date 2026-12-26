// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using SSMP.Logging;

namespace SSMP.Util;

/// <summary>
/// Emits structured, machine-readable log lines for automated testing. Every line has the form
/// <c>[SSMP-TEST] {"event":"name",...}</c> where the JSON object is written on a single line. The list of events and
/// their fields is documented in <c>docs/test-events.md</c>.
/// This class does not touch any Unity or game types, so it is safe to use from server code.
/// </summary>
internal static class TestEventLog {
    /// <summary>
    /// The prefix of every structured test log line.
    /// </summary>
    public const string Prefix = "[SSMP-TEST] ";

    /// <summary>
    /// Serializer settings used for nested values. Kept compact and culture invariant.
    /// </summary>
    private static readonly JsonSerializer Serializer = JsonSerializer.Create(new JsonSerializerSettings {
        Formatting = Formatting.None,
        Culture = CultureInfo.InvariantCulture,
        NullValueHandling = NullValueHandling.Include,
        ReferenceLoopHandling = ReferenceLoopHandling.Ignore
    });

    /// <summary>
    /// Log a structured test event with the given name and fields. The fields are written in the given order after
    /// the "event" field. Values can be primitives, strings, null, or objects/dictionaries that Newtonsoft.Json can
    /// serialize.
    /// </summary>
    /// <param name="eventName">The name of the event, written as the "event" field.</param>
    /// <param name="fields">The additional fields as key-value tuples.</param>
    public static void Log(string eventName, params (string Key, object? Value)[] fields) {
        try {
            Logger.Info(Prefix + Build(eventName, fields));
        } catch (Exception e) {
            Logger.Warn($"Could not write test event '{eventName}': {e.Message}");
        }
    }

    /// <summary>
    /// Log an event line that was already built with <see cref="Build"/>.
    /// </summary>
    /// <param name="eventJson">The JSON object string of the event.</param>
    public static void LogBuilt(string eventJson) {
        try {
            Logger.Info(Prefix + eventJson);
        } catch (Exception e) {
            Logger.Warn($"Could not write test event: {e.Message}");
        }
    }

    /// <summary>
    /// Build the compact JSON object string for an event without logging it.
    /// </summary>
    /// <param name="eventName">The name of the event.</param>
    /// <param name="fields">The additional fields as key-value tuples.</param>
    /// <returns>The JSON object as a single-line string.</returns>
    public static string Build(string eventName, params (string Key, object? Value)[] fields) {
        using var stringWriter = new StringWriter(CultureInfo.InvariantCulture);
        using var writer = new JsonTextWriter(stringWriter);
        writer.Formatting = Formatting.None;

        writer.WriteStartObject();
        writer.WritePropertyName("event");
        writer.WriteValue(eventName);

        foreach (var (key, value) in fields) {
            writer.WritePropertyName(key);
            Serializer.Serialize(writer, value);
        }

        writer.WriteEndObject();
        writer.Flush();

        return stringWriter.ToString();
    }

    /// <summary>
    /// Create a JSON-friendly position object for logging.
    /// </summary>
    /// <param name="scene">The scene name.</param>
    /// <param name="x">The x coordinate.</param>
    /// <param name="y">The y coordinate.</param>
    /// <returns>An anonymous object with scene, x and y members.</returns>
    public static object Position(string? scene, float x, float y) {
        return new { scene, x = System.Math.Round(x, 2), y = System.Math.Round(y, 2) };
    }
}

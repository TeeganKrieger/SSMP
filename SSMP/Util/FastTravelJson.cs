// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace SSMP.Util;

/// <summary>
/// Union of two encoded <c>FastTravelLocationData</c> values (JsonUtility JSON in a byte array), for the server that
/// cannot reference the game type. Per location the flags are ORed.
/// </summary>
internal static class FastTravelJson {
    /// <summary>
    /// Union of the stored and the new value; the new value if either cannot be parsed.
    /// </summary>
    public static byte[] Union(byte[] stored, byte[] incoming) {
        try {
            var a = Parse(stored);
            var b = Parse(incoming);
            if (a == null || b == null) {
                return incoming;
            }

            var list = (JArray) b["value"]!["savedData"]!;
            foreach (var entry in (JArray) a["value"]!["savedData"]!) {
                var name = (string?) entry["Name"];
                var match = list.FirstOrDefault(e => (string?) e["Name"] == name);
                if (match == null) {
                    list.Add(entry.DeepClone());
                    continue;
                }

                foreach (var flag in new[] { "HasAppeared", "IsSeen" }) {
                    if ((bool?) entry["Data"]?[flag] == true) {
                        match["Data"]![flag] = true;
                    }
                }
            }

            return Encoding.UTF8.GetBytes(b.ToString(Newtonsoft.Json.Formatting.None));
        } catch (Exception) {
            return incoming;
        }
    }

    /// <summary>
    /// The number of locations in an encoded value (a byte array with its two byte length prefix), -1 if it cannot
    /// be read.
    /// </summary>
    public static int Count(byte[]? encoded) {
        try {
            if (encoded == null || encoded.Length < 2) {
                return -1;
            }

            var json = new byte[encoded.Length - 2];
            Array.Copy(encoded, 2, json, 0, json.Length);
            return Parse(json)?["value"]?["savedData"] is JArray list ? list.Count : -1;
        } catch (Exception) {
            return -1;
        }
    }

    private static JObject? Parse(byte[] bytes) {
        if (bytes.Length == 0) {
            return null;
        }

        var obj = JObject.Parse(Encoding.UTF8.GetString(bytes));
        return obj["value"]?["savedData"] is JArray ? obj : null;
    }
}

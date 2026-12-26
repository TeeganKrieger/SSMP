// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Diagnostics;
using System.Linq;

namespace SSMP.Util;

/// <summary>
/// Helpers for diagnosing unexpected saves.
/// </summary>
internal static class SaveSlotDiagnostics {
    /// <summary>
    /// Get a short description of the current call stack (declaring type and method of the first frames, without the
    /// hook infrastructure).
    /// </summary>
    /// <returns>The frames separated by " &lt; ".</returns>
    public static string ShortStackTrace() {
        try {
            var frames = new StackTrace(2, false).GetFrames() ?? [];
            return string.Join(
                " < ",
                frames.Select(f => f.GetMethod())
                      .Where(m => m != null && m.DeclaringType != null &&
                                  !m.DeclaringType.FullName!.StartsWith("MonoMod") &&
                                  !m.Name.StartsWith("DMD<"))
                      .Take(8)
                      .Select(m => $"{m!.DeclaringType!.Name}.{m.Name}")
            );
        } catch {
            return "unavailable";
        }
    }
}

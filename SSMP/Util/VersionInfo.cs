// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Reflection;

namespace SSMP.Util;

/// <summary>
/// Identity of the running SSMP build, used to refuse players on a different version.
/// </summary>
internal static class VersionInfo {
    /// <summary>
    /// The version string: the assembly informational version, which is the version number plus the short git commit
    /// ("0.3.2.0+e321891"), with "-dirty" appended to the commit for builds with uncommitted changes. Without git at
    /// build time it is only the version number. Compared by exact match.
    /// </summary>
    public static string Current { get; } = Compute();

    private static string Compute() {
        var assembly = typeof(VersionInfo).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return string.IsNullOrEmpty(informational) ? assembly.GetName().Version.ToString() : informational!;
    }
}

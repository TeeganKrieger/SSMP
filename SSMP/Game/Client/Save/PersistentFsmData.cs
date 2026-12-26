// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-19: Added the owning component so destroyed items can be skipped
// 2026-12-21 to 2026-12-22: Added fields for script numbers, the value on room entry and destroyed items

using System;
// ReSharper disable ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.

namespace SSMP.Game.Client.Save; 

/// <summary>
/// Data class for a persistent item in the scene with the corresponding FsmInt/FsmBool.
/// </summary>
internal class PersistentFsmData {
    /// <summary>
    /// The persistent item key with the ID and scene name.
    /// </summary>
    public PersistentItemKey PersistentItemKey { get; init; }

    /// <summary>
    /// The component that owns the value. When it is destroyed (e.g. a broken or collected item), the value can no
    /// longer be read and the item is skipped.
    /// </summary>
    public UnityEngine.Object Owner { get; init; }
    
    /// <summary>
    /// Function to get the current integer value. Could be null if a boolean is used instead.
    /// </summary>
    public Func<int> GetCurrentInt { get; init; }
    /// <summary>
    /// Action to set the current integer value. Could be null if a boolean is used instead.
    /// </summary>
    public Action<int> SetCurrentInt { get; init; }
    /// <summary>
    /// Function to get the current boolean value. Could be null if an integer is used instead.
    /// </summary>
    public Func<bool> GetCurrentBool { get; init; }
    /// <summary>
    /// Action to set the current boolean value. Could be null if an integer is used instead.
    /// </summary>
    public Action<bool> SetCurrentBool { get; init; }
    
    /// <summary>
    /// The last value for the integer if used.
    /// </summary>
    public int LastIntValue { get; set; }
    /// <summary>
    /// The last value for the boolean if used.
    /// </summary>
    public bool LastBoolValue { get; set; }

    /// <summary>
    /// Whether the int belongs to a script (no FSM), which is told a received value instead of having it written.
    /// </summary>
    public bool IsScriptInt { get; init; }

    /// <summary>
    /// The value the local scene data had for the item when the room was entered, null if none, or once the item was
    /// changed by gameplay. Tells a value that the item only loads (late) from one that was just reached.
    /// </summary>
    public object? EntryValue { get; set; }

    /// <summary>Whether the last value of a destroyed item was looked up.</summary>
    public bool GoneChecked { get; set; }

    /// <summary>
    /// Whether an int is stored for this data.
    /// </summary>
    public bool IsInt => GetCurrentInt != null;
}

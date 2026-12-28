// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;

namespace SSMP.Ui.Hunt;

/// <summary>
/// In a Manhunt world games leave and join again by themselves, at the end of a match and when a runner turns. The
/// chat lines of that are left out, so that they do not lie over the recap. Who really left is said a little later.
/// </summary>
internal class RecapRejoinLines {
    /// <summary>Seconds in which who left may come back without a word.</summary>
    public const float Back = 30f;

    /// <summary>Seconds after the own way back in which the others of the match arrive without a word.</summary>
    public const float Arrive = 90f;

    private readonly Dictionary<string, float> _left = new();
    private readonly HashSet<string> _expected = [];
    private float _expectedUntil;

    /// <summary>The own game goes out and in again: these follow or are there already.</summary>
    public void Expect(IEnumerable<string> names, float now) {
        _left.Clear();
        _expected.Clear();
        _expected.UnionWith(names);
        _expectedUntil = now + Arrive;
    }

    /// <summary>Somebody left: their line waits.</summary>
    public void Left(string name, float now) => _left[name] = now + Back;

    /// <summary>Somebody came. Whether that is not worth a line.</summary>
    public bool Joined(string name, float now) {
        var waiting = _left.Remove(name);
        var expected = _expected.Remove(name) && now < _expectedUntil;
        return waiting || expected;
    }

    /// <summary>Those who did not come back, once their time is over.</summary>
    public List<string> Due(float now) {
        if (_left.Count == 0) return [];

        var due = _left.Where(p => p.Value <= now).Select(p => p.Key).ToList();
        foreach (var name in due) _left.Remove(name);
        return due;
    }

    public void Forget() => _left.Clear();
}

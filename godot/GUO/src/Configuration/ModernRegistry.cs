using System;
using System.Collections.Generic;
using Godot;

namespace GUO.Configuration;

/// <summary>
/// What <c>--modern</c> turns on: one entry per modern feature. EnableAll runs
/// them in order for this run. The list is empty until features register here.
/// </summary>
internal static class ModernRegistry
{
    private static readonly List<(string Name, Action Enable)> Entries = new();

    public static void EnableAll()
    {
        foreach ((string name, Action enable) in Entries)
        {
            enable();
            GD.Print($"[GUO] modern        : {name} on");
        }

        GD.Print($"[GUO] modern        : {Entries.Count} features turned on (--modern)");
    }
}

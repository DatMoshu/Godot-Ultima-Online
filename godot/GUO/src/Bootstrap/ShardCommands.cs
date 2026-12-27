// SPDX-License-Identifier: BSD-2-Clause

using Godot;

namespace GUO.Host;

/// <summary>
/// Log in and type administration commands into the game window.
/// </summary>
/// <remarks>
/// This is not part of the client: it is how the local dev shard is
/// administered. ModernUO takes its commands in game and not at the console,
/// so generating a world -- spawners, decorations, everything that turns an
/// empty map into somewhere to play -- means a client typing them as an owner
/// account. Doing it through the same synthesised input the probe uses keeps
/// one path in and no back door into the client's own state.
///
/// Nothing here belongs to a shard the user does not own. It sends text the
/// server may well refuse.
/// </remarks>
internal static class ShardCommands
{
    /// <summary>True when every command was answered by the server.</summary>
    public static bool Passed { get; private set; }

    public static async System.Threading.Tasks.Task Run(
        Node host,
        System.Collections.Generic.IReadOnlyList<string> commands
    )
    {
        await InputProbe.EnterTheWorld(host, 200);

        if (!Client.Game.UO.World.InGame)
        {
            GD.PrintErr("[GUO] shard command: never got into the world.");

            return;
        }

        bool all = true;

        foreach (string command in commands)
        {
            GD.Print($"[GUO] shard command: {command}");

            long before = LastEntryId();

            await InputProbe.Say(host, command);

            bool answered = await WaitForReply(host, before, command);

            all &= answered;

            if (!answered)
            {
                GD.PrintErr($"[GUO] shard command: no reply to \"{command}\".");
            }
        }

        Passed = all;
    }

    /// <summary>
    /// Wait for the server to say something back, then for it to stop.
    /// </summary>
    /// <remarks>
    /// World generation is not quick -- it reads thousands of spawn
    /// definitions and places them -- and it reports as it goes, so the end of
    /// it is a silence rather than a particular line. A fixed wait would
    /// either cut a long command off or make a short one crawl.
    /// </remarks>
    private static async System.Threading.Tasks.Task<bool> WaitForReply(
        Node host,
        long before,
        string command
    )
    {
        const int Poll = 60;
        const int QuietPolls = 10;
        const int PollsAfterReply = 120;
        const int GivenUpAfter = 60 * 15;
        // A command that never answers at all (ServUO's [go, for one) is given
        // up on after this many polls; one that answers keeps the long wait.
        const int SilentGivenUpAfter = 30;

        long last = before;
        int quiet = 0;
        int since = 0;
        bool replied = false;

        for (int i = 0; i < GivenUpAfter; i++)
        {
            await InputProbe.Wait(host, Poll);

            var entries = Game.Managers.JournalManager.Entries;
            bool answeredNow = false;

            // By id, not by count: a full journal drops one entry for each it takes.
            for (int e = 0; e < entries.Count; e++)
            {
                if (entries[e].Id <= last)
                {
                    continue;
                }

                GD.Print($"[GUO] shard says: {entries[e].Text}");

                // A command's answer is a system message. What was typed, and
                // what a town full of shopkeepers says, are not: an
                // unprivileged account gets only speech back, and a populated
                // street is never quiet.
                answeredNow |= entries[e].TextType == Game.Data.TextType.SYSTEM && entries[e].Text != command;
            }

            last = LastEntryId();
            replied |= answeredNow;

            if (replied && ++since >= PollsAfterReply)
            {
                // The wait after an answer is bounded whether or not the
                // server ever stops talking.
                return true;
            }

            if (!answeredNow)
            {
                if (replied && ++quiet >= QuietPolls)
                {
                    return true;
                }

                if (!replied && i >= SilentGivenUpAfter)
                {
                    return false;
                }

                continue;
            }

            quiet = 0;
        }

        return replied;
    }

    private static long LastEntryId()
    {
        var entries = Game.Managers.JournalManager.Entries;

        return entries.Count == 0 ? 0 : entries[entries.Count - 1].Id;
    }
}

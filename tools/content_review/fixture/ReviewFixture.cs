// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using Server;
using Server.Commands;
using Server.Gumps;
using Server.Items;

namespace GUO.ReviewFixture;

// Loaded only by the disposable ModernUO distribution. A case keeps the entity
// references returned by construction, including invisible addon roots.
public static class ReviewFixture
{
    private const int MaxSweep = 12;
    private const int Reach = 14;
    private sealed record Case(string Id, Map Map, Point3D Origin)
    {
        public List<IEntity> Roots { get; } = new();
        public HashSet<Item> Contents { get; } = new(ReferenceEqualityComparer.Instance);
        public bool Failed { get; set; }
    }
    private static readonly Dictionary<Mobile, Case> Cases = new();

    public static void Configure()
    {
        string name = Environment.GetEnvironmentVariable("GUO_REVIEW_FIXTURE") ?? "";
        var listeners = ServerConfiguration.Listeners;
        if (!Regex.IsMatch(name, @"\Areview-[0-9a-f]{20}\z")
            || ServerConfiguration.GetSetting("serverListing.serverName", "") != name
            || listeners.Count != 1 || !listeners[0].Address.Equals(IPAddress.Loopback)
            || listeners[0].Port < 1024 || listeners[0].Port == 2593)
        {
            return;
        }

        CommandSystem.Register("GuoReviewFixture", AccessLevel.GameMaster, Handle);
    }

    private static void Handle(CommandEventArgs args)
    {
        string request = args.GetString(0);
        if (!IsId(request))
        {
            return;
        }

        string response;
        try
        {
            response = Execute(args);
        }
        catch (Exception e)
        {
            if (Cases.TryGetValue(args.Mobile, out var active))
            {
                active.Failed = true;
            }
            Console.Error.WriteLine($"Review fixture operation failed: {e}");
            response = "FAIL fixture operation failed; discard the scratch fixture";
        }
        args.Mobile.SendMessage($"GUOReview {request} {response}");
    }

    private static string Execute(CommandEventArgs args)
    {
        var player = args.Mobile;
        string verb = args.GetString(1);
        string id = args.GetString(2);
        if (!IsId(id))
        {
            return "FAIL invalid case identity";
        }

        Cases.TryGetValue(player, out var active);
        if (verb == "mark")
        {
            if (active != null)
            {
                return "FAIL prior case still active; discard the scratch fixture";
            }
            Cases.Add(player, new Case(id, player.Map, player.Location));
            return "ok";
        }

        if (active == null || active.Id != id)
        {
            return "FAIL case identity unavailable";
        }
        if (active.Failed)
        {
            return "FAIL fixture state unavailable; discard the scratch fixture";
        }
        if (active.Map != player.Map || active.Origin != player.Location)
        {
            return "FAIL character moved since the mark";
        }
        if (verb == "sweep")
        {
            if (active.Roots.Count > MaxSweep)
            {
                return $"FAIL {active.Roots.Count} created objects exceeds {MaxSweep}";
            }
            if (active.Roots.Where(entity => !entity.Deleted).SelectMany(Contents).Any(item => !active.Contents.Contains(item)))
            {
                return "FAIL an unowned object is inside a fixture";
            }
            foreach (IEntity entity in active.Roots)
            {
                if (!entity.Deleted)
                {
                    entity.Delete();
                }
            }
            Cases.Remove(player);
            return $"ok {active.Roots.Count}";
        }
        if (verb != "place" && verb != "give")
        {
            return "FAIL unknown fixture operation";
        }
        if (active.Roots.Count > MaxSweep)
        {
            return "FAIL discard the scratch fixture";
        }

        return Create(args, active, verb == "give");
    }

    private static string Create(CommandEventArgs args, Case active, bool give)
    {
        var player = args.Mobile;
        var location = active.Origin;
        int first = 3;
        if (!give)
        {
            if (!int.TryParse(args.GetString(first++), out int x) ||
                !int.TryParse(args.GetString(first++), out int y) ||
                !sbyte.TryParse(args.GetString(first++), out sbyte z) ||
                !player.InRange(new Point2D(x, y), Reach))
            {
                return "FAIL invalid fixture location";
            }
            location = new Point3D(x, y, z);
        }

        if (args.Length <= first)
        {
            return "FAIL fixture type required";
        }
        var type = AddGump.ExactMatch(args.GetString(first++));
        if (type == null || (!typeof(Item).IsAssignableFrom(type) &&
            (give || !typeof(Mobile).IsAssignableFrom(type))) || (give && player.Backpack == null))
        {
            return "FAIL fixture type or destination unavailable";
        }

        var values = args.Arguments.AsSpan(first);
        foreach (var ctor in type.GetConstructors())
        {
            var parameters = ctor.GetParameters();
            if (!Server.Attributes.IsConstructible(ctor, player.AccessLevel) ||
                values.Length > parameters.Length || values.Length < parameters.Count(p => !p.HasDefaultValue))
            {
                continue;
            }
            var parsed = Add.ParseValues(parameters, values);
            if (parsed == null)
            {
                continue;
            }

            bool sendError = false;
            var entity = Add.Build(player, ctor, parsed, null, null, ref sendError);
            active.Roots.Add(entity);
            active.Contents.UnionWith(Contents(entity));
            if (give)
            {
                player.Backpack.DropItem((Item)entity);
            }
            else
            {
                entity.MoveToWorld(location, active.Map);
            }
            return entity is BaseAddon addon
                ? $"ok {entity.Serial.Value} {string.Join(" ", addon.Components.Select(c => c.Serial.Value))}"
                : $"ok {entity.Serial.Value}";
        }
        return "FAIL no matching constructible fixture";
    }

    private static IEnumerable<Item> Contents(IEntity entity)
    {
        IEnumerable<Item> items = entity switch
        {
            BaseAddon addon => addon.Components,
            Item item => item.Items,
            Mobile mobile => mobile.Items,
            _ => Array.Empty<Item>()
        };
        foreach (Item item in items)
        {
            yield return item;
            foreach (Item child in Contents(item))
            {
                yield return child;
            }
        }
    }

    private static bool IsId(string value) => Regex.IsMatch(value, @"\A[0-9A-F]{16}\z");
}

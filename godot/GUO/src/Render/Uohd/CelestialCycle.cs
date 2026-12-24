// Shared by ClassicUO and GUO. Edit UltimateProtocol/shared/celestial/CelestialCycle.cs.
using System;
#if GODOT
namespace GUO.Renderer.Uohd
{
    using Vector3 = System.Numerics.Vector3;
    using Vector4 = System.Numerics.Vector4;
#else
using Microsoft.Xna.Framework;

namespace ClassicUO.Game.Lighting3D
{
#endif
    internal static class CelestialCycle
    {
        internal const double MinutesPerDay = global::Uohd.Celestial.WorldClock.MinutesPerDay;
        private const float RadiansPerDegree = MathF.PI / 180f;
        private const float BritanniaLatitude = 40f * RadiansPerDegree;
        private const double TrammelSynodicDays = 9;
        private const double FeluccaSynodicDays = 14;
        // North celestial pole in map coordinates (+X east, +Y south, +Z up).
        private static readonly Vector3 BritanniaPole = new(0, -MathF.Cos(BritanniaLatitude), MathF.Sin(BritanniaLatitude));

        internal readonly record struct Moon(Vector4 Orbit, Vector3 Color, int Surface);

        internal readonly record struct Frame(
            Vector3 Sun, Moon First, Moon Second, Moon Third,
            Vector3 Ambient, Vector3 Direction, Vector3 DirectColor, float Hour
        );

        internal static Frame Evaluate(double minutes, int facet, double? orbitalMinutes = null)
        {
            double day = minutes / MinutesPerDay;
            // At the equinox the sun crosses the east horizon at 06:00 and the west at 18:00.
            // A northern latitude puts the midday sun due south in map space.
            double solarTurns = day - .25;
            var sun = Orbit(solarTurns, BritanniaLatitude);
            float daylight = Smooth(-.12f, .22f, sun.Z);
            float twilight = Smooth(-.18f, .01f, sun.Z) * (1 - Smooth(.05f, .35f, sun.Z));

            var ambient = Vector3.Lerp(new Vector3(.15f, .17f, .23f), new Vector3(.46f, .49f, .54f), daylight)
                + new Vector3(.17f, .073f, .023f) * twilight;
            var direct = Vector3.Lerp(new Vector3(1f, .44f, .18f), new Vector3(1f, .94f, .83f), Smooth(0, .58f, sun.Z))
                * (.60f * Smooth(0, .55f, sun.Z));

            // Felucca and Trammel share their moons. Other facets have their own
            // silhouettes, inclinations and periods. An empty slot has radius zero.
            var silver = new Vector3(.82f, .89f, 1f);
            var gold = new Vector3(1f, .73f, .48f);
            var blue = new Vector3(.56f, .78f, 1f);
            var violet = new Vector3(.84f, .65f, 1f);
            Moon first, second = default, third = default;
            switch (facet)
            {
                case 2:
                    first = MakeMoon(day, 1.12, .13, -.32f, .034f, blue);
                    break;
                case 3:
                    first = MakeMoon(day, 1.08, .39, .46f, .036f, gold);
                    second = MakeMoon(day, 1.31, .77, -.30f, .016f, violet);
                    break;
                case 4:
                    first = MakeMoon(day, 1.17, .54, .13f, .038f, gold);
                    break;
                case 5:
                    first = MakeMoon(day, 1.06, .31, .35f, .025f, violet);
                    second = MakeMoon(day, 1.19, .64, -.46f, .022f, blue);
                    third = MakeMoon(day, 1.29, .88, .06f, .014f, silver);
                    break;
                default:
                    // Fit the two inclined planes to Britannia's equinox sky. Inclinations and
                    // nodes are visual choices, with both moons near full at the clock epoch.
                    double orbitalDay = (orbitalMinutes ?? minutes) / MinutesPerDay;
                    first = MakeBritannianMoon(orbitalDay, solarTurns, TrammelSynodicDays,
                        inclinationDegrees: 6f, nodeTurns: 35.0 / 360, .030f, new Vector3(1f, .72f, .68f), 1);
                    second = MakeBritannianMoon(orbitalDay, solarTurns, FeluccaSynodicDays,
                        inclinationDegrees: 10f, nodeTurns: 240.0 / 360, .020f, new Vector3(.64f, .85f, .89f), 2);
                    break;
            }

            var direction = sun;
            if (sun.Z <= 0)
            {
                float strongest = 0;
                NightLight(first, sun, ref strongest, ref direction, ref direct);
                NightLight(second, sun, ref strongest, ref direction, ref direct);
                NightLight(third, sun, ref strongest, ref direction, ref direct);
            }

            return new Frame(sun, first, second, third, ambient, direction, direct,
                (float)((day - Math.Floor(day)) * 24));
        }

        private static void NightLight(Moon moon, Vector3 sun, ref float strongest, ref Vector3 direction, ref Vector3 color)
        {
            if (moon.Orbit.W == 0 || moon.Orbit.Z <= 0) return;
            var orbit = new Vector3(moon.Orbit.X, moon.Orbit.Y, moon.Orbit.Z);
            float phase = (1 - Vector3.Dot(orbit, sun)) * .5f;
            float strength = Smooth(0, .55f, orbit.Z) * phase * Smooth(0, .18f, -sun.Z);
            if (strength <= strongest) return;
            strongest = strength;
            direction = orbit;
            color = moon.Color * (.095f * strength);
        }

        private static Moon MakeMoon(double day, double period, double phase, float tilt, float radius,
            Vector3 color, int surface = 0) =>
            new(new Vector4(Orbit(day / period + phase, tilt), radius), color, surface);

        private static Moon MakeBritannianMoon(double orbitalDay, double solarTurns, double synodicDays,
            float inclinationDegrees, double nodeTurns, float radius, Vector3 color, int surface)
        {
            // Longitude is measured eastward from the sun, in the equinox plane. Subtracting it
            // from the solar hour angle makes the moon cross the sky later as its phase advances.
            double longitude = WrapTurns(orbitalDay / synodicDays + .5);
            float fromNode = (float)(WrapTurns(longitude - nodeTurns) * Math.Tau);
            float latitude = MathF.Atan(MathF.Tan(inclinationDegrees * RadiansPerDegree) * MathF.Sin(fromNode));
            var (sinLatitude, cosLatitude) = MathF.SinCos(latitude);
            Vector3 direction = Orbit(WrapTurns(solarTurns) - longitude, BritanniaLatitude) * cosLatitude
                + BritanniaPole * sinLatitude;
            return new Moon(new Vector4(direction, radius), color, surface);
        }

        private static double WrapTurns(double turns) => turns - Math.Floor(turns);

        private static Vector3 Orbit(double turns, float tilt)
        {
            float angle = (float)(WrapTurns(turns) * Math.Tau);
            float height = MathF.Sin(angle);
            // Map +X is east and +Y is south.
            return new Vector3(MathF.Cos(angle), height * MathF.Sin(tilt), height * MathF.Cos(tilt));
        }

        private static float Smooth(float start, float end, float value)
        {
            float t = Math.Clamp((value - start) / (end - start), 0, 1);
            return t * t * (3 - 2 * t);
        }
    }
}

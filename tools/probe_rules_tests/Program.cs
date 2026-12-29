// SPDX-License-Identifier: BSD-2-Clause
// The perf probe's preflight rules (src/Bootstrap/LoginPreflight.cs), run
// without the engine: the negative cases a measuring run must refuse.
using GUO.Host;
using GUO.Platform;

int checks = 0;
void Require(bool ok, string what)
{
    checks++;
    if (!ok)
    {
        Console.WriteLine($"FAIL {what}");
        Environment.Exit(1);
    }
}

// Actual drawable sizes in arrival order. Neither the window mode nor an
// outstanding request is an input to layout.
foreach (var (asked, got, dpi, maximised, expected, scale) in new[]
{
    ((640,480), (640,480), 1f, false, (640,480), 1f),
    ((800,600), (800,600), 1.25f, false, (640,480), 1.25f),
    ((960,720), (1280,720), 1.5f, false, (853,480), 1.5f),
    ((960,720), (960,720), 1.5f, false, (640,480), 1.5f), // late reply
    ((1280,960), (1280,960), 2f, false, (640,480), 2f),
    ((1280,960), (800,600), 2f, false, (640,480), 1.25f),
    ((640,480), (640,480), 1f, true, (640,480), 1f),
    ((640,480), (1920,1080), 1f, true, (853,480), 2.25f),
    ((640,480), (1280,800), 1f, true, (768,480), 800/480f),
    ((960,720), (720,900), 1.5f, false, (640,800), 1.125f),
    ((640,480), (480,360), 1f, false, (640,480), .75f),
})
{
    var login = ClientArea.Measure(got.Item1, got.Item2, dpi, true);
    Require((login.Width, login.Height) == expected && Math.Abs(login.Scale - scale) < .0001f,
        $"login asked {asked}, got {got}, dpi {dpi}, maximised {maximised}: {login}");
    Require(login.FollowsRequest(asked.Item1, asked.Item2, !maximised) == (!maximised && asked == got),
        $"DPI resize policy {asked} -> {got}, maximised {maximised}");
    var world = ClientArea.Measure(got.Item1, got.Item2, dpi, false);
    Require(world.Scale == dpi && world.Width == (int)(got.Item1 / dpi) && world.Height == (int)(got.Item2 / dpi),
        $"world after login {got} at {dpi}");
    Require(ClientArea.Measure(got.Item1, got.Item2, dpi, true) == login, "logout restores login geometry");
}
Require(ClientArea.Measure(0, 0, 1, true) == default, "no layout while minimised");
Require(ClientArea.Measure(976, 480, 1, true, 336).Width == 976, "dock and classic login fit together");
var odd = ClientArea.Measure(1001, 751, 1.5f, false);
Require(odd.LogicalX(1000) == 666 && odd.LogicalY(750) == 499, "last pixel hits inside the UI");
Require(odd.LogicalX(1001) == 667 && odd.LogicalY(751) == 500, "outside the UI stays outside");

// Credentials: the allocated account's configured secret, nothing else.
{
    var env = new Dictionary<string, string>
    {
        ["UO_SHARD_OWNER"] = "owneracct",
        ["UO_SHARD_OWNER_PASSWORD"] = "s3cret-owner",
        ["UO_SHARD_GM_ACCOUNTS"] = "gmone, gmtwo",
        ["UO_SHARD_GM_PASSWORD"] = "s3cret-gm",
    };
    string Env(string key) => env.GetValueOrDefault(key);

    Require(!LoginPreflight.ResolveCredential(null, "owneracct", Env, out _, out string why) && why.Contains("no account was allocated"),
        "missing allocation is refused");
    Require(!LoginPreflight.ResolveCredential("", "owneracct", Env, out _, out _), "blank allocation is refused");
    Require(!LoginPreflight.ResolveCredential("owneracct", "guoprobe", Env, out _, out why) && why.Contains("another account"),
        "a client set up for another account is refused");
    Require(LoginPreflight.ResolveCredential("owneracct", "owneracct", Env, out string secret, out _) && secret == "s3cret-owner",
        "the owner's configured secret resolves");
    Require(LoginPreflight.ResolveCredential("gmtwo", "gmtwo", Env, out secret, out _) && secret == "s3cret-gm",
        "a listed GM's configured secret resolves");
    Require(!LoginPreflight.ResolveCredential("someone", "someone", Env, out secret, out why) && secret == null && why.Contains("not used as one"),
        "an unlisted account has no credential; the account name is never one");

    env["UO_SHARD_OWNER_PASSWORD"] = "";
    Require(!LoginPreflight.ResolveCredential("owneracct", "owneracct", Env, out secret, out _) && secret == null,
        "an empty configured secret is refused, not replaced by the account text");
    env["UO_SHARD_OWNER_PASSWORD"] = "OWNERACCT";
    Require(!LoginPreflight.ResolveCredential("owneracct", "owneracct", Env, out secret, out why) && why.Contains("account name itself"),
        "a credential equal to the account name is refused");
    env.Remove("UO_SHARD_OWNER");
    Require(!LoginPreflight.ResolveCredential("owneracct", "owneracct", Env, out _, out _), "no owner configured, no owner credential");
}

// Fields: typing into a prefilled field doubles it; the strict path never types.
{
    Require(LoginPreflight.TypedInto("guoprobe", "guoprobe") == "guoprobeguoprobe", "a prefilled field plus the typed account is a doubled account");
    Require(LoginPreflight.TypedInto("", "guoprobe") == "guoprobe", "an empty field plus the typed account is the account");
    Require(LoginPreflight.TypedInto("other", "guoprobe") != "guoprobe", "a field holding another account never becomes the typed one");
}

// Identity: the loaded profile's account and character, both.
{
    Require(LoginPreflight.IdentityMatches("owneracct", "Guoprobe", "owneracct", "Guoprobe", out _), "matching account and character pass");
    Require(!LoginPreflight.IdentityMatches("other", "Guoprobe", "owneracct", "Guoprobe", out string why) && why.Contains("another account"),
        "the right character on the wrong account is refused");
    Require(!LoginPreflight.IdentityMatches("owneracct", "Someone", "owneracct", "Guoprobe", out _), "the wrong character is refused");
    Require(!LoginPreflight.IdentityMatches("OwnerAcct", "Guoprobe", "owneracct", "Guoprobe", out _), "the account comparison is exact");
    Require(LoginPreflight.IdentityMatches("owneracct", "Guoprobe", null, "Guoprobe", out _), "no expected account checks the character only");
}

// Arrival: x, y within 3, z within 2 when the [go names one, the map when expected.
{
    Require(LoginPreflight.ArrivedAt(1010, 760, -60, 0, "[go 1010 760 -60", 0, out _), "the crypt floor at -60");
    Require(LoginPreflight.ArrivedAt(1011, 761, -61, 0, "[go 1010 760 -60", 0, out _), "within tolerance on every axis");
    Require(!LoginPreflight.ArrivedAt(1010, 760, 0, 0, "[go 1010 760 -60", 0, out string where) && where == "1010,760,0 map 0",
        "the roof at z 0 is the wrong floor for the crypt");
    Require(!LoginPreflight.ArrivedAt(1499, 1761, 0, 0, "[go 1499 1761 -3", 0, out _), "the land at z 0 is not the pier at -3");
    Require(LoginPreflight.ArrivedAt(1499, 1761, -1, 0, "[go 1499 1761 -3", 0, out _), "the pier within two of its z");
    Require(!LoginPreflight.ArrivedAt(1014, 760, -60, 0, "[go 1010 760 -60", 0, out _), "four tiles off in x is not there");
    Require(!LoginPreflight.ArrivedAt(1010, 760, -60, 1, "[go 1010 760 -60", 0, out _), "the right place on the wrong map");
    Require(LoginPreflight.ArrivedAt(1010, 760, -60, 1, "[go 1010 760 -60", -1, out _), "no expected map checks the place only");
    Require(LoginPreflight.ArrivedAt(1164, 1668, 5, 0, "[go 1164 1668", 0, out _), "no z in the [go: z unchecked");
    Require(LoginPreflight.ArrivedAt(1, 2, 3, 0, "say hello", 0, out _), "not a [go: nothing to check");
}

// The startup decision: autologin is its own connect route and is refused;
// otherwise the credential rules, with the two accounts as given.
{
    var env = new Dictionary<string, string> { ["UO_SHARD_OWNER"] = "owneracct", ["UO_SHARD_OWNER_PASSWORD"] = "s3cret-owner" };
    string Env(string key) => env.GetValueOrDefault(key);
    Require(!LoginPreflight.Decide("owneracct", "owneracct", true, Env, out string secret, out string why) && secret == null && why.Contains("autologin"),
        "strict with autologin is refused before the credential is even resolved");
    Require(LoginPreflight.Decide("owneracct", "owneracct", false, Env, out secret, out _) && secret == "s3cret-owner",
        "strict without autologin resolves the allocated account's secret");
    Require(!LoginPreflight.Decide("owneracct", "guoprobe", false, Env, out _, out _), "the configured account must be the allocated one");
    Require(!LoginPreflight.Decide("guoprobe", "owneracct", false, Env, out _, out _), "and the other way round");
    Require(!LoginPreflight.Decide(null, "owneracct", false, Env, out _, out _), "no allocation, no connect");
}

// Raw sample serialization must preserve temporal order and reject invalid intervals
// before touching the output stream. No engine or measured wall time involved.
{
    double[] samples = { 9.5, 1.25, 50.0 };
    using var output = new MemoryStream();
    PerfRawFrames.Write(output, samples, 3, 8, false, true);
    using var doc = System.Text.Json.JsonDocument.Parse(output.ToArray());
    Require(doc.RootElement.GetProperty("frame_ms").EnumerateArray().Select(x => x.GetDouble()).SequenceEqual(samples), "raw frames retain chronological order");
    Require(doc.RootElement.GetProperty("frames").GetInt32() == 3 && doc.RootElement.GetProperty("dropped").GetInt32() == 0, "raw count and drop identity");
    void Refused(double[] values, int count, int capacity, bool grew, bool closed)
    {
        using var rejected = new MemoryStream();
        bool failed = false;
        try { PerfRawFrames.Write(rejected, values, count, capacity, grew, closed); }
        catch (InvalidOperationException) { failed = true; }
        Require(failed && rejected.Length == 0, "invalid interval refused before serialization");
    }
    Refused(samples, 3, 8, false, false);
    Refused(samples, 4, 8, false, true);
    Refused(samples, 2, 8, false, true);
    Refused(samples, 3, 2, false, true);
    Refused(samples, 3, 8, true, true);
    Refused(Array.Empty<double>(), 0, 8, false, true);
    Refused(new[] { double.NaN }, 1, 8, false, true);
    Refused(new[] { double.PositiveInfinity }, 1, 8, false, true);
    Refused(new[] { 0.0 }, 1, 8, false, true);
}
Console.WriteLine($"PASS probe rules: {checks} checks; CPU only, no login");

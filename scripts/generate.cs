#:property PublishAot=false
// SPDX-License-Identifier: GPL-3.0-or-later

// Generates catalog.json from the add-ons whose releases passed the release check (checks.json), the repos discovery
// found (candidates.json), what the reports workflow wrote from players' reports (listed/) and the hand corrections in
// overrides/, laid over it. Nobody writes an entry by hand any more. It also writes
// versions.json: each listed add-on's latest checked release for each edition, so the app finds updates without asking
// GitHub. A file whose content didn't change isn't rewritten, so its ETag stays valid.
//
// Run it through the app repo's dev.ps1 (see scripts/README.md):
//   ... dotnet run scripts/generate.cs                     # writes ./catalog.json and ./icons/
//   ... dotnet run scripts/generate.cs -- --self-test      # offline tests
// Options: --catalog <file> (default ./catalog.json: read for its editions and the IDs and dates it already gave, then
// written), --candidates <file> (default ./candidates.json), --checks <file> (default ./checks.json), --overrides <dir>
// (default ./overrides), --optout <file> (default ./optout.json), --icons <dir> (default ./icons), --no-icons (keep the
// icons as they are), --versions <file> (default ./versions.json), // --confirmed <file> (default ./confirmed.json: CurseForge and Wago versions the maintainer confirmed),
// --tags <file> (default ./tags.json: tags chosen for entries whose author set none), --checksums <file> (default
// ./checksums.json: the checksum history, read and kept as it goes), --summary <file>.
//
// The listing scope is one setting, the open editions in editions.json (--editions <file>, default ./editions.json;
// without the file, Forever alone): only add-ons whose release passed for an open edition are listed, each with every
// edition its release was checked for. Opening or closing an edition is a one-line change to that file.
// Exit code 0 when catalog.json and versions.json are up to date, 1 when an input can't be read or the run would drop
// more than half the listed add-ons (a broken run: nothing is written, the last good files stay), 2 for bad arguments.

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

if (args is ["--self-test"])
{
    return await SelfTest.Run();
}

string catalogArg = "catalog.json", candidatesArg = "candidates.json", checksArg = "checks.json", overridesArg = "overrides", listedArg = "listed",
    optoutArg = "optout.json", iconsArg = "icons", versionsArg = "versions.json", confirmedArg = "confirmed.json", tagsArg = "tags.json", checksumsArg = "checksums.json", idsArg = "ids.json", similarArg = "similar.json", renamesArg = "renames.json";
string? rankingsArg = null;
var editionsArg = "editions.json";
string? summaryArg = null, heldArg = null, heldOutArg = null;
var icons = true;
var declaredCap = 0;
int? declaredPerOwner = null, declaredNewAccounts = null;
string? declaredOutArg = null;
string supportArg = "support.json", detailsArg = "addons";
for (var i = 0; i < args.Length; i++)
{
    var value = i + 1 < args.Length ? args[i + 1] : null;
    switch (args[i])
    {
        case "--catalog" when value is not null: catalogArg = value; i++; break;
        case "--candidates" when value is not null: candidatesArg = value; i++; break;
        case "--checks" when value is not null: checksArg = value; i++; break;
        case "--overrides" when value is not null: overridesArg = value; i++; break;
        case "--listed" when value is not null: listedArg = value; i++; break;
        case "--optout" when value is not null: optoutArg = value; i++; break;
        case "--icons" when value is not null: iconsArg = value; i++; break;
        case "--summary" when value is not null: summaryArg = value; i++; break;
        case "--editions" when value is not null: editionsArg = value; i++; break;
        case "--versions" when value is not null: versionsArg = value; i++; break;
        case "--confirmed" when value is not null: confirmedArg = value; i++; break;
        case "--tags" when value is not null: tagsArg = value; i++; break;
        case "--checksums" when value is not null: checksumsArg = value; i++; break;
        case "--ids" when value is not null: idsArg = value; i++; break;
        case "--renames" when value is not null: renamesArg = value; i++; break;
        case "--similar" when value is not null: similarArg = value; i++; break;
        case "--rankings" when value is not null: rankingsArg = value; i++; break;
        case "--held" when value is not null: heldArg = value; i++; break;
        case "--held-out" when value is not null: heldOutArg = value; i++; break;
        case "--declared-cap" when int.TryParse(value, out var cap) && cap >= 0: declaredCap = cap; i++; break;
        case "--declared-per-owner" when int.TryParse(value, out var perOwner) && perOwner >= 0: declaredPerOwner = perOwner; i++; break;
        case "--declared-new-accounts" when int.TryParse(value, out var newAccounts) && newAccounts >= 0: declaredNewAccounts = newAccounts; i++; break;
        case "--declared-out" when value is not null: declaredOutArg = value; i++; break;
        case "--support" when value is not null: supportArg = value; i++; break;
        case "--details" when value is not null: detailsArg = value; i++; break;
        case "--no-icons": icons = false; break;
        default:
            Console.Error.WriteLine("Usage: dotnet run scripts/generate.cs [--catalog <file>] [--candidates <file>] [--checks <file>] [--overrides <dir>] [--listed <dir>] [--optout <file>] [--icons <dir>] [--no-icons] [--versions <file>] [--confirmed <file>] [--tags <file>] [--checksums <file>] [--held <file>] [--held-out <file>] [--declared-cap <n>] [--declared-per-owner <n>] [--declared-new-accounts <n>] [--declared-out <file>] [--editions <file>] [--summary <file>] | --self-test");
            return 2;
    }
}

Inputs inputs;
try
{
    inputs = Inputs.Read(catalogArg, candidatesArg, checksArg, overridesArg, optoutArg, listedArg);
    Settings.Open = Settings.ReadOpen(editionsArg, inputs.Catalog["editions"] as JsonObject);
    if (File.Exists(confirmedArg))
    {
        inputs = inputs with { Confirmed = JsonNode.Parse(File.ReadAllText(confirmedArg))!.AsObject() };
    }
    if (File.Exists(tagsArg))
    {
        inputs = inputs with { InferredTags = JsonNode.Parse(File.ReadAllText(tagsArg))!.AsObject() };
    }
    // What players have that the catalog doesn't list (reports.cs held): without a readable list, no new GitHub entry.
    // How many add-ons may be listed from their declared pages a day (a rule, passed by the workflow): none without it.
    inputs = inputs with { Held = Generator.ReadHeld(heldArg), DeclaredCap = declaredCap, DeclaredPerOwner = declaredPerOwner, DeclaredNewAccounts = declaredNewAccounts, DeclaredHour = DateTime.UtcNow.Hour };
    // Donation links in the listed add-ons' READMEs (details.cs's addons/ files, from the last build) and the
    // maintainer's okays and refusals for the ones that can't be matched (support.json).
    inputs = inputs with
    {
        Readmes = Support.ReadReadmes(detailsArg),
        SupportDecisions = File.Exists(supportArg) ? JsonNode.Parse(File.ReadAllText(supportArg))!.AsObject() : null,
    };
    // For finding add-ons: Similar lists (similar.json, kept in the repo) and the download orders (worked out by the run).
    if (File.Exists(similarArg))
    {
        inputs = inputs with { Similar = JsonNode.Parse(File.ReadAllText(similarArg))!.AsObject() };
    }
    if (rankingsArg is not null && File.Exists(rankingsArg))
    {
        inputs = inputs with { Rankings = JsonNode.Parse(File.ReadAllText(rankingsArg))!.AsObject() };
    }
    // Every ID used before: one that can't be read stops the run, since without it an ID could be handed out again.
    if (File.Exists(idsArg))
    {
        inputs = inputs with { Ids = JsonNode.Parse(File.ReadAllText(idsArg))!.AsObject() };
    }
    // The versions last published, for a contested entry to stay at (unreadable: nothing to hold, as Versions.Write treats it).
    if (File.Exists(versionsArg))
    {
        try
        {
            inputs = inputs with { Versions = JsonNode.Parse(File.ReadAllText(versionsArg)) as JsonObject };
        }
        catch (JsonException)
        {
        }
    }
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or NullReferenceException or FormatException or KeyNotFoundException)
{
    Console.Error.WriteLine($"Can't read the inputs: {e.Message}");
    return 1;
}

// IDs renamed before the 0.9.0 beta (renames.json): each moved before the build, while its old ID still belongs to its repo.
List<Renames.Rename> renamed, allRenames;
try
{
    allRenames = Renames.Read(renamesArg);
    renamed = Renames.Due(allRenames, inputs.Catalog, inputs.Ids);
    inputs = inputs with { RenamedFrom = Renames.Reserved(allRenames) };
    Renames.Apply(inputs.Catalog, inputs.Ids, inputs.Versions, renamed);
}
catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or NullReferenceException)
{
    Console.Error.WriteLine($"Can't apply the renames: {e.Message}");
    return 1;
}
foreach (var r in renamed)
{
    Console.WriteLine($"Renamed {r.From} to {r.To} ({r.Repo}).");
}

var today = DateOnly.FromDateTime(DateTime.UtcNow);
var result = Generator.Build(inputs, today);
if (Generator.Shrank(inputs.Catalog, result) is { } shrank)
{
    Console.Error.WriteLine(shrank);
    return 1;
}
if (icons)
{
    using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("forever-addon-catalog-generate");
    await Icons.UpdateAsync(result, inputs, iconsArg, url => Icons.DownloadAsync(http, url));
}
else
{
    Icons.Keep(result, inputs, iconsArg);
}
// Every rename ever made, published so an app moves what it keeps under an old ID (its library, pins, notes) to the new one.
var renamedMap = Renames.Map(allRenames, result.Addons.Select(a => Generator.Str(a["id"])!));
File.WriteAllText(catalogArg, Generator.Write(result, inputs.Catalog, today, renamedMap));
var previousVersions = Renames.MoveKeys(File.Exists(versionsArg) ? File.ReadAllText(versionsArg) : null, renamed);
if (Versions.Write(result, inputs.Catalog, previousVersions, DateTime.UtcNow) is { } versions)
{
    File.WriteAllText(versionsArg, versions);
}
if (Ids.Write(result, inputs.Ids) is { } idsText)
{
    File.WriteAllText(idsArg, idsText);
}
var previousChecksums = Renames.MoveKeys(File.Exists(checksumsArg) ? File.ReadAllText(checksumsArg) : null, renamed);
if (Checksums.Write(result, inputs.Catalog, previousChecksums, today) is { } checksums)
{
    File.WriteAllText(checksumsArg, checksums);
}
var report = result.Report();
Console.Write(report);
// The held repos with their reasons, for the maintainer's sealed record (reports.cs held-record), in the run's temporary folder.
if (heldOutArg is not null)
{
    File.WriteAllText(heldOutArg, new JsonArray(result.HeldRepos.Select(h =>
    {
        var held = new JsonObject { ["repo"] = h.Repo, ["reason"] = h.Reason };
        if (result.Contested.TryGetValue(h.Repo, out var folder))
        {
            held["contested"] = folder;
        }
        return (JsonNode)held;
    }).ToArray()).ToJsonString());
}
if (summaryArg is not null)
{
    File.AppendAllText(summaryArg, report);
}
// This run's listings from declared pages, for the maintainer's sealed record (reports.cs held-record --declared).
if (declaredOutArg is not null && result.Declared is { } declaredLog)
{
    File.WriteAllText(declaredOutArg, declaredLog.ToJsonString());
}
return 0;

/// <summary>
/// What a player can go on to trust an add-on, from public data only (schema/README.md, "Trust signals"): whether a workflow in
/// its own repo built the file, its history, the author's catalog marker, badges, and warning signs.
/// </summary>
static class Trust
{
    /// <summary>"New" lasts this long from the first release; an owner account younger than this is a warning sign.</summary>
    public const int NewDays = 30, NewOwnerDays = 90;
    /// <summary>The release history covers this many releases: "new" needs all of them.</summary>
    const int HistoryReleases = 100;

    public static JsonObject Of(JsonObject row, IReadOnlyList<JsonNode> good, DateOnly today)
    {
        var trust = new JsonObject();
        var built = good.Select(g => Generator.Str(g["built"])).ToList();
        if (built.Count > 0 && built.All(b => b is not null))
        {
            trust["built"] = built[0]; // every listed edition's file was built by a workflow in the repo
        }
        var repoSince = Day(row["created"]);
        var ownerSince = Day(row["ownerCreated"]);
        if (repoSince is { } r)
        {
            trust["repoSince"] = Text(r);
        }
        if (ownerSince is { } o)
        {
            trust["ownerSince"] = Text(o);
        }
        var releases = row["releases"]?["count"]?.GetValue<int>();
        if (releases is { } count)
        {
            trust["releases"] = count;
        }
        if (row["stars"]?.GetValue<int>() is { } stars)
        {
            trust["stars"] = stars;
        }
        // Only the author's own .toc line: a wow-forever topic says the add-on is for the game, not that it's for this catalog.
        if (Generator.Str(row["toc"]?["catalog"])?.Trim().ToLowerInvariant() is { } marker && marker is "yes" or "no")
        {
            trust["marker"] = marker;
        }

        var warnings = new SortedSet<string>(good.SelectMany(g => g["warnings"]?.AsArray() ?? []).Select(w => Generator.Str(w?["sign"])).OfType<string>(), StringComparer.Ordinal);
        if (ownerSince is { } owner && today.DayNumber - owner.DayNumber < NewOwnerDays)
        {
            warnings.Add("new-owner");
        }
        if (releases == 1)
        {
            warnings.Add("single-release");
        }
        var badges = new List<string>();
        if (trust["built"] is not null)
        {
            badges.Add("built");
        }
        var days = (row["releases"]?["days"]?.AsArray() ?? []).Select(Day).OfType<DateOnly>().ToList();
        if (releases is > 0 and <= HistoryReleases && days.Count > 0 && today.DayNumber - days.Min().DayNumber < NewDays)
        {
            badges.Add("new");
        }
        else if (releases is null or 0 && repoSince is { } created && today.DayNumber - created.DayNumber < NewDays)
        {
            badges.Add("new"); // no release yet (an add-on listed from its declared pages): new from the repo's creation
        }
        if (badges.Count > 0)
        {
            trust["badges"] = Generator.Array(badges);
        }
        if (warnings.Count > 0)
        {
            trust["warnings"] = Generator.Array(warnings);
        }
        trust["careful"] = warnings.Count > 0;
        return trust;
    }

    /// <summary>Each entry's count of other listed add-ons from the same GitHub owner, and the report's warning signs.</summary>
    public static List<string> Settle(List<JsonObject> addons)
    {
        var owners = addons.Select(a => (Entry: a, Owner: a["sources"]?.AsArray().Select(s => Generator.Str(s?["repo"])).OfType<string>().FirstOrDefault()?.Split('/')[0]))
            .Where(a => a.Owner is not null && a.Entry["trust"] is JsonObject).GroupBy(a => a.Owner!, StringComparer.OrdinalIgnoreCase);
        foreach (var group in owners.Where(g => g.Count() > 1))
        {
            foreach (var (entry, _) in group)
            {
                entry["trust"]!["ownerAddons"] = group.Count() - 1;
            }
        }
        return addons.Where(a => a["trust"]?["warnings"] is JsonArray)
            .Select(a => $"{a["id"]}: warning signs: {string.Join(", ", Generator.Strings(a["trust"]!["warnings"]))}").ToList();
    }

    static DateOnly? Day(JsonNode? value) =>
        Generator.Str(value) is { Length: >= 10 } s && DateOnly.TryParseExact(s[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    static string Text(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// Links to an add-on's CurseForge, Wago and WoWInterface pages, from the IDs in its main .toc
/// (X-Curse-Project-ID, X-Wago-ID, X-WoWI-ID). Neither CurseForge nor Wago can be asked automatically, so an ID is
/// taken as the author states it ("from": "toc"), never as verified, and checked for consistency instead: none from a
/// fork, and none that two listed add-ons both claim, unless an override confirms one. The CurseForge and Wago sources an
/// override lists (a person checked them) give the entry those links ("from": "source"); a source the generator took
/// from a .toc is as unchecked as the link. An override sets or removes a link. Nothing here, or anywhere
/// in the catalog, asks CurseForge, Wago or WoWInterface: their links come only from declared IDs.
/// </summary>
static class SiteLinks
{
    public static readonly (string Key, string Field, System.Text.RegularExpressions.Regex Id, Func<string, string> Url)[] Sites =
    [
        ("curseforge", "curseforge", new("^[1-9][0-9]{0,9}$"), id => $"https://www.curseforge.com/projects/{id}"),
        ("wago", "wago", new("^[A-Za-z0-9]{6,12}$"), id => $"https://addons.wago.io/addons/{id}"),
        ("wowinterface", "wowi", new("^[1-9][0-9]{0,9}$"), id => $"https://www.wowinterface.com/downloads/info{id}"),
    ];

    public static readonly HashSet<string> Keys = Sites.Select(s => s.Key).ToHashSet(StringComparer.Ordinal);

    /// <summary>The sources that name a site page: their type and the field with the page's ID.</summary>
    static readonly (string Key, string Type, string Field)[] SourceSites = [("curseforge", "curseforge", "projectId"), ("wago", "wago", "id")];

    /// <summary>
    /// Links an entry to the CurseForge and Wago pages its override's sources name ("from": "source"), in place of a
    /// .toc's: a person listed them. A link the override sets or removes stays as the override left it.
    /// </summary>
    public static void FromSources(JsonObject entry, JsonObject? over)
    {
        if (over?["sources"] is not JsonArray sources)
        {
            return;
        }
        foreach (var (key, type, field) in SourceSites)
        {
            if ((over["links"] as JsonObject)?.ContainsKey(key) == true
                || sources.OfType<JsonObject>().FirstOrDefault(s => Generator.Str(s["type"]) == type)?[field]?.ToString() is not { } id)
            {
                continue;
            }
            var site = Sites.First(s => s.Key == key);
            if (!site.Id.IsMatch(id))
            {
                continue;
            }
            if (entry["links"] is not JsonObject links)
            {
                entry["links"] = links = new JsonObject();
            }
            links[key] = site.Url(id);
            if (entry["from"] is not JsonObject from)
            {
                entry["from"] = from = new JsonObject();
            }
            from[key] = "source";
        }
    }

    public static void Add(JsonObject links, JsonObject from, JsonObject toc, bool fork)
    {
        if (fork)
        {
            return; // a fork's .toc keeps the original's IDs
        }
        foreach (var (key, field, id, url) in Sites)
        {
            if (Generator.Str(toc[field])?.Trim() is { } value && id.IsMatch(value))
            {
                links[key] = url(value);
                from[key] = "toc";
            }
        }
    }

    /// <summary>
    /// Leaves out the site links that can't be trusted; returns a notice for each. An ID two entries' .toc files claim
    /// stays on the established one: the entry that had this link in the previous catalog (<paramref name="previous"/>)
    /// and was listed before every other claimant. The newer claims are dropped and named. With no such entry it goes
    /// to none of those whose .toc stated it.
    /// </summary>
    public static List<string> Settle(IReadOnlyList<JsonObject> addons, IReadOnlyDictionary<string, JsonObject>? overrides = null, JsonObject? previous = null)
    {
        var before = (previous?["addons"]?.AsArray() ?? []).OfType<JsonObject>().Where(a => Generator.Str(a["id"]) is not null)
            .GroupBy(a => Generator.Str(a["id"])!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var notices = new List<string>();
        foreach (var entry in addons)
        {
            FromSources(entry, overrides?.GetValueOrDefault(entry["id"]!.GetValue<string>()));
        }
        static void Remove(JsonObject entry, string key)
        {
            entry["links"]!.AsObject().Remove(key);
            (entry["from"] as JsonObject)?.Remove(key);
        }
        foreach (var key in Keys)
        {
            var claims = addons.Where(a => Generator.Str(a["links"]?[key]) is not null)
                .GroupBy(a => Generator.Str(a["links"]![key])!.ToLowerInvariant()).Where(g => g.Count() > 1);
            foreach (var claim in claims)
            {
                bool Held(JsonObject a) => Generator.Str(before.GetValueOrDefault(Generator.Str(a["id"])!)?["links"]?[key])?.ToLowerInvariant() == claim.Key;
                string Added(JsonObject a) => Generator.Str(a["added"]) ?? "9999-12-31";
                var keep = claim.Where(Held).OrderBy(Added, StringComparer.Ordinal).FirstOrDefault() is { } held
                    && claim.All(a => ReferenceEquals(a, held) || string.CompareOrdinal(Added(held), Added(a)) < 0) ? held : null;
                var stated = claim.Where(a => !ReferenceEquals(a, keep) && Generator.Str(a["from"]?[key]) == "toc").ToList();
                foreach (var entry in stated)
                {
                    Remove(entry, key);
                }
                var dropped = stated.Count > 0 ? string.Join(", ", stated.Select(a => a["id"])) : "none (overrides set it)";
                notices.Add(keep is null
                    ? $"{key} link {claim.Key} is claimed by {string.Join(", ", claim.Select(a => a["id"]))}; left out of {dropped}"
                    : $"{key} link {claim.Key} is claimed by {string.Join(", ", claim.Select(a => a["id"]))}; kept on {keep["id"]}, listed first with it; the newer claim dropped from {dropped}");
            }
        }
        return notices;
    }
}

/// <summary>The listing scope: the one setting that decides which add-ons are listed.</summary>
static class Settings
{
    /// <summary>
    /// The open editions, in order: only add-ons whose latest release passed (or isn't updated yet) for one of them are
    /// listed, and the first one it passed for gives its entry's folders. Set from editions.json at the start of a run.
    /// </summary>
    public static IReadOnlyList<string> Open { get; set; } = ["forever"];

    /// <summary>
    /// editions.json's "open" list, checked against the catalog's editions: at least one, none twice, and only live
    /// editions (a test client, which has "of", never opens by itself). Without the file, Forever alone.
    /// </summary>
    public static IReadOnlyList<string> ReadOpen(string path, JsonObject? known)
    {
        if (!File.Exists(path))
        {
            return ["forever"];
        }
        var open = (JsonNode.Parse(File.ReadAllText(path))?["open"] as JsonArray ?? throw new InvalidOperationException($"{path} has no \"open\" list."))
            .Select(e => e is JsonValue v && v.TryGetValue<string>(out var id) ? id : "").ToList();
        if (open.Count == 0 || open.Distinct(StringComparer.Ordinal).Count() != open.Count)
        {
            throw new InvalidOperationException($"{path}: \"open\" needs at least one edition, each once.");
        }
        foreach (var id in open)
        {
            if (known?[id] is not JsonObject edition || edition["of"] is not null)
            {
                throw new InvalidOperationException($"{path}: '{id}' isn't a live edition in the catalog.");
            }
        }
        return open;
    }

    /// <summary>The catalog format this generator writes.</summary>
    public const int SchemaVersion = 4;

    public const string IconBase = "https://raw.githubusercontent.com/dylanfrankcom/forever-addon-catalog/main/icons/";

    /// <summary>The most characters in a summary: the author's whole line almost always fits; the app fits it to the space.</summary>
    public const int SummaryLength = 500;
}

sealed record Inputs(JsonObject Catalog, Dictionary<string, JsonObject> Candidates, List<JsonObject> Checks,
    Dictionary<string, JsonObject> Overrides, JsonObject CuratedAuthors, List<string> OptOut, JsonObject? Confirmed = null, JsonObject? InferredTags = null,
    Generator.Hold? Held = null, JsonObject? Versions = null, JsonObject? Ids = null, JsonObject? Similar = null, JsonObject? Rankings = null,
    int DeclaredCap = 0, int? DeclaredPerOwner = null, int? DeclaredNewAccounts = null, int? DeclaredHour = null,
    IReadOnlyDictionary<string, string>? Readmes = null, JsonObject? SupportDecisions = null, IReadOnlySet<string>? RenamedFrom = null)
{
    /// <summary>
    /// overrides/ laid over listed/ (Listed.Combine), by ID: from here on the generator sees one override per entry, as
    /// before the bot's files moved apart from the maintainer's.
    /// </summary>
    public static Inputs Read(string catalog, string candidates, string checks, string overrides, string optout, string? listed = null)
    {
        var cat = JsonNode.Parse(File.ReadAllText(catalog))!.AsObject();
        var rows = JsonNode.Parse(File.ReadAllText(candidates))!["candidates"]!.AsArray()
            .ToDictionary(r => r!["repo"]!.GetValue<string>(), r => r!.AsObject(), StringComparer.OrdinalIgnoreCase);
        var checked_ = JsonNode.Parse(File.ReadAllText(checks))!["repos"]!.AsArray().Select(r => r!.AsObject()).ToList();
        var overrideFiles = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var authors = new JsonObject();
        if (Directory.Exists(overrides))
        {
            foreach (var file in Directory.GetFiles(overrides, "*.json").Order(StringComparer.Ordinal))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var node = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
                if (name == "_authors")
                {
                    authors = node["authors"]?.AsObject() ?? new JsonObject();
                }
                else
                {
                    overrideFiles[name] = node;
                }
            }
        }
        if (listed is not null && Directory.Exists(listed))
        {
            foreach (var file in Directory.GetFiles(listed, "*.json").Order(StringComparer.Ordinal))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                overrideFiles[name] = Listed.Combine(JsonNode.Parse(File.ReadAllText(file))!.AsObject(), overrideFiles.GetValueOrDefault(name));
            }
        }
        var entries = File.Exists(optout) ? JsonNode.Parse(File.ReadAllText(optout))!["repos"]!.AsArray().OfType<JsonObject>().ToList() : [];
        var opt = entries.Select(r => Generator.Str(r["repo"])!.Trim()).ToList();
        var ids = entries.Select(r => r["ownerId"] is JsonValue v && v.TryGetValue<long>(out var id) ? id : 0).Where(id => id > 0).ToHashSet();
        return new(cat, rows, checked_, overrideFiles, authors, opt) { OptOutIds = ids };
    }

    /// <summary>The GitHub account IDs on the never-add list (its entries' ownerId): matched whatever the account is called now.</summary>
    public IReadOnlySet<long> OptOutIds { get; init; } = new HashSet<long>();

    /// <summary>On the never-add list: by name (owner/name, or owner), or by its owner's account ID (discovery's ownerId).</summary>
    public bool OptedOut(string repo) => OptOut.Any(o => o.Contains('/')
            ? o.Equals(repo, StringComparison.OrdinalIgnoreCase)
            : repo.StartsWith(o + "/", StringComparison.OrdinalIgnoreCase))
        || OptOutIds.Count > 0 && Candidates.TryGetValue(repo, out var row) && row["ownerId"] is JsonValue v && v.TryGetValue<long>(out var id) && OptOutIds.Contains(id);
}

/// <summary>Cleaning the author's own text: colour codes, textures, versions and load conditions out.</summary>
static partial class Text
{
    /// <summary>
    /// A name's leading tag in angle brackets as plain words: "&lt;DBM Core&gt; Main Core" gives "DBM Core Main Core", and a
    /// tag that repeats the next word goes ("&lt;BGNext&gt; BGNext Raid" gives "BGNext Raid"). Square brackets stay.
    /// </summary>
    public static string Untag(string name)
    {
        var m = LeadingTag().Match(name);
        if (!m.Success)
        {
            return name;
        }
        var tag = m.Groups[1].Value.Trim();
        var rest = m.Groups[2].Value.Trim();
        return rest.Length == 0 ? tag
            : rest.StartsWith(tag, StringComparison.OrdinalIgnoreCase) && (rest.Length == tag.Length || !char.IsLetterOrDigit(rest[tag.Length])) ? rest
            : $"{tag} {rest}";
    }

    [GeneratedRegex(@"^<([^<>]+)>\s*(.*)$")]
    private static partial Regex LeadingTag();

    /// <summary>
    /// An author's name from a .toc: its email address dropped, in round, angle or square brackets or on its own (an
    /// address is never shown as a name), then cleaned like any name. A handle like "Name@GitHub" isn't an address.
    /// </summary>
    public static string Author(string? text) => Clean(text is null ? null : Email().Replace(text, " "), dropVersions: true);

    [GeneratedRegex(@"[(<\[]\s*(?:mailto:)?[\w.+-]+@[\w-]+(?:\.[\w-]+)+\s*[)>\]]|(?:mailto:)?[\w.+-]+@[\w-]+(?:\.[\w-]+)+", RegexOptions.IgnoreCase)]
    private static partial Regex Email();

    /// <summary>Whether a name still holds an email address.</summary>
    public static bool HasEmail(string? text) => text is not null && Email().IsMatch(text);

    public static string Clean(string? text, bool dropVersions)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }
        // Packager placeholders (@project-version@, @localization(locale="enUS", key="TOC_NOTES")@) are never part of a
        // name or summary.
        var s = System.Text.RegularExpressions.Regex.Replace(text, "@[A-Za-z0-9_-]+(\\([^()@]*\\))?@", "");
        s = Colour().Replace(s, "");
        s = s.Replace("|r", "", StringComparison.OrdinalIgnoreCase).Replace("|n", " ", StringComparison.OrdinalIgnoreCase);
        s = Texture().Replace(s, "");
        s = Conditions().Replace(s, "");
        if (dropVersions)
        {
            s = Version().Replace(s, "");
        }
        s = EmptyBrackets().Replace(s, "");
        s = Spaces().Replace(s, " ").Trim();
        // A leading "!" is a load-order prefix (!!!LuaWorkbench), not part of the name; a trailing one is (Ding!).
        return s.Trim(' ', '-', '|', ':', ',', '–', '—').Trim().TrimStart('!').TrimStart();
    }

    /// <summary>A summary: cleaned, then fitted (<see cref="Fit"/>).</summary>
    public static string Summary(string? text) => Fit(Clean(text, dropVersions: false));

    /// <summary>
    /// A summary's text fitted to <see cref="Settings.SummaryLength"/> characters: kept whole when it fits (the app trims it to each
    /// place's space); a longer one ends at its last sentence end within the limit, when that keeps at least half of it,
    /// else at a word with "…".
    /// </summary>
    public static string Fit(string s)
    {
        if (s.Length <= Settings.SummaryLength)
        {
            return s;
        }
        for (var i = Settings.SummaryLength; i >= Settings.SummaryLength / 2; i--)
        {
            // A sentence ends at . ! ? (or their full-width forms) followed by a space, or at a full-width one by itself.
            if ("。！？".Contains(s[i - 1], StringComparison.Ordinal) || (".!?".Contains(s[i - 1], StringComparison.Ordinal) && char.IsWhiteSpace(s[i])))
            {
                return s[..i];
            }
        }
        var cut = s.LastIndexOf(' ', Settings.SummaryLength - 1);
        return s[..(cut > Settings.SummaryLength / 2 ? cut : Settings.SummaryLength - 1)].TrimEnd(' ', ',', ';', ':', '-') + "…";
    }

    /// <summary>An ID from a name: lowercase letters and digits, words joined by single hyphens (WeakAuras gives weakauras, DBM-Core dbm-core).</summary>
    public static string Slug(string text)
    {
        var s = NotIdChars().Replace(text.ToLowerInvariant(), "-").Trim('-');
        s = Hyphens().Replace(s, "-");
        return s.Length > 64 ? s[..64].TrimEnd('-') : s;
    }

    [GeneratedRegex(@"\|c[0-9a-fA-F]{8}", RegexOptions.IgnoreCase)]
    private static partial Regex Colour();

    [GeneratedRegex(@"\|[TA][^|]*\|[ta]")]
    private static partial Regex Texture();

    [GeneratedRegex(@"\[(Allow|Exclude)LoadGameType[^\]]*\]", RegexOptions.IgnoreCase)]
    private static partial Regex Conditions();

    // "v1.2.3", "1.2", "(1.0.4-beta)", "r123" ... standing alone.
    [GeneratedRegex(@"(?<![\w.-])[\(\[]?(v|r)?\d+(\.\d+)+([-_.+][0-9A-Za-z.]+)?[\)\]]?(?![\w.])|(?<![\w.])\(?v\d+\)?(?![\w.])", RegexOptions.IgnoreCase)]
    private static partial Regex Version();

    [GeneratedRegex(@"\(\s*\)|\[\s*\]")]
    private static partial Regex EmptyBrackets();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NotIdChars();

    [GeneratedRegex(@"-+")]
    private static partial Regex Hyphens();
}

/// <summary>The catalog's closed tag list, and the author's own tags from the .toc's Category and the repository's topics.</summary>
static class Tags
{
    /// <summary>
    /// The list tags.json rows are chosen against (their "list"). A row on it decides its entry's tags; one on the
    /// unhinted list keeps the author's first, as before; one from an earlier list is used only for an untagged entry.
    /// </summary>
    public const int ListVersion = 3;

    /// <summary>The same closed list, chosen without the author's words as a hint: the author's own tags come first.</summary>
    public const int UnhintedListVersion = 2;

    /// <summary>The closed list in display order, as published in tagList. The schema's enum names the same IDs.</summary>

    public static readonly (string Id, string Name, string Group, bool Discover)[] List =
    [
        ("interface-suites", "Interface suites", "interface", true),
        ("unit-frames", "Unit frames", "interface", true),
        ("action-bars", "Action bars", "interface", true),
        ("nameplates", "Nameplates", "interface", true),
        ("tooltips", "Tooltips", "interface", true),
        ("keybinds-macros", "Keybinds and macros", "interface", true),
        ("controller", "Controller", "interface", true),
        ("info-bars", "Info bars", "interface", true),
        ("skins-fonts", "Skins and fonts", "interface", true),
        ("interface-tweaks", "Interface tweaks", "interface", true),
        ("combat", "Combat", "playing", true),
        ("dungeons-raids", "Dungeons and raids", "playing", true),
        ("class", "Class", "playing", true),
        ("pvp", "PvP", "playing", true),
        ("quests", "Quests", "playing", true),
        ("leveling", "Leveling", "playing", true),
        ("map-travel", "Map and travel", "playing", true),
        ("bags", "Bags", "items", true),
        ("gear", "Gear", "items", true),
        ("loot", "Loot", "items", true),
        ("professions", "Professions", "items", true),
        ("auction-house", "Auction house", "items", true),
        ("gold-trade", "Gold and trade", "items", true),
        ("collections", "Collections", "items", true),
        ("chat", "Chat", "people", true),
        ("social-guild", "Social and guild", "people", true),
        ("roleplay", "Roleplay", "people", true),
        ("sound-music", "Sound and music", "other", true),
        ("alts-records", "Alts and records", "other", true),
        ("games", "Games", "other", true),
        ("settings-performance", "Settings and performance", "other", true),
        ("addon-dev", "For add-on authors", "other", false),
        ("other", "Other", "other", true),
    ];

    public static JsonArray ListJson() => new(List.Select(t =>
    {
        var o = new JsonObject { ["id"] = t.Id, ["name"] = t.Name, ["group"] = t.Group };
        if (!t.Discover)
        {
            o["discover"] = false;
        }
        return (JsonNode)o;
    }).ToArray());

    // The author's Category and topics, most specific first ("Bags & Inventory" is bags). A key of 3 letters or fewer, or
    // ending in '.', is a whole word ("class." isn't "classic"); a longer one is the start of a word ("quests").
    static readonly (string Tag, string[] Words)[] Map =
    [
        ("auction-house", ["auction"]),
        ("bags", ["bag", "bags.", "inventory", "bank"]),
        ("professions", ["profession", "crafting", "tradeskill", "gathering", "herbalism", "mining", "fishing", "cooking", "enchanting", "alchemy"]),
        ("quests", ["quest"]),
        ("leveling", ["leveling", "levelling", "level-up"]),
        ("map-travel", ["map", "maps.", "minimap", "navigation", "coordinates", "waypoint", "travel", "flight path"]),
        ("dungeons-raids", ["dungeon", "raid", "boss", "group finder", "lfg", "dbm", "mythic"]),
        ("pvp", ["pvp", "arena", "battleground"]),
        ("loot", ["loot"]),
        ("gold-trade", ["gold", "economy", "vendor", "mailbox"]),
        ("collections", ["collection", "transmog", "mounts.", "pet", "pets.", "toys.", "achievement"]),
        ("gear", ["gear", "equipment", "item level"]),
        ("chat", ["chat", "whisper", "communication"]),
        ("social-guild", ["guild", "social", "friends."]),
        ("roleplay", ["roleplay", "role play", "role-play", "rp"]),
        ("class", ["class.", "classes.", "rotation", "hunter", "warlock", "rogue", "druid", "paladin", "priest", "mage", "shaman", "warrior"]),
        ("combat", ["combat", "damage", "dps", "threat", "cooldown", "buff", "debuff", "healing", "aura"]),
        ("unit-frames", ["unit frame", "unit-frame", "unitframe", "raid frame"]),
        ("action-bars", ["action bar", "action-bar", "actionbar"]),
        ("nameplates", ["nameplate", "name plate"]),
        ("tooltips", ["tooltip"]),
        ("keybinds-macros", ["keybind", "key binding", "macro"]),
        ("controller", ["controller", "gamepad", "consoleport"]),
        ("info-bars", ["databroker", "data broker", "ldb", "info bar"]),
        ("skins-fonts", ["skin.", "skins.", "reskin", "font", "masque"]),
        ("sound-music", ["sound", "music", "audio"]),
        ("settings-performance", ["performance", "fps.", "cvar"]),
        ("addon-dev", ["library", "libraries", "developer", "development", "dev tool"]),
        ("interface-tweaks", ["user interface", "ui", "hud", "interface enhancement"]),
    ];

    public static List<string> From(string? category, IEnumerable<string> topics)
    {
        var tags = new List<string>();
        foreach (var text in new[] { category ?? "" }.Concat(topics))
        {
            var words = " " + text.ToLowerInvariant().Replace('&', ' ').Replace('_', ' ') + " ";
            foreach (var (tag, keys) in Map)
            {
                if (!tags.Contains(tag) && keys.Any(k => Matches(words, k)))
                {
                    tags.Add(tag);
                }
            }
        }
        return tags.Take(3).ToList();
    }

    // "ui" as a word, not inside "guild"; longer keys as a prefix of a word ("quests", "professions").
    static bool Matches(string words, string key) => key.Length <= 3 || key.EndsWith('.')
        ? Regex.IsMatch(words, $@"(?<![a-z]){Regex.Escape(key.TrimEnd('.'))}(?![a-z])")
        : Regex.IsMatch(words, $@"(?<![a-z]){Regex.Escape(key)}");
}

/// <summary>One add-on whose release passed for the scope edition: its discovery row and its check.</summary>
sealed record Listing(string Repo, JsonObject Row, JsonObject Good, JsonObject Main, List<string> Folders, string MainFolder, int? CurseForge, string Published,
    string? TagPrefix = null)
{
    public string Owner => Repo[..Repo.IndexOf('/')];

    /// <summary>The release check's row, for the logo files it found in the repo.</summary>
    public JsonObject? Check { get; init; }
}

/// <summary>
/// An author's support links, from their repos' FUNDING.yml as GitHub reads it. A wrong link sends a player's money to
/// the wrong person, so only links that pass every rule are kept, and every refusal is reported.
/// </summary>
static class Support
{
    static readonly System.Text.RegularExpressions.Regex Https = new(@"^https://[^/\s]+(/\S*)?$");
    static readonly HashSet<string> Shorteners = new(StringComparer.OrdinalIgnoreCase)
    {
        "bit.ly", "tinyurl.com", "t.co", "goo.gl", "is.gd", "ow.ly", "buff.ly", "rebrand.ly", "cutt.ly", "shorturl.at", "rb.gy", "tiny.cc",
    };

    /// <summary>
    /// The links of one repo, or why each was refused: a GitHub Sponsors link needs a Sponsors listing and must be the
    /// repo owner's (or a public member's of the organisation that owns it); every link must be https, and a custom one
    /// can't be a link shortener.
    /// </summary>
    public static (List<string> Links, List<string> Refused) FromRow(JsonObject row)
    {
        var links = new List<string>();
        var refused = new List<string>();
        var repo = row["repo"]?.GetValue<string>() ?? "";
        foreach (var f in row["funding"]?.AsArray().OfType<JsonObject>() ?? [])
        {
            var platform = f["platform"]?.GetValue<string>() ?? "";
            var url = Upgrade(f["url"]?.GetValue<string>() ?? "");
            if (platform == "GITHUB")
            {
                var m = System.Text.RegularExpressions.Regex.Match(url, @"^https://github\.com/(?:sponsors/)?([A-Za-z0-9][A-Za-z0-9-]{0,38})/?$");
                if (!m.Success)
                {
                    refused.Add($"{repo}: {url} isn't a GitHub account");
                }
                else if (f["ownerOrMember"]?.GetValue<bool>() != true)
                {
                    refused.Add($"{repo}: github.com/sponsors/{m.Groups[1].Value} isn't the repo's owner or a public member of its organisation");
                }
                else if (f["sponsors"]?.GetValue<bool>() != true)
                {
                    refused.Add($"{repo}: {m.Groups[1].Value} has no GitHub Sponsors listing");
                }
                else
                {
                    links.Insert(links.Count(l => l.StartsWith("https://github.com/sponsors/", StringComparison.Ordinal)), $"https://github.com/sponsors/{m.Groups[1].Value}");
                }
                continue;
            }
            if (!Https.IsMatch(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                refused.Add($"{repo}: {url} isn't an https link");
            }
            else if (platform == "CUSTOM" && IsShortLink(uri))
            {
                // Discovery asked the shortener where it leads; the real page is listed, never the short link.
                var resolved = f["resolved"]?.GetValue<string>();
                if (resolved is not null && Https.IsMatch(resolved) && Uri.TryCreate(resolved, UriKind.Absolute, out var real) && !IsShortLink(real))
                {
                    links.Add(resolved);
                }
                else
                {
                    refused.Add($"{repo}: {url} is a link shortener that didn't resolve to an https page");
                }
            }
            else
            {
                links.Add(url);
            }
        }
        return (links, refused);
    }

    static bool IsShortLink(Uri uri) => Shorteners.Contains(uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host);

    /// <summary>
    /// The same page over https: FUNDING.yml's custom links are often written as "paypal.me/name" or "http://...". Any
    /// other scheme is left as it is, and refused.
    /// </summary>
    public static string Upgrade(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "https://" + url[7..]
        : !url.Contains("://", StringComparison.Ordinal) && url.Length > 0 && !url.StartsWith('/') ? "https://" + url
        : url;

    /// <summary>
    /// An author's links from all their repos, GitHub Sponsors first, each once (case and a final "/" ignored). Then the
    /// Sponsors listing of each repo's owner (discovery's ownerSponsors), which GitHub ties to the account that owns the
    /// repo, so it needs no FUNDING.yml: after the FUNDING.yml links, unless one of them is already that listing.
    /// </summary>
    public static (List<string> Links, List<string> Refused) ForAuthor(IEnumerable<JsonObject> rows)
    {
        var sorted = rows.OrderBy(r => r["repo"]?.GetValue<string>(), StringComparer.OrdinalIgnoreCase).ToList();
        var all = sorted.Select(FromRow).ToList();
        var links = all.SelectMany(a => a.Links).ToList();
        var listings = sorted.Where(r => r["ownerSponsors"] is JsonValue v && v.TryGetValue<bool>(out var has) && has)
            .Select(r => r["repo"]?.GetValue<string>() ?? "").Where(r => r.IndexOf('/') > 0)
            .Select(r => $"https://github.com/sponsors/{r[..r.IndexOf('/')]}").Where(l => GitHubAccount.IsMatch(l));
        var ordered = links.Where(l => l.StartsWith("https://github.com/sponsors/", StringComparison.Ordinal))
            .Concat(links.Where(l => !l.StartsWith("https://github.com/sponsors/", StringComparison.Ordinal)))
            .Concat(listings)
            .DistinctBy(Key).ToList();
        return (ordered, all.SelectMany(a => a.Refused).Distinct().ToList());
    }

    /// <summary>
    /// A donation link in a README: the page, and the account name it names (null for an opaque PayPal button, which
    /// doesn't say whose it is).
    /// </summary>
    public sealed record Found(string Url, string? Name);

    static readonly System.Text.RegularExpressions.Regex ReadmeLinkPattern = new(
        @"https?://(?:www\.)?(ko-fi\.com|patreon\.com|buymeacoffee\.com|paypal\.me|paypal\.com|liberapay\.com|opencollective\.com|streamlabs\.com|github\.com/sponsors)/([^\s)\]""'<>]*)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static readonly System.Text.RegularExpressions.Regex Handle = new("^[A-Za-z0-9][A-Za-z0-9_.-]{0,59}$");
    /// <summary>First path parts that are a site's own pages or images (buttons and badges), never someone's page.</summary>
    static readonly HashSet<string> NotAPage = new(StringComparer.OrdinalIgnoreCase)
    {
        "img", "image", "images", "assets", "static", "cdn", "api", "home", "login", "signup", "explore", "join", "donate", "c", "s", "widget", "widgets",
    };

    /// <summary>The same link however it's written: case, "www." and a final "/" ignored.</summary>
    public static string Key(string url) =>
        url.TrimEnd('/').ToLowerInvariant() is var key && key.StartsWith("https://www.", StringComparison.Ordinal) ? "https://" + key[12..] : key;

    /// <summary>
    /// The donation links in a README (Ko-fi, Patreon, Buy Me a Coffee, PayPal, Liberapay, Open Collective, Streamlabs,
    /// GitHub Sponsors), each as its page, once. Button images and badges (ko-fi.com/img/..., buymeacoffee.com/assets/...)
    /// aren't pages and are left out.
    /// </summary>
    public static List<Found> InReadme(string? text)
    {
        var found = new List<Found>();
        foreach (System.Text.RegularExpressions.Match m in ReadmeLinkPattern.Matches(text ?? ""))
        {
            var host = m.Groups[1].Value.ToLowerInvariant();
            var path = m.Groups[2].Value.TrimEnd('.', ',', ';', ':', '!', '*', '_');
            if (host == "paypal.com")
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(path, @"^(donate/?|cgi-bin/webscr)\?\S*\b(hosted_button_id|business)=[A-Za-z0-9@._%-]+"))
                {
                    found.Add(new($"https://www.paypal.com/{path}", null));
                }
                else if (System.Text.RegularExpressions.Regex.Match(path, "^paypalme/([^/?#]+)") is { Success: true } me && Handle.IsMatch(me.Groups[1].Value))
                {
                    found.Add(new($"https://paypal.me/{me.Groups[1].Value}", me.Groups[1].Value));
                }
                continue;
            }
            var parts = path.Split('?', '#')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
            var name = host == "patreon.com" && parts is ["c", var named, ..] ? named : parts.FirstOrDefault();
            if (name is null || NotAPage.Contains(name) || !Handle.IsMatch(name))
            {
                continue;
            }
            found.Add(new(host switch
            {
                "github.com/sponsors" => $"https://github.com/sponsors/{name}",
                "streamlabs.com" => $"https://streamlabs.com/{name}/tip",
                _ => $"https://{host}/{name}",
            }, name));
        }
        return found.DistinctBy(f => Key(f.Url)).ToList();
    }

    /// <summary>The README of each listed GitHub add-on's repo, from details.cs's files (repo and about); none without them.</summary>
    public static Dictionary<string, string> ReadReadmes(string dir)
    {
        var readmes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(dir))
        {
            return readmes;
        }
        foreach (var file in Directory.GetFiles(dir, "*.json").Order(StringComparer.Ordinal))
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(file));
                if (Generator.Str(node?["repo"]) is { } repo && Generator.Str(node?["about"]) is { } about)
                {
                    readmes[repo] = readmes.TryGetValue(repo, out var other) ? other + "\n" + about : about;
                }
            }
            catch (JsonException)
            {
            }
        }
        return readmes;
    }

    /// <summary>Which authors' READMEs carry each link (by <see cref="Key"/>).</summary>
    public static Dictionary<string, HashSet<string>> ReadmeIndex(Dictionary<string, List<JsonObject>> reposOf, IReadOnlyDictionary<string, string>? readmes)
    {
        var index = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (author, rows) in reposOf)
        {
            foreach (var row in rows)
            {
                if (readmes is null || Generator.Str(row["repo"]) is not { } repo || !readmes.TryGetValue(repo, out var text))
                {
                    continue;
                }
                foreach (var f in InReadme(text))
                {
                    if (!index.TryGetValue(Key(f.Url), out var set))
                    {
                        index[Key(f.Url)] = set = new(StringComparer.Ordinal);
                    }
                    set.Add(author);
                }
            }
        }
        return index;
    }

    /// <summary>
    /// An author's donation links from their repos' READMEs. Ports often keep the original author's README, links and all,
    /// and some READMEs link someone else's page, and a wrong link sends a player's money to the wrong person: one is
    /// listed by itself only when it names the repo's own GitHub account and no other author's README has it. Anything
    /// else (another name, an opaque PayPal button, a link another author's README has too) waits for the maintainer's
    /// okay in support.json ("okayed", with a reason); one the maintainer refused ("refused") isn't shown again. The
    /// owner's own GitHub Sponsors page is left to its listing (discovery's ownerSponsors).
    /// </summary>
    public static (List<string> Links, List<(string Url, string Reason)> Waiting) FromReadmes(string author, IEnumerable<JsonObject> rows,
        IReadOnlyDictionary<string, string>? readmes, Dictionary<string, HashSet<string>> index, JsonObject? decisions)
    {
        HashSet<string> Decided(string list) => (decisions?[list]?.AsArray() ?? []).OfType<JsonObject>()
            .Where(o => Generator.Str(o["author"]) == author).Select(o => Key(Generator.Str(o["url"]) ?? "")).ToHashSet(StringComparer.Ordinal);
        var (okayed, refused) = (Decided("okayed"), Decided("refused"));
        var links = new List<string>();
        var waiting = new List<(string Url, string Reason)>();
        foreach (var row in rows.OrderBy(r => Generator.Str(r["repo"]), StringComparer.OrdinalIgnoreCase))
        {
            if (readmes is null || Generator.Str(row["repo"]) is not { } repo || repo.IndexOf('/') <= 0 || !readmes.TryGetValue(repo, out var text))
            {
                continue;
            }
            var owner = repo[..repo.IndexOf('/')];
            foreach (var f in InReadme(text))
            {
                var key = Key(f.Url);
                var others = index.GetValueOrDefault(key)?.Where(a => a != author).Order(StringComparer.Ordinal).ToList() ?? [];
                if (refused.Contains(key))
                {
                    continue;
                }
                if (okayed.Contains(key))
                {
                    links.Add(f.Url);
                }
                else if (f.Name is null)
                {
                    waiting.Add((f.Url, $"in {repo}'s README: a PayPal button doesn't say whose it is"));
                }
                else if (others.Count > 0)
                {
                    waiting.Add((f.Url, $"in {repo}'s README, and in {string.Join(", ", others)}'s too"));
                }
                else if (!f.Name.Equals(owner, StringComparison.OrdinalIgnoreCase))
                {
                    waiting.Add((f.Url, $"in {repo}'s README: {f.Name} isn't the GitHub account {owner}"));
                }
                else if (!f.Url.StartsWith("https://github.com/sponsors/", StringComparison.Ordinal))
                {
                    links.Add(f.Url);
                }
            }
        }
        var listed = links.DistinctBy(Key).ToList();
        var shown = listed.Select(Key).ToHashSet(StringComparer.Ordinal);
        return (listed, waiting.Where(w => shown.Add(Key(w.Url))).ToList());
    }

    static readonly System.Text.RegularExpressions.Regex GitHubAccount = new(@"^https://github\.com/sponsors/[A-Za-z0-9][A-Za-z0-9-]{0,38}$");

    /// <summary>Support links that appeared, changed or went away since the previous catalog, for a person to look at.</summary>
    public static List<string> Changes(JsonObject? before, JsonObject after)
    {
        var notes = new List<string>();
        foreach (var id in (before?.Select(p => p.Key) ?? []).Union(after.Select(p => p.Key)).Order(StringComparer.Ordinal))
        {
            var old = Generator.Strings(before?[id]?["sponsor"]);
            var now = Generator.Strings(after[id]?["sponsor"]);
            if (!old.SequenceEqual(now) && (old.Count > 0 || now.Count > 0) && (before?.ContainsKey(id) == true || now.Count > 0))
            {
                notes.Add($"{id}: support links {(old.Count == 0 ? "added" : now.Count == 0 ? "removed" : "changed")}: {(old.Count > 0 ? string.Join(" ", old) + " -> " : "")}{(now.Count > 0 ? string.Join(" ", now) : "none")}");
            }
        }
        return notes;
    }
}

sealed class Result
{
    public List<JsonObject> Addons { get; } = [];
    public JsonObject Authors { get; } = new();
    /// <summary>Each GitHub-released entry's last good release per edition, from the release check, by entry ID.</summary>
    public Dictionary<string, (string Repo, JsonObject Good)> Good { get; } = new(StringComparer.Ordinal);
    /// <summary>Each GitHub-released entry's repository's permanent ID, by entry ID, for ids.json.</summary>
    public Dictionary<string, long> RepoIds { get; } = new(StringComparer.Ordinal);
    /// <summary>This run's listings from declared pages, for the maintainer's sealed record (Generator.Declared); null when none were looked at.</summary>
    public JsonObject? Declared { get; set; }
    /// <summary>The tags the catalog allows, published as tagList; null leaves it out.</summary>
    public JsonArray? TagList { get; set; }
    /// <summary>The orders and picks for finding add-ons, by edition key ("all" for every edition), published as rankings.</summary>
    public JsonObject? Rankings { get; set; }
    /// <summary>A contested entry's releases as last published (versions.json), by entry ID, published in place of <see cref="Good"/>'s.</summary>
    public Dictionary<string, JsonObject> HeldVersions { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, List<string>> Dropped { get; } = new(StringComparer.Ordinal);
    public List<string> Notices { get; } = [];
    /// <summary>README support links that need the maintainer's okay in support.json, each with its author and why.</summary>
    public List<string> SupportWaiting { get; } = [];
    /// <summary>
    /// New GitHub repos held for the maintainer to review. The report gives the number only: which repos and why stay out of
    /// public text, so a hold never tells anyone what players have.
    /// </summary>
    public int Held { get; set; }

    /// <summary>
    /// Repos with a release that are listed from their declared pages instead (step 5b): listed from them before and not
    /// confirmed yet, or new and declaring the very page players have the add-on from.
    /// </summary>
    public HashSet<string> FromPages { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Repos held because copies from several GitHub owners ship their add-on and none is clearly the original, with that
    /// add-on's main folder (lower-cased): the sealed held record keeps the folder contested (--held-out).
    /// </summary>
    public Dictionary<string, string> Contested { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The held repos with their reasons, for the maintainer's sealed record only (--held-out), never the report.</summary>
    public List<(string Repo, string Reason)> HeldRepos { get; } = [];

    public void Hold(string repo, string reason)
    {
        Held++;
        HeldRepos.Add((repo, reason));
    }
    /// <summary>Icons to fetch: an entry and where its icon may come from, best first.</summary>
    public List<(JsonObject Entry, List<IconSource> Sources)> IconJobs { get; } = [];

    public void Drop(string reason, string what)
    {
        if (!Dropped.TryGetValue(reason, out var list))
        {
            Dropped[reason] = list = [];
        }
        list.Add(what);
    }

    public string Report()
    {
        var md = new StringBuilder("## Generated catalog\n\n");
        md.AppendLine($"{Addons.Count} add-ons (open editions {string.Join(", ", Settings.Open)}), {Authors.Count} authors, {Addons.Count(a => a["icon"] is not null)} with an icon.").AppendLine();
        foreach (var (reason, list) in Dropped)
        {
            md.AppendLine($"- Not listed, {reason}: {list.Count}" + (list.Count <= 10 ? $" ({string.Join(", ", list)})" : ""));
        }
        if (Held > 0)
        {
            md.AppendLine($"- Held for the maintainer to review: {Held} new GitHub repo{(Held == 1 ? "" : "s")}");
        }
        foreach (var notice in Notices)
        {
            md.AppendLine($"- {notice}");
        }
        if (SupportWaiting.Count > 0)
        {
            md.AppendLine().AppendLine("### Support links waiting for the maintainer's okay").AppendLine()
                .AppendLine("From READMEs, not listed until `support.json` okays them (or refuses them, so they aren't shown again):").AppendLine();
            foreach (var waiting in SupportWaiting)
            {
                md.AppendLine($"- {waiting}");
            }
        }
        return md.AppendLine().ToString();
    }
}

static class Generator
{
    static readonly string[] OverrideOnly = ["repo", "repoId", "tagPrefix", "partOf", "authorName", "$schema", "$comment"];
    static readonly string[] FieldOrder = ["id", "name", "otherNames", "summary", "summaries", "languages", "author", "tags", "icon", "iconSize", "added", "sources", "links", "folders", "tocPath",
        "editions", "requires", "requiresFolders", "optional", "conflicts", "similar", "notes", "ownApp", "linkOnly", "standing", "places", "withdrawn", "githubWithdrawn", "overrides", "from"];

    public static List<string> Strings(JsonNode? node) => node?.AsArray().Select(s => s!.GetValue<string>()).ToList() ?? [];

    public static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    /// <summary>The catalog schema's folder pattern.</summary>
    static readonly System.Text.RegularExpressions.Regex PlainFolderPattern = new("^[A-Za-z0-9_!]([A-Za-z0-9_.! -]*[A-Za-z0-9_!-])?$");

    static System.Text.RegularExpressions.Regex PlainFolder() => PlainFolderPattern;

    /// <summary>Many folders that don't share a name with the main one: a bundle of unrelated add-ons, not one add-on.</summary>
    public static bool IsCompilation(IReadOnlyList<string> folders, string main)
    {
        var stem = main.Length >= 3 ? main[..3] : main;
        return folders.Count(f => !f.StartsWith(stem, StringComparison.OrdinalIgnoreCase) && !f.StartsWith('!')) > 5;
    }

    /// <summary>
    /// The add-on's CurseForge project: the one its main folder's own .toc declares (OwnToc), else the one its own parts
    /// declare (folders named after the main one, VuhDoOptions beside VuhDo) when they agree. Never a bundled add-on's or
    /// library's (DandersMover in DandersFrames, oUF in Libs/), which discovery may have picked as the repo's .toc.
    /// </summary>
    static int? CurseForgeId(JsonObject row, string mainFolder, IEnumerable<string> folders)
    {
        static int? Id(JsonObject? toc) => int.TryParse(Str(toc?["curseforge"]), out var id) && id > 0 ? id : null;
        if (Id(OwnToc(row, mainFolder)) is { } own)
        {
            return own;
        }
        var parts = folders.Where(f => f.Length > mainFolder.Length && f.StartsWith(mainFolder, StringComparison.OrdinalIgnoreCase))
            .Select(f => Id(TocFor(row, f))).OfType<int>().Distinct().ToList();
        return parts.Count == 1 ? parts[0] : null;
    }

    /// <summary>The GitHub repos, CurseForge IDs and folders an entry (previous or override) is known by.</summary>
    public static (List<string> Repos, List<int> CurseForge, List<string> Folders) Keys(JsonObject entry)
    {
        var sources = entry["sources"]?.AsArray().Select(s => s!.AsObject()).ToList() ?? [];
        var repos = sources.Where(s => Str(s["type"]) == "github").Select(s => Str(s["repo"])!).ToList();
        if (Str(entry["repo"]) is { } repo)
        {
            repos.Add(repo);
        }
        var cf = sources.Where(s => Str(s["type"]) == "curseforge").Select(s => s["projectId"]!.GetValue<int>()).ToList();
        return (repos, cf, Strings(entry["folders"]));
    }

    /// <summary>The run report's heading for a dropped re-upload that may be a hand-listed add-on's official source.</summary>
    public const string OfficialSourceReason = "possibly the official source for a hand-listed add-on (not listed: confirm and switch, or ask)";

    /// <summary>
    /// What ties a repo dropped as a re-upload of the hand-listed <paramref name="entry"/> to it. The repo's claim (its
    /// .toc names the entry's CurseForge project or Wago ID) can be written by anyone; the catalog's side (its owner is a
    /// profile on the entry's curated author record, or the entry's own links point to it) was set by a person here.
    /// </summary>
    public static List<(string Text, bool CatalogSide)> OfficialSignals(JsonObject entry, Listing l, JsonObject curatedAuthors)
    {
        var signals = new List<(string Text, bool CatalogSide)>();
        var sources = entry["sources"]?.AsArray().Select(s => s!.AsObject()).ToList() ?? [];
        if (l.CurseForge is { } cf && sources.Any(s => Str(s["type"]) == "curseforge" && s["projectId"]?.GetValue<int>() == cf))
        {
            signals.Add(("its .toc names the entry's CurseForge project", false));
        }
        if (Str(OwnToc(l.Row, l.MainFolder)["wago"])?.Trim() is { Length: > 0 } wago
            && (sources.Any(s => Str(s["type"]) == "wago" && string.Equals(Str(s["id"]), wago, StringComparison.Ordinal))
                || string.Equals(Str(entry["links"]?["wago"])?.TrimEnd('/').Split('/')[^1], wago, StringComparison.Ordinal)))
        {
            signals.Add(("its .toc names the entry's Wago project", false));
        }
        var profile = $"https://github.com/{l.Owner}";
        if (Str(entry["author"]) is { } author && curatedAuthors[author]?["profiles"]?.AsArray()
                .Any(p => string.Equals(Str(p)?.TrimEnd('/'), profile, StringComparison.OrdinalIgnoreCase)) == true)
        {
            signals.Add(("its owner is on the author's record", true));
        }
        var repoUrl = $"https://github.com/{l.Repo}";
        if (entry["links"]?.AsObject().Any(link => Str(link.Value)?.TrimEnd('/') is { } url
                && (url.Equals(repoUrl, StringComparison.OrdinalIgnoreCase) || url.StartsWith(repoUrl + "/", StringComparison.OrdinalIgnoreCase))) == true)
        {
            signals.Add(("the entry's own links point to it", true));
        }
        return signals;
    }

    static bool Matches(JsonObject entry, Listing l, bool byFolder)
    {
        var (repos, cf, folders) = Keys(entry);
        return repos.Contains(l.Repo, StringComparer.OrdinalIgnoreCase)
            || (l.CurseForge is { } id && cf.Contains(id))
            || (byFolder && folders.Contains(l.MainFolder, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The main folders (lower-cased) of add-ons players have that the catalog doesn't list, from the reports workflow's
    /// encrypted store (reports.cs held), never published. Readable false: the list couldn't be read or didn't validate.
    /// Withdraw: the repos of entries listed from their declared pages that players' reports withdrew, by repo, with why
    /// (carried forward by the reports run, so one stays withdrawn). Checked: those reports were checked against the rules;
    /// without that, no entry is newly listed from its declared pages. Confirmed: the repos of those entries whose confirmed
    /// files, as players' reports show them, name the repo, so its link and author are shown.
    /// </summary>
    public sealed record Hold(bool Readable, IReadOnlySet<string> Folders, IReadOnlyDictionary<string, string>? Withdraw = null, bool Checked = false,
        IReadOnlySet<string>? Confirmed = null, IReadOnlyDictionary<string, IReadOnlySet<string>>? Places = null, IReadOnlySet<string>? Contested = null);

    /// <summary>The held list from its file: anything missing or odd is unreadable, so the generator fails closed.</summary>
    public static Hold ReadHeld(string? path)
    {
        var none = new Hold(false, new HashSet<string>(StringComparer.Ordinal));
        try
        {
            if (path is null || !File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject o || o["folders"] is not JsonArray list)
            {
                return none;
            }
            var folders = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in list)
            {
                if (f is not JsonValue v || !v.TryGetValue<string>(out var folder) || folder.Length == 0 || folder != folder.ToLowerInvariant())
                {
                    return none;
                }
                folders.Add(folder);
            }
            var withdraw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var w in o["withdraw"] as JsonArray ?? [])
            {
                if (w is not JsonObject item || Str(item["repo"]) is not { } repo || Str(item["reason"]) is not { } reason)
                {
                    return none;
                }
                withdraw[repo] = reason;
            }
            var confirmed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in o["confirmed"] as JsonArray ?? [])
            {
                if (Str(r) is not { } repo)
                {
                    return none;
                }
                confirmed.Add(repo);
            }
            // The pages players have each folder from (site:ID), when the reports run gives them.
            var places = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
            foreach (var (folder, pages) in o["places"] as JsonObject ?? [])
            {
                if (folder.Length == 0 || folder != folder.ToLowerInvariant() || pages is not JsonArray list_
                    || list_.Any(p => Str(p) is not { } key || !PlaceKey().IsMatch(key)))
                {
                    return none;
                }
                places[folder] = list_.Select(p => Str(p)!).ToHashSet(StringComparer.Ordinal);
            }
            // The main folders held as contested before (copies from several owners, none clearly the original).
            var contested = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in o["contested"] as JsonArray ?? [])
            {
                if (Str(f) is not { Length: > 0 } folder || folder != folder.ToLowerInvariant())
                {
                    return none;
                }
                contested.Add(folder);
            }
            return new(true, folders, withdraw, o["checked"] is JsonValue c && c.TryGetValue<bool>(out var ran) && ran, confirmed, places, contested);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return none;
        }
    }

    /// <summary>
    /// Why a new GitHub repo looks like a mirror of someone else's add-on, or null: its name says it's a mirror, or its main
    /// .toc's Author is exactly another GitHub account's login (one of <paramref name="knownOwners"/>, the accounts discovery
    /// and the catalog know). The owner's author record (overrides/_authors.json) clears it when it names that account
    /// among its profiles, and so does that account's record naming the owner (an author's own organisation). A character or
    /// real name as Author is no evidence either way: about a third of genuine repos have one.
    /// </summary>
    public static string? MirrorOf(string repo, string? tocAuthor, IReadOnlySet<string> knownOwners, JsonObject authors,
        IReadOnlyDictionary<string, string>? created = null, string? ownerCreated = null)
    {
        var owner = repo.Split('/')[0];
        if (MirrorWord().IsMatch(repo.Split('/')[^1]))
        {
            return "its name says it's a mirror";
        }
        var author = Text.Clean(tocAuthor ?? "", dropVersions: false).Trim();
        if (author.Length == 0 || author.Equals(owner, StringComparison.OrdinalIgnoreCase) || !knownOwners.Contains(author))
        {
            return null;
        }
        bool Names(string? key, string login) => key is not null && authors[key.ToLowerInvariant()] is JsonObject record
            && (record["profiles"]?.AsArray() ?? []).Any(p => string.Equals(Str(p)?.TrimEnd('/'), $"https://github.com/{login}", StringComparison.OrdinalIgnoreCase));
        // Only an account older than the repo's owner's counts: a login registered (or reclaimed) after the author's own
        // account can't make the author's new repos look like copies of it.
        if (created?.GetValueOrDefault(author) is { } named && ownerCreated is not null && string.CompareOrdinal(named, ownerCreated) >= 0)
        {
            return null;
        }
        return Names(owner, author) || Names(author, owner) ? null : $"its .toc names another GitHub account as its author ({author})";
    }

    static readonly Regex PlaceKeyPattern = new("^(curseforge:[0-9]{1,10}|wago:[A-Za-z0-9]{1,32})$");
    static Regex PlaceKey() => PlaceKeyPattern;

    static readonly Regex MirrorWordPattern = new(@"(^|[^a-z])mirror([^a-z]|$)", RegexOptions.IgnoreCase);
    static Regex MirrorWord() => MirrorWordPattern;

    /// <summary>
    /// The entry a new GitHub repo looks like: any listed one, provisional too, with exactly its main folder; or an
    /// established one (not provisional) whose name or main folder, compared as words (<see cref="Words"/>, at least 4
    /// letters and digits), the repo's name or main folder is the same as, one letter off (6 or more of them), or has with
    /// only variant words added ("Bagnon Plus", "WeakAuras2"). A shared word alone ("Guild Roster" and "Guild") or a word
    /// inside another ("DragonflightUI" and "OnFlight") is no match, and an entry the repo's add-on requires (in
    /// <paramref name="needs"/>, its .toc's required add-ons) is skipped, as the repo is a plugin for it. Entries from the
    /// repo's own GitHub owner are skipped. Other near misses are left to the reports workflow's look-alike measure.
    /// </summary>
    public static string? LookAlike(string name, string mainFolder, string repo, IEnumerable<JsonObject> previous, IEnumerable<string>? needs = null)
    {
        var mine = new[] { Words(name), Words(mainFolder) }.Where(w => w.Length > 0).ToList();
        var required = new HashSet<string>(needs ?? [], StringComparer.OrdinalIgnoreCase);
        var owner = repo.Split('/')[0];
        foreach (var a in previous)
        {
            var owners = (a["sources"]?.AsArray() ?? []).OfType<JsonObject>().Where(s => Str(s["type"]) == "github").Select(s => Str(s["repo"])?.Split('/')[0]).OfType<string>();
            if (owners.Contains(owner, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }
            if (string.Equals(Str(a["folders"]?[0]), mainFolder, StringComparison.OrdinalIgnoreCase))
            {
                return Str(a["id"]);
            }
            if (Str(a["standing"]) == "provisional" || required.Contains(Str(a["folders"]?[0]) ?? ""))
            {
                continue;
            }
            var theirs = new[] { Words(Str(a["name"])), Words(Str(a["folders"]?[0])) }.Where(w => string.Concat(w).Length >= 4);
            if (theirs.Any(t => mine.Any(m => Alike(m, t))))
            {
                return Str(a["id"]);
            }
        }
        return null;
    }

    /// <summary>
    /// The first of a repo's folders a listed entry's own app installs (its <c>ownApp</c> folders: a name, or a prefix
    /// ending in *), with that entry's ID, as validate.cs compares them.
    /// </summary>
    public static (string Folder, string Id)? OwnAppCovers(IEnumerable<string> folders, IEnumerable<JsonObject> previous)
    {
        foreach (var a in previous)
        {
            foreach (var pattern in (a["ownApp"]?["folders"]?.AsArray() ?? []).Select(p => Str(p)).OfType<string>())
            {
                if (folders.FirstOrDefault(f => pattern.EndsWith('*') ? f.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
                    : string.Equals(f, pattern, StringComparison.OrdinalIgnoreCase)) is { } folder && Str(a["id"]) is { } id)
                {
                    return (folder, id);
                }
            }
        }
        return null;
    }

    /// <summary>Words that make a name a variant of another ("Bagnon Plus", "Bagnon Classic"), not a name of its own; a number or "v2" too.</summary>
    public static readonly HashSet<string> VariantWords = new(StringComparer.Ordinal)
    {
        "plus", "classic", "forever", "era", "tbc", "wotlk", "wrath", "cata", "mop", "retail", "anniversary", "vanilla", "hardcore", "sod",
        "fixed", "fix", "continued", "updated", "update", "reborn", "redux", "reloaded", "remastered", "revived", "edition", "port",
        "backport", "new", "lite", "addon", "wow", "mod", "fork", "the", "for", "and", "of",
    };

    /// <summary>
    /// A name as lower-case words of letters and digits: split at spaces and punctuation, before a capital that starts a
    /// word, and between letters and digits ("WeakAuras2 [Classic]" gives weak, auras, 2, classic).
    /// </summary>
    public static string[] Words(string? s)
    {
        var spaced = System.Text.RegularExpressions.Regex.Replace(s ?? "",
            "(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|(?<=[A-Za-z])(?=[0-9])|(?<=[0-9])(?=[A-Za-z])", " ");
        return System.Text.RegularExpressions.Regex.Split(spaced.ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 0).ToArray();
    }

    /// <summary>Whether a name (as <see cref="Words"/>) looks like another: the same letters, one letter off, or its words with only variant words added.</summary>
    static bool Alike(string[] mine, string[] theirs)
    {
        var (m, t) = (string.Concat(mine), string.Concat(theirs));
        if (m == t || OneLetterOff(m, t))
        {
            return true;
        }
        static bool Variant(string w) => VariantWords.Contains(w) || w.All(char.IsAsciiDigit) || (w.Length > 1 && w[0] == 'v' && w[1..].All(char.IsAsciiDigit));
        for (var i = 0; i + theirs.Length <= mine.Length; i++)
        {
            if (mine.AsSpan(i, theirs.Length).SequenceEqual(theirs) && mine.Take(i).Concat(mine.Skip(i + theirs.Length)).All(Variant))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Whether two names, as lower-case letters and digits, are one letter off (6 or more of them): one added, dropped or changed.</summary>
    public static bool OneLetterOff(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1 || Math.Min(a.Length, b.Length) < 6)
        {
            return false;
        }
        var (i, j, edits) = (0, 0, 0);
        while (i < a.Length && j < b.Length)
        {
            if (a[i] == b[j])
            {
                (i, j) = (i + 1, j + 1);
                continue;
            }
            if (++edits > 1)
            {
                return false;
            }
            (i, j) = a.Length > b.Length ? (i + 1, j) : a.Length < b.Length ? (i, j + 1) : (i + 1, j + 1);
        }
        return edits + (a.Length - i) + (b.Length - j) <= 1;
    }

    public static Result Build(Inputs inputs, DateOnly today)
    {
        var result = new Result();
        inputs = inputs with { Overrides = Confirmed.Pending(inputs.Overrides, result.Notices) };
        var editionIds = inputs.Catalog["editions"]!.AsObject().Select(e => e.Key).ToList();
        var previous = inputs.Catalog["addons"]?.AsArray().Select(a => a!.AsObject()).ToList() ?? [];
        if (inputs.Held is { Readable: false })
        {
            result.Notices.Add("The list of add-ons players have couldn't be read, so no new GitHub entry was added this run (existing entries are unchanged).");
        }

        // 1. Every add-on whose release passed for an open edition (the first of them in editions.json's order gives its folders).
        var listings = new List<Listing>();
        // The GitHub accounts known to publish add-ons: discovery's and the catalog's (for the mirror hold).
        var knownOwners = inputs.Candidates.Keys.Select(r => r.Split('/')[0])
            .Concat(previous.SelectMany(a => (a["sources"]?.AsArray() ?? []).OfType<JsonObject>()).Select(s => Str(s["repo"])?.Split('/')[0]).OfType<string>())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // When each of those accounts was created (discovery's ownerCreated), the earliest seen.
        var ownersCreated = inputs.Candidates.Values.Where(r => Str(r["ownerCreated"]) is not null)
            .GroupBy(r => Str(r["repo"])!.Split('/')[0], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(r => Str(r["ownerCreated"])!).Min(StringComparer.Ordinal)!, StringComparer.OrdinalIgnoreCase);
        // Another owner's listed entry for editions a repo doesn't ship, when one of the two is the clear original: a port and
        // its original, both listed (step 2b), so the look-alike screen leaves that entry out.
        List<JsonObject> NotPortsOf(string repo, JsonObject row, JsonObject good, string mainFolder) => previous.Where(p =>
            !(Keys(p).Repos.FirstOrDefault() is { } other && inputs.Candidates.GetValueOrDefault(other) is { } otherRow
                && PortOriginal(new Listing(repo, row, good, new JsonObject(), [mainFolder], mainFolder, null, ""),
                    new Listing(other, otherRow, EditionsOf(p), new JsonObject(), [mainFolder], mainFolder, null, "")) is not null)).ToList();
        // Repos left out below (held, or on the never-add list) that still count as copies when the rest are grouped (step 2):
        // holding or blocking one copy never makes another look like the only one.
        var rivals = new List<Listing>();
        foreach (var check in inputs.Checks.OrderBy(c => c["repo"]!.GetValue<string>(), StringComparer.OrdinalIgnoreCase))
        {
            var repo = check["repo"]!.GetValue<string>();
            if (Settings.Open.FirstOrDefault(e => check["good"]?[e] is JsonObject) is not { } mainEdition || check["good"]![mainEdition] is not JsonObject main)
            {
                continue;
            }
            void Rival(JsonObject? r)
            {
                if (Str(check["tagPrefix"]) is not null)
                {
                    return;
                }
                var fs = Strings(main["folders"]);
                var mf = Str(main["main"]) ?? fs.FirstOrDefault() ?? "";
                rivals.Add(new(repo, r ?? new JsonObject { ["repo"] = repo }, check["good"]!.AsObject(), main, fs, mf,
                    r is null ? null : CurseForgeId(r, mf, fs), Str(main["published"]) ?? ""));
            }
            // Its name points to a different repo now (scripts/check.cs, Pins): held until the maintainer confirms it.
            if (check["state"]?.GetValue<string>() == "moved")
            {
                result.Drop("its name points to a different GitHub repo now; held until the maintainer confirms it (repoId in its override)", repo);
                continue;
            }
            if (inputs.OptedOut(repo))
            {
                Rival(inputs.Candidates.GetValueOrDefault(repo));
                result.Drop("on the never-add list", repo);
                continue;
            }
            if (!inputs.Candidates.TryGetValue(repo, out var row))
            {
                result.Drop("no longer found by discovery", repo);
                continue;
            }
            // A repo that releases several add-ons is listed only by the tag prefixes its overrides name, one entry each.
            var prefix = Str(check["tagPrefix"]);
            var prefixes = inputs.Overrides.Values.Where(o => string.Equals(Str(o["repo"]), repo, StringComparison.OrdinalIgnoreCase))
                .Select(o => Str(o["tagPrefix"])).OfType<string>().ToList();
            if (prefix is null && prefixes.Count > 0)
            {
                result.Drop("a repo that releases several add-ons: listed by tag prefix only", repo);
                continue;
            }
            if (prefix is not null && !prefixes.Contains(prefix, StringComparer.Ordinal))
            {
                result.Drop("a tag prefix no override names", $"{repo} {prefix}");
                continue;
            }
            // The author's own no, in the .toc: never listed (a yes is shown in trust.marker).
            if (Str(row["toc"]?["catalog"])?.Trim().Equals("no", StringComparison.OrdinalIgnoreCase) == true)
            {
                result.Drop("the author asked not to be listed (X-Forever-Catalog: no)", repo);
                continue;
            }
            var folders = Strings(main["folders"]);
            var mainFolder = Str(main["main"]) ?? folders.FirstOrDefault() ?? "";
            if (IsCompilation(folders, mainFolder))
            {
                result.Drop("a compilation of unrelated add-ons", repo);
                continue;
            }
            // (Discovery read the repo's .toc files, which belong to all of its add-ons when it releases several.)
            if (prefix is null && SeparateAddons(row, folders, mainFolder) is { Count: > 0 } separate)
            {
                // An entry is one add-on: a release that also ships another, unrelated one is someone's collection.
                result.Drop("a collection: the release also ships separate add-ons", $"{repo} ({mainFolder} with {string.Join(", ", separate)})");
                continue;
            }
            if (folders.FirstOrDefault(f => !PlainFolder().IsMatch(f)) is { } odd)
            {
                // The schema's folder names only: no paths, no leading dot, no trailing space or dot.
                result.Drop("a folder name the catalog can't list", $"{repo} ({odd})");
                continue;
            }
            // A new GitHub repo (not listed before, no override naming it) waits for the maintainer when players have its
            // add-on from another page (a place candidate on that add-on's dossier, never its own entry), when the list of
            // what players have can't be read, or when it looks like an established entry. An existing listing never is.
            var isNew = !previous.Any(a => (a["sources"]?.AsArray() ?? []).OfType<JsonObject>()
                    .Any(s => Str(s["type"]) == "github" && string.Equals(Str(s["repo"]), repo, StringComparison.OrdinalIgnoreCase)))
                && !inputs.Overrides.Values.Any(o => string.Equals(Str(o["repo"]), repo, StringComparison.OrdinalIgnoreCase))
                // Listed from its declared pages until now: its release passed, so it moves to GitHub and keeps its ID.
                && !previous.Any(a => string.Equals(DeclaredRepo(a), repo, StringComparison.OrdinalIgnoreCase));
            // Listed from its declared pages until now: it moves to GitHub, with its ID, only once players' files from those
            // pages name the repo (shown, or the held list's confirmed). A release alone is anyone's to publish (a re-upload
            // with the author's .toc copied), so until then it stays listed from its pages (step 5b).
            if (previous.FirstOrDefault(a => string.Equals(DeclaredRepo(a), repo, StringComparison.OrdinalIgnoreCase)) is { } fromPages
                && fromPages["links"]?["repository"] is null && inputs.Held?.Confirmed?.Contains(repo) != true)
            {
                result.FromPages.Add(repo);
                result.Drop("listed from its pages until players' files from them name its repo", repo);
                continue;
            }
            // Listed from the page players have it from instead of held, once every screen below has passed.
            var pageFirst = false;
            if (isNew && inputs.Held is { } hold)
            {
                // Every hold reads the same in public, whatever the reason (only a count).
                if (!hold.Readable)
                {
                    result.Hold(repo, "the list of add-ons players have couldn't be read");
                    continue;
                }
                if (hold.Folders.Contains(mainFolder.ToLowerInvariant()))
                {
                    // Its own .toc declares the very page players have it from: listed from that page (step 5b), under its
                    // screens and the daily limit, and from GitHub only once players' files from it name the repo, but only
                    // when the screens below pass too (a look-alike or a mirror is held, whatever page it declares).
                    if (hold.Places?.GetValueOrDefault(mainFolder.ToLowerInvariant()) is { } places
                        && DeclaredPages(new JsonObject { ["toc"] = OwnToc(row, mainFolder).DeepClone() }).Any(p => places.Contains(p.Key)))
                    {
                        pageFirst = true;
                    }
                    else
                    {
                        Rival(row);
                        result.Hold(repo, $"players have its add-on ({mainFolder}) from another page");
                        continue;
                    }
                }
            }
            // A folder another entry's own app installs: listing it would give that folder two owners.
            if (isNew && OwnAppCovers(folders, previous) is ({ } covered, { } app))
            {
                Rival(row);
                result.Hold(repo, $"its folder {covered} is one the entry {app}'s own app installs");
                continue;
            }
            if (isNew && LookAlike(Text.Untag(Text.Clean(Str(OwnToc(row, mainFolder)["title"]), dropVersions: true)), mainFolder, repo,
                    NotPortsOf(repo, row, check["good"]!.AsObject(), mainFolder),
                    (main["needs"]?.AsArray() ?? []).Select(n => Str(n)).OfType<string>()) is { } like)
            {
                Rival(row);
                result.Hold(repo, $"its name or main folder is like the established entry {like}");
                continue;
            }
            // A re-upload of someone else's add-on (a mirror): the maintainer looks before it's listed.
            if (isNew && MirrorOf(repo, Str(OwnToc(row, mainFolder)["author"]), knownOwners, inputs.CuratedAuthors,
                ownersCreated, Str(row["ownerCreated"])) is { } mirror)
            {
                Rival(row);
                result.Hold(repo, mirror);
                continue;
            }
            if (pageFirst)
            {
                result.FromPages.Add(repo);
                result.Drop("listed from the page players have it from until players' files from it name its repo", repo);
                continue;
            }
            // The repo's .toc names one CurseForge project: with several add-ons, it can't be told whose.
            listings.Add(new(repo, row, check["good"]!.AsObject(), main, folders, mainFolder, prefix is null ? CurseForgeId(row, mainFolder, folders) : null,
                Str(main["published"]) ?? "", prefix) { Check = check });
        }

        // 2. One entry per add-on: repos that share a CurseForge project or a folder are copies of one add-on.
        bool NamedByOverride(Listing l) => inputs.Overrides.Values.Any(o =>
            string.Equals(Str(o["repo"]), l.Repo, StringComparison.OrdinalIgnoreCase) && Str(o["tagPrefix"]) == l.TagPrefix);
        var known = listings.ToDictionary(l => l, l => previous.Any(p => Matches(p, l, byFolder: false)) || inputs.Overrides.Values.Any(o => Matches(o, l, byFolder: false)));
        var kept = new List<Listing>();
        foreach (var group in Groups(listings).SelectMany(ByEdition))
        {
            // Repos from more than one GitHub owner with one add-on, none of them listed or named by an override: a
            // re-upload can't be told from the original by what it publishes (a newer release, more editions), so only a
            // clear original is listed and every other owner's repo is held for the maintainer, the whole group when
            // there's no clear original. The maintainer lets one in with an override naming its repo.
            // Another owner's copy left out above (held, or never added) counts too, and so does a folder held as contested
            // before (the sealed record): a copy left alone by the others' holds or blocks is held, not listed.
            var groupFolders = group.SelectMany(l => l.Folders).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var groupProjects = group.Select(l => l.CurseForge).OfType<int>().ToHashSet();
            var groupEditions = group.SelectMany(l => l.Good.Select(p => p.Key)).ToHashSet(StringComparer.Ordinal);
            // A copy whose own .toc names one of the group's owners as its author is a copy of that owner's add-on, not a rival.
            var others = rivals.Where(r => !group.Any(l => string.Equals(l.Owner, r.Owner, StringComparison.OrdinalIgnoreCase))
                && (r.Folders.Any(groupFolders.Contains) || r.CurseForge is { } cf && groupProjects.Contains(cf))
                && r.Good.Select(p => p.Key).Any(groupEditions.Contains)
                && !group.Any(l => string.Equals(Text.Clean(Str(OwnToc(r.Row, r.MainFolder)["author"]) ?? "", dropVersions: false).Trim(), l.Owner, StringComparison.OrdinalIgnoreCase))).ToList();
            var contestedBefore = inputs.Held?.Contested is { } was && group.Any(l => was.Contains(l.MainFolder.ToLowerInvariant()));
            if (!group.Any(l => known[l]) && (contestedBefore || group.Concat(others).Select(l => l.Owner).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
            {
                // A clear original still wins, contested before or not.
                var original = Original([.. group, .. others]);
                foreach (var other in group.Where(l => original is null || !string.Equals(l.Owner, original.Owner, StringComparison.OrdinalIgnoreCase)))
                {
                    result.Hold(other.Repo, original is null
                        ? "repos from several GitHub owners ship this add-on, and none is clearly the original"
                        : $"another GitHub owner's repo, {original.Repo}, is this add-on's original");
                    if (original is null)
                    {
                        result.Contested[other.Repo] = other.MainFolder.ToLowerInvariant();
                    }
                }
                if (original is null || !group.Contains(original))
                {
                    continue;
                }
                kept.Add(original);
                foreach (var copy in group.Where(l => l != original && string.Equals(l.Owner, original.Owner, StringComparison.OrdinalIgnoreCase)))
                {
                    result.Drop("a copy of another listed add-on (same CurseForge project or folder)", $"{copy.Repo} (kept {original.Repo})");
                }
                continue;
            }
            // The repo an override names comes first: the maintainer's choice of source beats one listed before.
            var ranked = group.OrderByDescending(l => NamedByOverride(l)).ThenByDescending(l => known[l]).ThenByDescending(l => l.Good.Count)
                .ThenByDescending(l => l.Published, StringComparer.Ordinal).ThenBy(l => l.Repo, StringComparer.OrdinalIgnoreCase).ToList();
            kept.Add(ranked[0]);
            foreach (var copy in ranked.Skip(1))
            {
                result.Drop("a copy of another listed add-on (same CurseForge project or folder)", $"{copy.Repo} (kept {ranked[0].Repo})");
            }
        }
        kept.Sort((a, b) => string.Compare(a.Repo, b.Repo, StringComparison.OrdinalIgnoreCase));

        // 2b. Ports: two kept repos with one add-on (a folder or CurseForge project) for editions that don't overlap. When one
        // is the clear original (Original), both are listed and the other is its port (portOf, step 4). Otherwise only one
        // is kept: the one listed before, else the newer release; another owner's is held for the maintainer.
        var portOf = new Dictionary<Listing, Listing>();
        foreach (var a in kept.ToList())
        {
            foreach (var b in kept.ToList())
            {
                if (string.CompareOrdinal(a.Repo, b.Repo) >= 0 || !kept.Contains(a) || !kept.Contains(b) || !SharesAddon(a, b))
                {
                    continue;
                }
                if (PortOriginal(a, b) is { } original && !portOf.ContainsKey(original))
                {
                    var port = original == a ? b : a;
                    if (!portOf.ContainsKey(port) && !portOf.ContainsValue(port))
                    {
                        portOf[port] = original;
                        continue;
                    }
                }
                var keep = known[a] != known[b] ? (known[a] ? a : b) : string.CompareOrdinal(a.Published, b.Published) >= 0 ? a : b;
                var other = keep == a ? b : a;
                kept.Remove(other);
                portOf.Remove(other);
                if (string.Equals(a.Owner, b.Owner, StringComparison.OrdinalIgnoreCase))
                {
                    result.Drop("a copy of another listed add-on (same CurseForge project or folder)", $"{other.Repo} (kept {keep.Repo})");
                }
                else
                {
                    result.Hold(other.Repo, $"another GitHub owner's repo, {keep.Repo}, ships this add-on for other editions, and neither is clearly the original");
                }
            }
        }

        // 3. IDs: an override's, else the one the previous catalog gave it (matched by repo, CurseForge project or main
        // folder, so a renamed repo keeps it), else a new one from the main folder.
        var used = new HashSet<string>(StringComparer.Ordinal);
        var ids = new Dictionary<Listing, string>();
        var overrideFor = new Dictionary<Listing, string>();
        foreach (var l in kept.ToList())
        {
            // An override naming a repo corrects that repo only. One without (an add-on written by hand because it isn't
            // released on GitHub) never takes a GitHub listing: a repo that shares its folder or CurseForge project is
            // someone else's re-upload, and its files must never reach the catalog or versions.json.
            var o = inputs.Overrides.FirstOrDefault(o => o.Value["repo"] is not null
                ? string.Equals(Str(o.Value["repo"]), l.Repo, StringComparison.OrdinalIgnoreCase) && Str(o.Value["tagPrefix"]) == l.TagPrefix
                : Matches(o.Value, l, byFolder: true)).Key;
            if (o is not null && inputs.Overrides[o]["repo"] is null)
            {
                // Still never listed from here, but one tied to the entry may be its author's own new source: reported
                // apart, with what ties it, for the agent to switch the entry or ask (CLAUDE.md, scripts/README.md).
                if (OfficialSignals(inputs.Overrides[o], l, inputs.CuratedAuthors) is { Count: > 0 } signals)
                {
                    var both = signals.Any(s => s.CatalogSide) && signals.Any(s => !s.CatalogSide);
                    result.Drop(OfficialSourceReason, $"{l.Repo} ({o}: {string.Join("; ", signals.Select(s => s.Text))}; "
                        + $"{(both ? "tied both ways" : signals.All(s => s.CatalogSide) ? "the catalog's side only" : "the repo's claim only")})");
                }
                else
                {
                    result.Drop("a re-upload of an add-on listed from its own site (same folder or CurseForge project as a hand-written entry)", $"{l.Repo} ({o})");
                }
                kept.Remove(l);
                continue;
            }
            if (o is not null && !overrideFor.ContainsValue(o))
            {
                overrideFor[l] = o;
                ids[l] = o;
                used.Add(o);
            }
        }
        foreach (var l in kept.Where(l => !ids.ContainsKey(l)).ToList())
        {
            // Its own repo first; by CurseForge project or folder only an entry for the editions it ships (not its port's or original's).
            var p = (previous.FirstOrDefault(p => Keys(p).Repos.Contains(l.Repo, StringComparer.OrdinalIgnoreCase))
                ?? previous.FirstOrDefault(p => Matches(p, l, byFolder: true) && (EditionsOf(p).Count == 0 || EditionsOf(p).Any(e => l.Good.ContainsKey(e.Key))))) is { } match
                ? Str(match["id"]) : null;
            // A listed entry follows its repository too: a repo now at its name with another permanent ID (the old one
            // renamed and its name taken) is held for the maintainer.
            if (p is not null && !Ids.SameRepository(inputs.Ids, p, l))
            {
                result.Hold(l.Repo, $"its name is the repository of {p}, but it's another repository");
                kept.Remove(l);
                continue;
            }
            if (p is not null && used.Add(p))
            {
                ids[l] = p;
            }
        }
        var reserved = previous.Select(p => Str(p["id"])!).Concat(inputs.Overrides.Keys).ToHashSet(StringComparer.Ordinal);
        // An ID renamed away (renames.json) is never handed out again, so catalog.json's renamed map always means one thing.
        var renamedAway = inputs.RenamedFrom ?? new HashSet<string>();
        // An add-on that comes back gets the ID it had (ids.json); any other ID used before is never handed out again. IDs
        // follow the repository's permanent ID: a repo whose name was another repository's (or whose ID can't be told) is
        // held for the maintainer, and an override's id settles it.
        foreach (var l in kept.Where(l => !ids.ContainsKey(l)).ToList())
        {
            if (Ids.Before(inputs.Ids, l) is not { } back || reserved.Contains(back.Id) || renamedAway.Contains(back.Id))
            {
                continue;
            }
            if (!back.Same)
            {
                result.Hold(l.Repo, $"its name was the repository of {back.Id} before, and it can't be shown to be the same repository");
                kept.Remove(l);
            }
            else if (used.Add(back.Id))
            {
                ids[l] = back.Id;
            }
        }
        reserved.UnionWith(Ids.AddonIds(inputs.Ids));
        reserved.UnionWith(renamedAway);
        // An original picks its new ID before its ports.
        foreach (var l in kept.Where(l => !ids.ContainsKey(l)).OrderBy(l => portOf.ContainsKey(l)))
        {
            var stem = Text.Slug(l.MainFolder) is { Length: > 0 } s ? s : Text.Slug(l.Repo[(l.Repo.IndexOf('/') + 1)..]);
            var id = stem;
            if (id.Length == 0 || used.Contains(id) || reserved.Contains(id))
            {
                id = Text.Slug($"{stem}-{l.Owner}");
            }
            for (var n = 2; used.Contains(id) || reserved.Contains(id); n++)
            {
                id = $"{Text.Slug($"{stem}-{l.Owner}")}-{n}";
            }
            used.Add(id);
            ids[l] = id;
        }

        // 4. The entries. A name-only author's ID (a bot's file with the .toc's Author, no record) is never a GitHub account's:
        // an account whose ID it would be gets a numbered one, so a name alone never joins them.
        // A gone author ID with no GitHub account recorded is never given out again: a login alone doesn't say it's the same account.
        var authors = new Authors(inputs.Overrides.Values.Where(o => NameOnly(o, inputs.CuratedAuthors) is not null)
            .Select(o => Str(o["author"])!).ToHashSet(StringComparer.Ordinal),
            Authors.Bound(inputs.Ids?["authors"] as JsonObject, inputs.Catalog["authors"] as JsonObject, inputs.CuratedAuthors))
        {
            Retired = Ids.UnboundAuthors(inputs.Ids, inputs.Catalog["authors"] as JsonObject, inputs.CuratedAuthors).ToHashSet(StringComparer.Ordinal),
        };
        var deps = new Dictionary<JsonObject, (List<string> Required, List<string> Optional)>();
        var reposOf = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
        Dictionary<string, HashSet<string>>? readmeIndex = null;
        // Parts of another entry (an override's "partOf"): checked like any release, but their folders join that entry.
        var parts = new List<(string Id, string Into, List<string> Folders)>();
        foreach (var l in kept)
        {
            if (overrideFor.TryGetValue(l, out var partOverride) && Str(inputs.Overrides[partOverride]["partOf"]) is { } into)
            {
                parts.Add((ids[l], into, l.Folders));
                continue;
            }
            // Author records follow the GitHub account, not its name: a login whose author was made from another account
            // never gets that author, its profile or its support links. The maintainer checks who it is (an override's
            // author settles it).
            if (authors.Claimed(l.Owner, OwnerId(l.Row)) && !(overrideFor.TryGetValue(l, out var authorOverride) && inputs.Overrides[authorOverride]["author"] is not null))
            {
                result.Hold(l.Repo, $"its owner's login, {l.Owner}, names an author made from another GitHub account");
                continue;
            }
            var entry = Entry(l, ids[l], previous, editionIds, today, authors);
            if (portOf.TryGetValue(l, out var originalOf) && ids.TryGetValue(originalOf, out var originalId))
            {
                entry["portOf"] = originalId;
            }
            result.Good[ids[l]] = (l.Repo, l.Good);
            if (RepoId(l.Row) is { } repoId)
            {
                result.RepoIds[ids[l]] = repoId;
            }
            if (overrideFor.TryGetValue(l, out var o))
            {
                var over = inputs.Overrides[o];
                // Joined only on proof: the repo's own .toc declares the entry's CurseForge or Wago project, so its author
                // is the GitHub account's, never the name players' .toc files gave.
                if (NameOnly(over, inputs.CuratedAuthors) is { } plain && DeclaresProject(l, over))
                {
                    over = over.DeepClone().AsObject();
                    over.Remove("author");
                    over.Remove("authorName");
                    result.Notices.Add($"{ids[l]}: its author \"{plain}\" is joined to the GitHub account's ({Str(entry["author"])}): the repo's .toc declares its project");
                }
                Apply(entry, over);
            }
            if (entry["otherNames"] is null && OtherName(l.Repo, l.TagPrefix, Str(entry["name"])) is { } other)
            {
                entry["otherNames"] = Array([other]);
            }
            if (entry["summary"] is null)
            {
                result.Drop("no summary (no .toc Notes, repository description or README, and no override)", l.Repo);
                continue;
            }
            var own = MainToc(l);
            deps[entry] = (Strings(own["dependencies"]), Strings(own["optionalDependencies"]));
            result.Addons.Add(entry);
            var authorId = entry["author"]!.GetValue<string>();
            (reposOf.TryGetValue(authorId, out var rows) ? rows : reposOf[authorId] = []).Add(l.Row);
            if (entry["icon"] is null && Icons.Sources(l, own) is { Count: > 0 } sources)
            {
                result.IconJobs.Add((entry, sources));
            }
        }

        // Only into a link-only entry: the app installs neither, so it only needs to know whose folders they are.
        foreach (var (id, into, folders) in parts)
        {
            var whole = result.Addons.FirstOrDefault(a => Str(a["id"]) == into);
            if (whole is null)
            {
                result.Drop("part of an add-on that isn't listed", $"{id} (part of {into})");
            }
            else if (whole["linkOnly"] is null)
            {
                result.Drop("part of an add-on that isn't link only", $"{id} (part of {into})");
            }
            else
            {
                whole["folders"] = Array(Strings(whole["folders"]).Concat(folders).Distinct(StringComparer.OrdinalIgnoreCase));
            }
        }

        // A port whose original wasn't listed after all (held in step 4) is listed alone, with no portOf.
        var listedIds = result.Addons.Select(a => Str(a["id"])).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var a in result.Addons.Where(a => Str(a["portOf"]) is { } o && !listedIds.Contains(o)))
        {
            a.Remove("portOf");
        }

        // 5. Overrides with no listed add-on: complete entries for add-ons that aren't released on GitHub. An override
        // tied to a GitHub repo ("repo") is never listed by itself: that repo's release has to pass the check. One the
        // reports linked to a repo keeps its hand-written editions, and falls back to them while the release doesn't pass.
        // (An entry listed from its declared pages keeps what the reports add in listed/: step 5b lays it over the entry.)
        var declaredBefore = previous.Where(p => Str(p["from"]?["entry"]) == "declared").Select(p => Str(p["id"])!).ToHashSet(StringComparer.Ordinal);
        foreach (var (id, o) in inputs.Overrides.Where(o => !overrideFor.ContainsValue(o.Key)
            && !(declaredBefore.Contains(o.Key) && o.Value["repo"] is null && o.Value["summary"] is null)))
        {
            if (o["repo"] is not null && o["editions"] is null)
            {
                result.Drop("override for a repo whose release isn't listable", $"{id} ({Str(o["repo"])})");
                continue;
            }
            // A whole entry needs a summary: one proposed from players' suggestions without one waits for the maintainer's.
            if (o["repo"] is null && o["summary"] is null)
            {
                result.Drop("override without a summary", id);
                continue;
            }
            var entry = new JsonObject { ["id"] = id };
            Apply(entry, o);
            // Tied to a repo with nothing to download there: the version its author tagged, when the tag clearly is it.
            if (Str(o["repo"]) is { } taggedRepo && Tagged.From(inputs.Candidates.GetValueOrDefault(taggedRepo), o["repoId"]) is { } tagged)
            {
                entry["tagged"] = tagged;
            }
            if (o["editions"] is JsonObject hand)
            {
                var (editions, unknown) = HandEditions(hand, inputs.Catalog["editions"] as JsonObject ?? []);
                foreach (var e in unknown)
                {
                    result.Drop("override edition the catalog doesn't cover", $"{id} ({e})");
                }
                if (editions.Count > 0)
                {
                    entry["editions"] = editions;
                }
            }
            entry["from"] = new JsonObject { ["entry"] = "override" };
            result.Addons.Add(entry);
        }

        // 5b. Add-ons on GitHub with nothing to download there, from the CurseForge and Wago pages their .toc declares.
        foreach (var (entry, toc, row) in Declared(result, inputs, previous, today, authors))
        {
            deps[entry] = (Strings(toc["dependencies"]), Strings(toc["optionalDependencies"]));
            var authorId = entry["author"]!.GetValue<string>();
            (reposOf.TryGetValue(authorId, out var authorRows) ? authorRows : reposOf[authorId] = []).Add(row);
        }

        // 6. Dependencies, as catalog IDs: the .toc's required and optional add-ons that other entries ship.
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in result.Addons.OrderBy(a => a["portOf"] is not null))
        {
            foreach (var f in Strings(a["folders"]))
            {
                owners.TryAdd(f, a["id"]!.GetValue<string>());
            }
        }
        var unresolved = 0;
        foreach (var (entry, (required, optional)) in deps)
        {
            var id = entry["id"]!.GetValue<string>();
            var own = Strings(entry["folders"]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var wanted = required.Where(f => !own.Contains(f) && !f.StartsWith("Blizzard_", StringComparison.OrdinalIgnoreCase)).ToList();
            unresolved += wanted.Count(f => !owners.ContainsKey(f));
            List<string> Resolve(IEnumerable<string> folders) => folders.Where(f => !own.Contains(f) && owners.ContainsKey(f))
                .Select(f => owners[f]).Where(o => o != id).Distinct().Order(StringComparer.Ordinal).ToList();
            if (entry["requires"] is null && Resolve(wanted) is { Count: > 0 } r)
            {
                entry["requires"] = Array(r);
            }
            // Required add-ons no entry ships, by folder, so apps can say what's missing (DBM-Core for the DBM packs).
            if (entry["requiresFolders"] is null && wanted.Where(f => !owners.ContainsKey(f) && PlainFolder().IsMatch(f))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } outside)
            {
                entry["requiresFolders"] = Array(outside);
            }
            if (entry["optional"] is null && Resolve(optional).Except(Strings(entry["requires"])).ToList() is { Count: > 0 } opt)
            {
                entry["optional"] = Array(opt);
            }
        }
        if (unresolved > 0)
        {
            result.Notices.Add($"Required add-ons that aren't in the catalog, in \"requiresFolders\": {unresolved}");
        }

        // An override can name an add-on that isn't listed this run: that reference is left out, and reported.
        var listed = result.Addons.Select(a => a["id"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        foreach (var entry in result.Addons)
        {
            foreach (var key in new[] { "requires", "optional", "conflicts" })
            {
                var named = Strings(entry[key]);
                if (named.Count == 0 || named.All(listed.Contains))
                {
                    continue;
                }
                foreach (var gone in named.Where(n => !listed.Contains(n)))
                {
                    result.Notices.Add($"{entry["id"]}: \"{key}\" names {gone}, which isn't listed; left out");
                }
                var remaining = named.Where(listed.Contains).ToList();
                if (remaining.Count > 0)
                {
                    entry[key] = Array(remaining);
                }
                else
                {
                    entry.Remove(key);
                }
            }
        }

        // 7. Authors: a curated record where there is one, else one made from the GitHub account.
        foreach (var a in result.Addons)
        {
            var author = a["author"]!.GetValue<string>();
            if (result.Authors.ContainsKey(author))
            {
                continue;
            }
            if (inputs.CuratedAuthors[author] is JsonObject curated)
            {
                result.Authors[author] = curated.DeepClone();
                // The GitHub account the author follows, kept with the record written by hand.
                if (curated["githubId"] is null && authors.AccountOf(author) is { } account)
                {
                    result.Authors[author]!["githubId"] = account;
                }
            }
            else if (!authors.Owns(author) && result.Addons.Where(e => Str(e["author"]) == author)
                .Select(e => NameOnly(inputs.Overrides.GetValueOrDefault(Str(e["id"])!), inputs.CuratedAuthors)).FirstOrDefault(n => n is not null) is { } plainName)
            {
                // A name-only author: the name players' .toc files gave, cleaned as any .toc Author (no email), with no
                // profile or support links. Nothing usable left, and it's shown by its ID.
                var shown = Text.Author(plainName);
                result.Authors[author] = new JsonObject { ["name"] = shown.Length is > 0 and <= 200 ? shown : author };
            }
            else if (authors.Record(author) is { } record)
            {
                var (links, refused) = Support.ForAuthor(reposOf.GetValueOrDefault(author) ?? []);
                readmeIndex ??= Support.ReadmeIndex(reposOf, inputs.Readmes);
                var (fromReadme, waiting) = Support.FromReadmes(author, reposOf.GetValueOrDefault(author) ?? [], inputs.Readmes, readmeIndex, inputs.SupportDecisions);
                var have = links.Select(Support.Key).ToHashSet(StringComparer.Ordinal);
                links = links.Concat(fromReadme.Where(l => have.Add(Support.Key(l)))).ToList();
                result.SupportWaiting.AddRange(waiting.Where(w => !have.Contains(Support.Key(w.Url))).Select(w => $"{author}: {w.Url} ({w.Reason})"));
                if (links.Count > 0)
                {
                    record["sponsor"] = Array(links);
                }
                result.Notices.AddRange(refused.Select(r => $"{author}: support link refused, {r}"));
                result.Authors[author] = record;
            }
        }
        // An author whose every entry is listed from declared pages with the author unconfirmed: the name only, with no
        // profile or support links, so declaring someone else's page gains no link to the account.
        foreach (var (author, node) in result.Authors.ToList())
        {
            var theirs = result.Addons.Where(e => Str(e["author"]) == author).ToList();
            if (inputs.CuratedAuthors[author] is null && node is JsonObject record && theirs.Count > 0
                && theirs.All(e => e["authorUnconfirmed"] is JsonValue u && u.TryGetValue<bool>(out var unconfirmed) && unconfirmed))
            {
                var nameOnly = new JsonObject { ["name"] = record["name"]?.DeepClone() };
                if (record["githubId"] is { } account)
                {
                    nameOnly["githubId"] = account.DeepClone();
                }
                result.Authors[author] = nameOnly;
            }
        }
        result.Notices.AddRange(Support.Changes(inputs.Catalog["authors"] as JsonObject, result.Authors));
        result.Notices.AddRange(SiteLinks.Settle(result.Addons, inputs.Overrides, inputs.Catalog));
        result.Notices.AddRange(Listed.Places(result.Addons));
        result.Notices.AddRange(Confirmed.NamedByPlayers(result.Addons, inputs.Confirmed));
        result.Notices.AddRange(Confirmed.Apply(result.Addons, inputs.Confirmed));
        result.Notices.AddRange(InferredTags.Apply(result.Addons, inputs.InferredTags));
        result.TagList = Tags.ListJson();
        result.Notices.AddRange(Trust.Settle(result.Addons));
        // An entry the maintainer marked contested in its override (players' copies come from another page): careful. The
        // mark itself is the maintainer's note to the reports workflow, never published.
        foreach (var entry in result.Addons)
        {
            entry.Remove("contested");
        }
        foreach (var entry in result.Addons.Where(a => inputs.Overrides.GetValueOrDefault(Str(a["id"]) ?? "")?["contested"] is JsonValue v && v.TryGetValue<bool>(out var marked) && marked))
        {
            if (entry["trust"] is JsonObject trust)
            {
                trust["careful"] = true;
            }
            result.Notices.Add($"{Str(entry["id"])}: contested in its override (players' copies come from another page), shown as careful.");
            result.Notices.AddRange(HoldContested(entry, result, inputs.Versions));
        }
        result.Addons.Sort((a, b) => string.CompareOrdinal(a["id"]!.GetValue<string>(), b["id"]!.GetValue<string>()));
        Finding.Apply(result, inputs.Similar, inputs.Rankings ?? Ranking.Compute(result.Addons, inputs.Candidates, inputs.Checks), inputs.Catalog["editions"] as JsonObject);
        return result;
    }

    /// <summary>
    /// A contested entry stays at the release it was last published at, per edition (versions.json), while the mark stays:
    /// its repo's newer release waits until the maintainer removes the mark. Its editions are listed as that release's. One
    /// never published has nothing to hold and follows its repo's release, with a notice.
    /// </summary>
    public static List<string> HoldContested(JsonObject entry, Result result, JsonObject? versions)
    {
        var id = Str(entry["id"])!;
        if (!result.Good.TryGetValue(id, out var current))
        {
            return [];
        }
        if (versions?["addons"]?[id] is not JsonObject last || !last.Any(p => p.Value is JsonObject))
        {
            return [$"{id}: contested, but it has no published version to hold, so it follows its repo's release."];
        }
        var held = new JsonObject();
        var editions = new JsonObject();
        foreach (var (edition, node) in last)
        {
            if (node is not JsonObject row)
            {
                continue;
            }
            held[edition] = row.DeepClone();
            var listed = new JsonObject { ["interface"] = Str(row["interface"]), ["upToDate"] = row["upToDate"]?.GetValue<bool>() ?? false };
            if (row["folders"] is JsonArray folders)
            {
                listed["folders"] = folders.DeepClone();
            }
            if (Released(Str(row["published"])) is { } released)
            {
                listed["released"] = released;
            }
            editions[edition] = listed;
        }
        result.HeldVersions[id] = held;
        entry["editions"] = editions;
        var waiting = current.Good.Where(g => Str(g.Value?["release"]) is { } r && Str(last[g.Key]?["release"]) != r)
            .Select(g => $"{Str(g.Value!["release"])} ({g.Key})").ToList();
        return [waiting.Count == 0
            ? $"{id}: contested, held at its last published version."
            : $"{id}: contested, held at its last published version; the repo's {string.Join(", ", waiting)} waits until the mark is removed."];
    }

    /// <summary>Authors made from GitHub accounts: an ID per account, named as the first add-on's .toc names them (one name only).</summary>
    /// <summary>
    /// The name of an entry's name-only author: the bot's file gave the .toc's Author (authorName) for an author ID with no
    /// record written by hand. Null otherwise, an override naming a recorded author included.
    /// </summary>
    public static string? NameOnly(JsonObject? o, JsonObject curatedAuthors) =>
        Str(o?["authorName"]) is { } name && Str(o?["author"]) is { } id && curatedAuthors[id] is null ? name : null;

    /// <summary>The repo's own .toc declares one of the entry's CurseForge or Wago projects (the IDs, compared exactly).</summary>
    public static bool DeclaresProject(Listing l, JsonObject o)
    {
        var sources = o["sources"]?.AsArray().OfType<JsonObject>().ToList() ?? [];
        return (l.CurseForge is { } cf && sources.Any(s => Str(s["type"]) == "curseforge" && s["projectId"] is JsonValue p && p.TryGetValue<int>(out var id) && id == cf))
            || (Str(MainToc(l)["wago"])?.Trim() is { Length: > 0 } wago && sources.Any(s => Str(s["type"]) == "wago" && string.Equals(Str(s["id"]), wago, StringComparison.Ordinal)));
    }

    /// <summary>The permanent ID of a repo's owner's GitHub account, as discovery read it, or null.</summary>
    public static long? OwnerId(JsonObject row) => row["ownerId"] is JsonValue v && v.TryGetValue<long>(out var id) && id > 0 ? id : null;

    /// <summary>The repository's own permanent ID in a discovery row, or null.</summary>
    public static long? RepoId(JsonObject row) => row["repoId"] is JsonValue v && v.TryGetValue<long>(out var id) && id > 0 ? id : null;

    /// <summary>
    /// The authors made from GitHub accounts. Each follows its account's permanent ID (githubId), which the catalog keeps
    /// with the record: a renamed account keeps its author ID, and a login whose author was made from another account
    /// never gets that ID (Claimed). Authors published before without an ID take their account's now, their IDs unchanged.
    /// </summary>
    public sealed class Authors(IReadOnlySet<string>? reserved = null, JsonObject? before = null)
    {
        readonly Dictionary<string, (string Owner, string Name, long? Account)> byId = new(StringComparer.Ordinal);

        /// <summary>Gone author IDs with no account recorded (ids.json): never given out again, to any login.</summary>
        public IReadOnlySet<string> Retired { get; init; } = new HashSet<string>(StringComparer.Ordinal);

        // The account each author was made from, as the catalog last published it, and the other way round.
        readonly Dictionary<string, long> accountOf = (before ?? []).Select(a => (a.Key, Id: a.Value?["githubId"] is JsonValue v && v.TryGetValue<long>(out var id) && id > 0 ? id : (long?)null))
            .Where(a => a.Id is not null).ToDictionary(a => a.Key, a => a.Id!.Value, StringComparer.Ordinal);
        Dictionary<long, string> IdOfAccount => accountOf.GroupBy(a => a.Value).ToDictionary(g => g.Key, g => g.Select(a => a.Key).Min(StringComparer.Ordinal)!);

        /// <summary>Whether a GitHub account has this ID this run.</summary>
        public bool Owns(string id) => byId.ContainsKey(id);

        /// <summary>
        /// The accounts authors follow: the catalog's last published, with a hand-written record's own githubId, which
        /// wins and holds even while the author has no entry listed.
        /// </summary>
        public static JsonObject Bound(JsonObject? kept, JsonObject? published, JsonObject? curated)
        {
            var bound = new JsonObject();
            foreach (var (id, record) in (kept ?? []).Concat(published ?? []).Concat(curated ?? []))
            {
                if (record?["githubId"] is JsonValue v && v.TryGetValue<long>(out var account) && account > 0)
                {
                    bound[id] = new JsonObject { ["githubId"] = account };
                }
            }
            return bound;
        }

        /// <summary>The account an author follows: this run's, else the one the catalog last published.</summary>
        public long? AccountOf(string id) => byId.TryGetValue(id, out var a) && a.Account is { } now ? now : accountOf.TryGetValue(id, out var was) ? was : null;

        /// <summary>
        /// Whether the author ID a login gives is another account's: an author already made from a different account (or
        /// one that can't be told, with no account ID). An account the catalog already knows is never claimed: it keeps its own.
        /// </summary>
        public bool Claimed(string owner, long? account)
        {
            if (account is { } known && IdOfAccount.ContainsKey(known))
            {
                return false;
            }
            var id = Text.Slug(owner) is { Length: > 0 } a ? a : "author";
            return AccountOf(id) is { } bound && bound != account;
        }

        /// <summary>
        /// The author ID for a listing's owner: its account's, else the entry's author before (once, while that author has
        /// no account yet: a login renamed before the account was recorded keeps its author), else one made from the login.
        /// </summary>
        public string IdFor(string owner, long? account, string? tocAuthor, string? before = null)
        {
            // An account the catalog knows keeps its author ID, whatever its login is now.
            if (account is { } known && IdOfAccount.TryGetValue(known, out var kept) && !(reserved?.Contains(kept) ?? false))
            {
                Add(kept, owner, account, tocAuthor);
                return kept;
            }
            if (account is not null && before is { Length: > 0 } was && !accountOf.ContainsKey(was) && !Taken(was, owner, account))
            {
                Add(was, owner, account, tocAuthor);
                return was;
            }
            var id = Text.Slug(owner) is { Length: > 0 } a ? a : "author";
            for (var n = 2; Taken(id, owner, account); n++)
            {
                id = $"{Text.Slug(owner)}-{n}";
            }
            Add(id, owner, account, tocAuthor);
            return id;
        }

        // Another login's this run, a name-only author's, or made from another account before.
        bool Taken(string id, string owner, long? account) =>
            (byId.TryGetValue(id, out var other) && (!other.Owner.Equals(owner, StringComparison.OrdinalIgnoreCase) || (other.Account is { } o && account is { } c && o != c)))
            || (reserved?.Contains(id) ?? false)
            || Retired.Contains(id)
            || (accountOf.TryGetValue(id, out var bound) && bound != account);

        void Add(string id, string owner, long? account, string? tocAuthor)
        {
            if (!byId.ContainsKey(id))
            {
                var name = Text.Author(tocAuthor);
                byId[id] = (owner, name.Length is > 0 and <= 60 && !NotOneName(name) ? name : owner, account);
            }
        }

        public JsonObject? Record(string id)
        {
            if (!byId.TryGetValue(id, out var a))
            {
                return null;
            }
            var record = new JsonObject { ["name"] = a.Name, ["profiles"] = Array([$"https://github.com/{a.Owner}"]) };
            if (a.Account is { } account)
            {
                record["githubId"] = account;
            }
            return record;
        }
    }

    /// <summary>
    /// Discovery's main .toc, when it belongs to the main folder the release check found. Otherwise it's a bundled
    /// library's or helper's (Stubby in Auctioneer), and its Title, Notes, icon and dependencies would describe the
    /// wrong add-on: none are used, and the entry falls back to the folder name and the repository.
    /// </summary>
    /// <summary>
    /// The main folder's .toc fields: as the release check read them in the release itself when it recorded them (the
    /// source of truth, and the only one when the packager writes the .toc), over discovery's from the repo.
    /// </summary>
    static JsonObject MainToc(Listing l) => MainToc(l.Row, l.Main, l.MainFolder);

    public static JsonObject MainToc(JsonObject row, JsonObject good, string mainFolder)
    {
        var toc = OwnToc(row, mainFolder).DeepClone().AsObject();
        if (good["toc"] is JsonObject released)
        {
            foreach (var (key, value) in released)
            {
                toc[key] = value?.DeepClone();
            }
        }
        return toc;
    }

    public static JsonObject OwnToc(JsonObject row, string mainFolder)
    {
        // Discovery's pick first; then any .toc it read that belongs to the main folder (ForeverScout: discovery picked
        // its guide's .toc, the shallowest).
        var toc = row["toc"] as JsonObject;
        if (toc is not null && Belongs(Str(toc["path"]) ?? "", mainFolder, rootCounts: false))
        {
            return toc;
        }
        if (TocFor(row, mainFolder) is { } named)
        {
            return named;
        }
        // A .toc at the repo's root, with no other named after the folder, is the add-on's own.
        return toc is not null && Belongs(Str(toc["path"]) ?? "", mainFolder, rootCounts: true) ? toc : new JsonObject();
    }

    /// <summary>The .toc discovery read for a folder of the release, with its fields, or null.</summary>
    public static JsonObject? TocFor(JsonObject row, string folder) =>
        (row["tocs"]?.AsArray() ?? []).OfType<JsonObject>()
            .Where(t => t.ContainsKey("title") && Belongs(Str(t["path"]) ?? "", folder, rootCounts: false))
            .OrderBy(t => (Str(t["path"]) ?? "").Count(c => c == '/')).ThenBy(t => (Str(t["path"]) ?? "").Length).FirstOrDefault();

    /// <summary>
    /// Whether a .toc in the repo belongs to a folder of the release. The repo's layout isn't the zip's (src/Thing.toc,
    /// addon/Thing/Thing.toc), so match the .toc's folder or its own name, with or without an edition suffix
    /// (Thing_Forever.toc). A .toc at the root counts for the main folder when discovery picked it.
    /// </summary>
    static bool Belongs(string path, string folder, bool rootCounts)
    {
        var parts = path.Split('/');
        var stem = Path.GetFileNameWithoutExtension(parts[^1]);
        return (rootCounts && parts.Length == 1)
            || (parts.Length > 1 && parts[^2].Equals(folder, StringComparison.OrdinalIgnoreCase))
            || stem.Equals(folder, StringComparison.OrdinalIgnoreCase)
            || (stem.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && stem.Length > folder.Length && stem[folder.Length] is '_' or '-');
    }

    static readonly System.Text.RegularExpressions.Regex LibraryFolder = new(@"^(Lib|Ace|CallbackHandler|Taintless)|[-_ ]\d+\.\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Folders of a release that are separate add-ons: their own .toc with a Title, a name not built on the main
    /// folder's, not a library or a load-first helper, and no dependency either way with another folder of the release.
    /// (Dominos with Masque_Dominos, RatingBuster with StatLogic, a suite's modules: each depends on another, so they're
    /// one add-on. PartyDiamond with SoftTarget: two add-ons in one zip.) A folder discovery has no .toc for is assumed
    /// to belong.
    /// </summary>
    public static List<string> SeparateAddons(JsonObject row, IReadOnlyList<string> folders, string main)
    {
        var stem = main.TrimStart('!');
        stem = stem.Length >= 3 ? stem[..3] : stem;
        var deps = folders.ToDictionary(f => f, f => TocFor(row, f) is { } t
            ? Strings(t["dependencies"]).Concat(Strings(t["optionalDependencies"])).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        // A Title or Notes that names another folder ties them too (HUI "(ex-ActionBarsEnhanced)" with its
        // ActionBarsEnhanced profile-migration folder).
        var words = folders.ToDictionary(f => f, f => TocFor(row, f) is { } t ? $"{Str(t["title"])} {Str(t["notes"])}" : "", StringComparer.OrdinalIgnoreCase);
        bool Names(string text, string folder) => folder.TrimStart('!').Length >= 4 && text.Contains(folder.TrimStart('!'), StringComparison.OrdinalIgnoreCase);
        return folders.Where(f => !f.Equals(main, StringComparison.OrdinalIgnoreCase) && !f.StartsWith('!')
                && !f.TrimStart('!').StartsWith(stem, StringComparison.OrdinalIgnoreCase) && !LibraryFolder.IsMatch(f)
                && Str(TocFor(row, f)?["title"]) is not null
                && !deps[f].Overlaps(folders.Where(o => !o.Equals(f, StringComparison.OrdinalIgnoreCase)))
                && !folders.Any(o => !o.Equals(f, StringComparison.OrdinalIgnoreCase) && (deps[o].Contains(f) || Names(words[o], f) || Names(words[f], o))))
            .ToList();
    }

    /// <summary>
    /// The repository's name as words, for search (Max-Camera-Distance or MaxCameraDistance gives Max Camera Distance),
    /// unless it's the add-on's name again once case and symbols are ignored. None for a repo that releases several add-ons.
    /// </summary>
    public static string? OtherName(string repo, string? tagPrefix, string? name)
    {
        if (tagPrefix is not null)
        {
            return null;
        }
        // WoW stays one word, not "Wo W".
        var words = repo[(repo.IndexOf('/') + 1)..].Replace('-', ' ').Replace('_', ' ').Replace("WoW", " wow ", StringComparison.Ordinal);
        words = Regex.Replace(words, "(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");
        var tokens = words.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        // "wow-addon-tradewinds" and "olympus-addon" say nothing the name doesn't.
        string[] filler = ["wow", "addon", "addons", "wowaddon"];
        while (tokens.Count > 0 && filler.Contains(tokens[0], StringComparer.OrdinalIgnoreCase)) tokens.RemoveAt(0);
        while (tokens.Count > 0 && filler.Contains(tokens[^1], StringComparer.OrdinalIgnoreCase)) tokens.RemoveAt(tokens.Count - 1);
        words = string.Join(' ', tokens);
        static string Fold(string? s) => new((s ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        // Nothing new for search when the name already holds it.
        return words.Length is 0 or > 100 || Fold(name).Contains(Fold(words), StringComparison.Ordinal) ? null : words;
    }

    /// <summary>
    /// The folders an edition installs when the check left some of the release's out (folders made only for other
    /// editions), else null: then it's all of the entry's folders.
    /// </summary>
    public static List<string>? EditionFolders(JsonNode good)
    {
        var leftOut = Strings(good["leftOut"]);
        return leftOut.Count == 0 ? null : [.. Strings(good["folders"]).Where(f => !leftOut.Contains(f, StringComparer.OrdinalIgnoreCase))];
    }

    /// <summary>WoW's locales, in the order entries list them.</summary>
    public static readonly string[] Locales = ["enUS", "deDE", "esES", "esMX", "frFR", "itIT", "koKR", "ptBR", "ruRU", "zhCN", "zhTW"];

    /// <summary>
    /// The languages an add-on's text supports: the translation files its release ships and its .toc's translated Notes,
    /// plus English when it has translations and its own name and summary are in Latin script (the base text the
    /// translations are made from). With neither, the script of its name and summary when that isn't Latin: Chinese,
    /// Korean or Cyrillic. Latin script alone says nothing (English and German look alike), so the list is then empty.
    /// </summary>
    public static List<string> Languages(IEnumerable<string> files, IEnumerable<string> translated, string text)
    {
        var found = files.Concat(translated).Select(c => c switch { "enGB" => "enUS", "ptPT" => "ptBR", _ => c })
            .Where(Locales.Contains).ToHashSet(StringComparer.Ordinal);
        var han = text.Any(c => c is >= '\u3400' and <= '\u9fff');
        var hangul = text.Any(c => c is >= '\uac00' and <= '\ud7af');
        var cyrillic = text.Any(c => c is >= '\u0400' and <= '\u04ff');
        var kana = text.Any(c => c is >= '\u3040' and <= '\u30ff');
        var latinOnly = !han && !hangul && !cyrillic && !kana && text.Any(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z');
        if (found.Count > 0)
        {
            if (latinOnly)
            {
                found.Add("enUS");
            }
        }
        else
        {
            if (han && !kana)
            {
                found.UnionWith(["zhCN", "zhTW"]);
            }
            if (hangul)
            {
                found.Add("koKR");
            }
            if (cyrillic)
            {
                found.Add("ruRU");
            }
        }
        return [.. Locales.Where(found.Contains)];
    }

    static JsonObject Entry(Listing l, string id, List<JsonObject> previous, List<string> editionIds, DateOnly today, Authors authors)
    {
        var toc = MainToc(l);
        var from = new JsonObject();
        var entry = new JsonObject { ["id"] = id };

        var name = Text.Untag(Text.Clean(Str(toc["title"]), dropVersions: true));
        from["name"] = name.Length > 0 ? "toc-title" : "folder";
        var shown = name.Length > 0 ? name : l.MainFolder.TrimStart('!');
        entry["name"] = shown.Length > 100 ? shown[..100].TrimEnd() : shown;

        foreach (var (source, value) in new[] { ("toc-notes", Str(toc["notes"])), ("repo-description", Str(l.Row["description"])), ("readme", Str(l.Row["readme"])) })
        {
            if (Text.Summary(value) is { Length: > 0 } summary)
            {
                entry["summary"] = summary;
                from["summary"] = source;
                break;
            }
        }
        if (Str(from["summary"]) == "toc-notes" && toc["localizedNotes"] is JsonObject localized)
        {
            var summaries = new JsonObject();
            foreach (var (locale, text) in localized.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (Regex.IsMatch(locale, "^[a-z]{2}[A-Z]{2}$") && Text.Summary(Str(text)) is { Length: > 0 } s && s != entry["summary"]!.GetValue<string>())
                {
                    summaries[locale] = s;
                }
            }
            if (summaries.Count > 0)
            {
                entry["summaries"] = summaries;
            }
        }

        if (Languages(Strings(l.Main["locales"]), (toc["localizedNotes"] as JsonObject)?.Select(p => p.Key) ?? [],
            $"{Str(entry["name"])} {Str(entry["summary"])}") is { Count: > 0 } languages)
        {
            entry["languages"] = Array(languages);
        }

        entry["author"] = authors.IdFor(l.Owner, OwnerId(l.Row), Str(toc["author"]), Str(previous.FirstOrDefault(p => Str(p["id"]) == id)?["author"]));
        from["author"] = "repo-owner";

        var categoryTags = Tags.From(Str(toc["category"]), []);
        var tags = Tags.From(Str(toc["category"]), Strings(l.Row["topics"]));
        if (tags.Count > 0)
        {
            entry["tags"] = Array(tags);
            from["tags"] = categoryTags.Count > 0 ? "toc-category" : "topics";
        }

        var old = previous.FirstOrDefault(p => Str(p["id"]) == id);
        entry["added"] = Str(old?["added"]) ?? today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        var github = new JsonObject { ["type"] = "github", ["repo"] = l.Repo };
        if (l.TagPrefix is not null)
        {
            github["tagPrefix"] = l.TagPrefix;
        }
        github["assetPattern"] = @"(?i)\.zip$";
        var sources = new JsonArray(github);
        if (l.CurseForge is { } cf)
        {
            sources.Add(new JsonObject { ["type"] = "curseforge", ["projectId"] = cf });
        }
        entry["sources"] = sources;
        entry["links"] = new JsonObject { ["repository"] = $"https://github.com/{l.Repo}" };
        if (l.Row["issues"]?.GetValue<bool>() == true)
        {
            entry["links"]!["issues"] = $"https://github.com/{l.Repo}/issues";
        }
        SiteLinks.Add(entry["links"]!.AsObject(), from, toc, fork: l.Row["fork"]?.GetValue<bool>() == true);
        entry["folders"] = Array(l.Folders);

        var editions = new JsonObject();
        foreach (var e in editionIds.Where(l.Good.ContainsKey))
        {
            var good = l.Good[e]!;
            editions[e] = new JsonObject { ["interface"] = Str(good["interface"]), ["upToDate"] = good["upToDate"]?.GetValue<bool>() ?? false };
            if (EditionFolders(good) is { } installs)
            {
                editions[e]!["folders"] = Array(installs);
            }
            // The script files the release ships, so the details page can say so before anyone installs it.
            if (good["scripts"] is JsonArray { Count: > 0 } scripts)
            {
                editions[e]!["scripts"] = scripts.DeepClone();
            }
            // The day (UTC) the checked release was published, for sorting by recently updated; left out, never guessed.
            if (Released(Str(good["published"])) is { } released)
            {
                editions[e]!["released"] = released;
            }
        }
        entry["editions"] = editions;
        // GitHub's public download counts for the release files, as discovery read them; left out when it has none.
        // (They're the whole repo's, so an add-on released beside others gets none.)
        if (l.TagPrefix is null && l.Row["downloads"] is JsonObject counts && counts["total"] is not null && counts["read"] is not null)
        {
            var downloads = new JsonObject { ["total"] = counts["total"]!.DeepClone() };
            if (counts["latest"] is { } latest)
            {
                downloads["latest"] = latest.DeepClone();
            }
            downloads["read"] = counts["read"]!.DeepClone();
            entry["downloads"] = downloads;
        }
        entry["trust"] = Trust.Of(l.Row, editionIds.Where(l.Good.ContainsKey).Select(e => l.Good[e]!).ToList(), today);
        entry["from"] = from;
        return entry;
    }

    /// <summary>The start of every reason an entry listed from its declared pages is withdrawn for (reports.cs held carries them forward).</summary>
    public const string WithdrawnPrefix = "withdrawn: ";

    /// <summary>
    /// The repo an entry listed from its declared pages is from (from.repository, which stays when its link isn't shown),
    /// or null for any other entry.
    /// </summary>
    public static string? DeclaredRepo(JsonObject entry) => Str(entry["from"]?["entry"]) != "declared" ? null
        : Str(entry["from"]?["repository"]) ?? (Str(entry["links"]?["repository"]) is { } link && link.StartsWith("https://github.com/", StringComparison.Ordinal)
            ? link["https://github.com/".Length..] : null);

    /// <summary>
    /// Add-ons on GitHub with nothing to download there (no release, or one with no .zip) whose own .toc declares their
    /// CurseForge or Wago page, listed from those pages: provisional, with no github source, each page unseen until players
    /// get files from it, the edition from the .toc at HEAD, the version from the author's tag (Tagged), the author from the
    /// repo's owner, and the same trust facts and warnings as any entry. Until players' confirmed files name the repo
    /// (Hold.Confirmed; kept once shown), it has no repository or issues link and its author is unconfirmed. Listed by
    /// itself only when every screen passes, within the day's limits (Inputs.DeclaredCap, a rule, none without it, and
    /// spread over the day's hours by DeclaredShare; and,
    /// when set, per GitHub account and for new accounts), and only with players' reports checked. Anything that fails a
    /// screen (a page another repo declares or an entry has, a folder an entry has, a near-identical name, a claimed author)
    /// is held for the maintainer. A listed one is withdrawn, and held, when its declaration, owner or repository changes,
    /// it becomes a fork, or players' reports withdrew it (Hold.Withdraw); a release with a .zip moves it to the GitHub
    /// listing (step 1), with its ID. The run's record for the maintainer goes to Result.Declared. Returns each entry with
    /// its .toc and discovery row.
    /// </summary>
    static List<(JsonObject Entry, JsonObject Toc, JsonObject Row)> Declared(Result result, Inputs inputs, List<JsonObject> previous, DateOnly today, Authors authors)
    {
        var listed = new List<(JsonObject Entry, JsonObject Toc, JsonObject Row)>();
        var day = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var log = new JsonObject
        {
            ["day"] = day, ["listedToday"] = 0, ["cap"] = inputs.DeclaredCap > 0 ? inputs.DeclaredCap : null,
            ["listed"] = new JsonArray(), ["waitedForCap"] = new JsonArray(), ["toMaintainer"] = new JsonArray(), ["withdrawn"] = new JsonArray(), ["moved"] = new JsonArray(),
        };
        result.Declared = log;
        // The open editions with a current Interface: an add-on is listed for each of them its own .toc lists.
        var openEditions = Settings.Open
            .Select(e => (Id: e, Interface: Str(inputs.Catalog["editions"]?[e]?["interface"]), Name: Str(inputs.Catalog["editions"]?[e]?["shortName"]) ?? e))
            .Where(e => e.Interface is not null).ToList();
        if (openEditions.Count == 0)
        {
            return listed;
        }
        var suffixes = (inputs.Catalog["editions"]?.AsObject() ?? []).SelectMany(e => Strings(e.Value?["tocSuffixes"]))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(s => s.Length).ToList();
        var before = previous.Where(p => Str(p["from"]?["entry"]) == "declared").ToList();
        // Moved to the GitHub listing (step 1): a release with a .zip appeared, and it kept its ID.
        foreach (var p in before)
        {
            if (result.Addons.FirstOrDefault(a => Str(a["id"]) == Str(p["id"])) is { } now
                && (now["sources"]?.AsArray() ?? []).OfType<JsonObject>().FirstOrDefault(s => Str(s["type"]) == "github") is { } github)
            {
                log["moved"]!.AsArray().Add(new JsonObject { ["addon"] = Str(p["id"]), ["repo"] = Str(github["repo"]) });
            }
        }
        var checks = inputs.Checks.GroupBy(c => Str(c["repo"]) ?? "", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        // Every page each repo's own .toc declares (a fork's keeps the original's), to find one that two repos claim. A
        // repo whose release has another main folder than the .toc discovery picked (an add-on bundled in it) claims none.
        bool TocIsItsOwn(JsonObject r) => !(checks.TryGetValue(Str(r["repo"]) ?? "", out var c) && (c["good"] as JsonObject)?.FirstOrDefault().Value is JsonObject good
            && Str(good["main"]) is { Length: > 0 } main && !Belongs(Str(r["toc"]?["path"]) ?? "", main, rootCounts: true));
        var claims = inputs.Candidates.Values.Where(r => r["fork"]?.GetValue<bool>() != true && TocIsItsOwn(r) && !inputs.OptedOut(Str(r["repo"])!))
            .SelectMany(r => DeclaredPages(r).Select(p => (p.Key, Repo: Str(r["repo"])!)))
            .GroupBy(c => c.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(c => c.Repo).ToList(), StringComparer.Ordinal);
        var takenPages = new Dictionary<string, string>(StringComparer.Ordinal);
        var takenFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in result.Addons)
        {
            foreach (var page in ListedPages(a))
            {
                takenPages.TryAdd(page, Str(a["id"])!);
            }
            foreach (var f in Strings(a["folders"]))
            {
                takenFolders.TryAdd(f, Str(a["id"])!);
            }
        }
        var withdraw = inputs.Held?.Withdraw ?? new Dictionary<string, string>();
        var confirmedRepos = inputs.Held?.Confirmed ?? new HashSet<string>();
        var canAdd = inputs.Held is { Readable: true, Checked: true } && inputs.DeclaredCap > 0;
        var used = result.Addons.Select(a => Str(a["id"])!).Concat(inputs.Overrides.Keys).ToHashSet(StringComparer.Ordinal);
        var reserved = previous.Select(p => Str(p["id"])!).Concat(Ids.AddonIds(inputs.Ids)).ToHashSet(StringComparer.Ordinal);
        var fresh = new List<(JsonObject Entry, JsonObject Toc, JsonObject Row, string Repo, string? OldAuthor, JsonArray Pages)>();
        var notAdded = 0;
        static JsonArray PagesJson(IEnumerable<(string Site, string Id, string Key)> pages) =>
            new(pages.Select(p => (JsonNode)new JsonObject { ["site"] = p.Site, ["id"] = p.Id }).ToArray());
        foreach (var row in inputs.Candidates.Values.OrderBy(r => Str(r["repo"]), StringComparer.OrdinalIgnoreCase))
        {
            var repo = Str(row["repo"])!;
            var pages = DeclaredPages(row);
            if (pages.Count == 0 || !checks.TryGetValue(repo, out var check) || !(NothingToDownload(check) || result.FromPages.Contains(repo)))
            {
                continue;
            }
            var owner = repo[..repo.IndexOf('/')];
            var repoId = RepoId(row);
            var old = before.FirstOrDefault(p => string.Equals(DeclaredRepo(p), repo, StringComparison.OrdinalIgnoreCase))
                ?? (repoId is { } rid ? before.FirstOrDefault(p => Ids.RepoIdsOf(inputs.Ids, Str(p["id"])!).Contains(rid)) : null);
            var toc = row["toc"] as JsonObject ?? new JsonObject();
            var name = Text.Untag(Text.Clean(Str(toc["title"]), dropVersions: true));
            // A listed one that stops holding is withdrawn: held with a reason the reports run carries forward. Anything else
            // that fails a screen goes to the maintainer. Both are in the maintainer's record.
            void Hold(string kind, string reason, string? with = null)
            {
                var withdrawn = old is not null || reason.StartsWith(WithdrawnPrefix, StringComparison.Ordinal);
                result.Hold(repo, !withdrawn || reason.StartsWith(WithdrawnPrefix, StringComparison.Ordinal) ? reason : WithdrawnPrefix + reason);
                if (old is not null)
                {
                    log["withdrawn"]!.AsArray().Add(new JsonObject
                    {
                        ["addon"] = Str(old["id"]), ["name"] = Str(old["name"]), ["repo"] = repo, ["reason"] = kind,
                        ["note"] = reason.StartsWith(WithdrawnPrefix, StringComparison.Ordinal) ? reason[WithdrawnPrefix.Length..] : reason,
                    });
                }
                else if (!withdrawn)
                {
                    log["toMaintainer"]!.AsArray().Add(new JsonObject
                    {
                        ["name"] = name.Length > 0 ? name : repo, ["repo"] = repo, ["owner"] = owner, ["pages"] = PagesJson(pages),
                        ["reasons"] = new JsonArray(kind), ["with"] = with,
                    });
                }
            }
            if (inputs.OptedOut(repo) || Str(toc["catalog"])?.Trim().Equals("no", StringComparison.OrdinalIgnoreCase) == true
                || inputs.Overrides.Values.Any(o => string.Equals(Str(o["repo"]), repo, StringComparison.OrdinalIgnoreCase)) || !Strings(row["editions"]).Intersect(Settings.Open, StringComparer.Ordinal).Any())
            {
                continue; // never listed, listed by hand, or not for an open edition
            }
            if (row["fork"]?.GetValue<bool>() == true)
            {
                if (old is not null)
                {
                    Hold("fork", "it's a fork now");
                }
                continue;
            }
            var tocPath = Str(toc["path"]) ?? "";
            var folder = TocFolder(tocPath, suffixes);
            // Its own .toc, where an add-on's is: at the repo's root or one folder down, never deeper (a tool's test files).
            if (tocPath.Count(c => c == '/') > 1)
            {
                result.Drop("nothing to download on GitHub, and its .toc isn't at the repo's root or one folder down", repo);
                continue;
            }
            if (folder.Length == 0 || !PlainFolder().IsMatch(folder))
            {
                result.Drop("a folder name the catalog can't list", $"{repo} ({folder})");
                continue;
            }
            // In a folder named as it, the folders beside it with their own .toc are the add-on's too, unless they're
            // separate add-ons (a repo of several, listed only by hand).
            var folders = new List<string> { folder };
            if (tocPath.Contains('/') && tocPath[..tocPath.IndexOf('/')].Equals(folder, StringComparison.OrdinalIgnoreCase))
            {
                folders.AddRange((row["tocs"]?.AsArray() ?? []).OfType<JsonObject>().Select(t => Str(t["path"]) ?? "")
                    .Where(p => p.Count(c => c == '/') == 1 && p[..p.IndexOf('/')].Equals(TocFolder(p, suffixes), StringComparison.OrdinalIgnoreCase))
                    .Select(p => p[..p.IndexOf('/')]).Where(f => !f.Equals(folder, StringComparison.OrdinalIgnoreCase) && PlainFolder().IsMatch(f))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));
            }
            if (IsCompilation(folders, folder) || SeparateAddons(row, folders, folder).Count > 0)
            {
                result.Drop("nothing to download on GitHub, and the repo holds several add-ons: listed only by hand", repo);
                continue;
            }
            var ownTocs = (row["tocs"]?.AsArray() ?? []).OfType<JsonObject>().Where(t => Belongs(Str(t["path"]) ?? "", folder, rootCounts: true)).ToList();
            var claimed = openEditions.Where(e => ownTocs.Any(t => Strings(t["interfaces"]).Contains(e.Interface!))).ToList();
            if (claimed.Count == 0)
            {
                result.Drop("nothing to download on GitHub, and its own .toc doesn't list the edition's current Interface", repo);
                continue;
            }
            // A withdrawal for an untagged release is about timing, not trust: it's lifted once the newest tag (read this
            // run) names an open edition again. Every other withdrawal stays.
            string? untaggedBefore = null;
            if (withdraw.TryGetValue(repo, out var why))
            {
                if (WithdrawalKind(why) != "untagged")
                {
                    Hold(WithdrawalKind(why), why);
                    continue;
                }
                untaggedBefore = why;
                if (!(row["tagTocs"] is JsonObject readTag && Str(readTag["tag"]) is not null))
                {
                    Hold("untagged", why);
                    continue;
                }
            }
            // A page's files are built from the author's tags: with tags, the edition must be in its .toc at the newest one
            // too, not only at HEAD (work not released yet). A repo with no tags, or whose tag wasn't read, is read as before.
            if (row["tagTocs"] is JsonObject atTag && Str(atTag["tag"]) is { } newestTag)
            {
                var tagTocs = (atTag["tocs"]?.AsArray() ?? []).OfType<JsonObject>().Where(t => Belongs(Str(t["path"]) ?? "", folder, rootCounts: true)).ToList();
                var atTagClaimed = claimed.Where(e => tagTocs.Any(t => Strings(t["interfaces"]).Contains(e.Interface!))).ToList();
                if (atTagClaimed.Count == 0)
                {
                    Hold("untagged", untaggedBefore ?? $"{claimed[0].Name} isn't in its newest tagged version ({newestTag})");
                    continue;
                }
                claimed = atTagClaimed;
            }
            var keys = pages.Select(p => p.Key).ToList();
            if (old is not null)
            {
                if (!SourcePages(old).ToHashSet(StringComparer.Ordinal).SetEquals(keys))
                {
                    Hold("declaration", "its .toc declares other pages than when it was listed");
                    continue;
                }
                if (!string.Equals((DeclaredRepo(old) ?? "").Split('/')[0], owner, StringComparison.OrdinalIgnoreCase))
                {
                    Hold("owner", $"its repository belongs to another owner now ({owner})");
                    continue;
                }
                if (repoId is { } now && Ids.RepoIdsOf(inputs.Ids, Str(old["id"])!) is { Count: > 0 } known && !known.Contains(now))
                {
                    Hold("repo", "its name is another repository now");
                    continue;
                }
            }
            if (keys.FirstOrDefault(k => claims.GetValueOrDefault(k)?.Count > 1) is { } shared)
            {
                Hold("pageTwice", $"another repository's .toc declares the same page ({shared.Replace(':', ' ')})",
                    claims[shared].FirstOrDefault(r => !string.Equals(r, repo, StringComparison.OrdinalIgnoreCase)));
                continue;
            }
            if (keys.FirstOrDefault(takenPages.ContainsKey) is { } taken)
            {
                Hold("pageListed", $"a listed entry has the same page ({taken.Replace(':', ' ')})", takenPages[taken]);
                continue;
            }
            if (folders.FirstOrDefault(takenFolders.ContainsKey) is { } takenFolder)
            {
                Hold("folderOverlap", $"a listed entry has its folder, {takenFolder}", takenFolders[takenFolder]);
                continue;
            }
            if (NearAlike(name, folder, repo, result.Addons) is { } like)
            {
                Hold("lookAlike", $"its name or main folder is near-identical to the entry {like}", like);
                continue;
            }
            if (authors.Claimed(owner, OwnerId(row)))
            {
                Hold("other", $"its owner's login, {owner}, names an author made from another GitHub account");
                continue;
            }
            if (old is null && !canAdd)
            {
                notAdded++;
                continue;
            }

            string? id = old is not null ? Str(old["id"]) : null;
            if (id is null)
            {
                var cf = pages.FirstOrDefault(p => p.Site == "curseforge");
                var listing = new Listing(repo, row, new JsonObject(), new JsonObject(), folders, folder, cf.Id is null ? null : int.Parse(cf.Id, System.Globalization.CultureInfo.InvariantCulture), "");
                if (Ids.Before(inputs.Ids, listing) is { } back)
                {
                    if (!back.Same)
                    {
                        Hold("other", $"its name was the repository of {back.Id} before, and it can't be shown to be the same repository");
                        continue;
                    }
                    if (!used.Contains(back.Id))
                    {
                        id = back.Id;
                    }
                }
                if (id is null)
                {
                    var stem = Text.Slug(folder) is { Length: > 0 } s ? s : Text.Slug(repo[(repo.IndexOf('/') + 1)..]);
                    id = stem;
                    if (id.Length == 0 || used.Contains(id) || reserved.Contains(id))
                    {
                        id = Text.Slug($"{stem}-{owner}");
                    }
                    for (var n = 2; used.Contains(id) || reserved.Contains(id); n++)
                    {
                        id = $"{Text.Slug($"{stem}-{owner}")}-{n}";
                    }
                }
            }
            used.Add(id);
            foreach (var k in keys)
            {
                takenPages.TryAdd(k, id);
            }
            foreach (var f in folders)
            {
                takenFolders.TryAdd(f, id);
            }

            // The repo's link and the author are shown once players' confirmed files name the repo, and stay shown.
            var confirmed = old?["links"]?["repository"] is not null || confirmedRepos.Contains(repo);
            var from = new JsonObject();
            var entry = new JsonObject { ["id"] = id };
            from["name"] = name.Length > 0 ? "toc-title" : "folder";
            var shown = name.Length > 0 ? name : folder.TrimStart('!');
            entry["name"] = shown.Length > 100 ? shown[..100].TrimEnd() : shown;
            foreach (var (source, value) in new[] { ("toc-notes", Str(toc["notes"])), ("repo-description", Str(row["description"])), ("readme", Str(row["readme"])) })
            {
                if (Text.Summary(value) is { Length: > 0 } summary)
                {
                    entry["summary"] = summary;
                    from["summary"] = source;
                    break;
                }
            }
            if (Languages([], (toc["localizedNotes"] as JsonObject)?.Select(p => p.Key) ?? [], $"{Str(entry["name"])} {Str(entry["summary"])}") is { Count: > 0 } languages)
            {
                entry["languages"] = Array(languages);
            }
            entry["author"] = ""; // the repo's owner, once it's listed
            from["author"] = "repo-owner";
            if (!confirmed)
            {
                entry["authorUnconfirmed"] = true;
            }
            var categoryTags = Tags.From(Str(toc["category"]), []);
            var tags = Tags.From(Str(toc["category"]), Strings(row["topics"]));
            if (tags.Count > 0)
            {
                entry["tags"] = Array(tags);
                from["tags"] = categoryTags.Count > 0 ? "toc-category" : "topics";
            }
            entry["added"] = Str(old?["added"]) ?? day;
            entry["sources"] = new JsonArray(pages.Select(p => (JsonNode)(p.Site == "curseforge"
                ? new JsonObject { ["type"] = "curseforge", ["projectId"] = int.Parse(p.Id, System.Globalization.CultureInfo.InvariantCulture) }
                : new JsonObject { ["type"] = "wago", ["id"] = p.Id })).ToArray());
            var links = new JsonObject();
            if (confirmed)
            {
                links["repository"] = $"https://github.com/{repo}";
                if (row["issues"]?.GetValue<bool>() == true)
                {
                    links["issues"] = $"https://github.com/{repo}/issues";
                }
            }
            SiteLinks.Add(links, from, toc, fork: false);
            entry["links"] = links;
            entry["folders"] = Array(folders);
            entry["editions"] = new JsonObject(claimed.Select(e => KeyValuePair.Create(e.Id, (JsonNode?)new JsonObject { ["interface"] = e.Interface, ["upToDate"] = true })));
            entry["standing"] = "provisional";
            entry["places"] = new JsonArray(pages.Select(p => (JsonNode)new JsonObject { ["site"] = p.Site, ["state"] = "unseen", ["evidence"] = "declared" }).ToArray());
            if (Tagged.From(row, row["repoId"]) is { } tagged)
            {
                entry["tagged"] = tagged;
            }
            entry["trust"] = Trust.Of(row, [], today);
            if (OtherName(repo, null, Str(entry["name"])) is { } other)
            {
                entry["otherNames"] = Array([other]);
            }
            from["entry"] = "declared";
            from["repository"] = repo;
            entry["from"] = from;
            // What the reports added for it (listed/) and the maintainer's corrections, as for any entry.
            if (inputs.Overrides.TryGetValue(id, out var over) && !result.Addons.Any(a => Str(a["id"]) == id))
            {
                Apply(entry, over);
            }
            if (entry["summary"] is null)
            {
                result.Drop("no summary (no .toc Notes, repository description or README, and no override)", repo);
                continue;
            }
            fresh.Add((entry, toc, row, repo, old is null ? null : Str(old["author"]) ?? "", PagesJson(pages)));
        }

        // The day's limits: the most starred first. Those listed before stay, and count toward today's when added today.
        static string OwnerOf(string repo) => repo[..repo.IndexOf('/')];
        static bool NewAccount(JsonObject entry) => Strings(entry["trust"]?["warnings"]).Contains("new-owner");
        var today_ = before.Where(p => Str(p["added"]) == day).ToList();
        var room = Math.Max(0, DeclaredShare(inputs.DeclaredCap, inputs.DeclaredHour) - today_.Count);
        var perOwner = today_.Select(DeclaredRepo).OfType<string>().GroupBy(OwnerOf, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var newAccounts = today_.Count(NewAccount);
        var newOnes = 0;
        foreach (var f in fresh.OrderBy(f => f.OldAuthor is null).ThenByDescending(f => f.Row["stars"]?.GetValue<int>() ?? 0).ThenBy(f => f.Repo, StringComparer.OrdinalIgnoreCase))
        {
            var owner = OwnerOf(f.Repo);
            if (f.OldAuthor is null)
            {
                var limit = newOnes >= room ? "the day's limit"
                    : inputs.DeclaredPerOwner is { } most && perOwner.GetValueOrDefault(owner) >= most ? "the day's limit for one GitHub account"
                    : inputs.DeclaredNewAccounts is { } fewest && NewAccount(f.Entry) && newAccounts >= fewest ? "the day's limit for new GitHub accounts"
                    : null;
                if (limit is not null)
                {
                    result.Drop($"nothing to download on GitHub; waits for another day to be listed from its declared pages ({limit})", f.Repo);
                    log["waitedForCap"]!.AsArray().Add(new JsonObject { ["name"] = Str(f.Entry["name"]), ["repo"] = f.Repo, ["owner"] = owner, ["pages"] = f.Pages.DeepClone() });
                    continue;
                }
                newOnes++;
                perOwner[owner] = perOwner.GetValueOrDefault(owner) + 1;
                if (NewAccount(f.Entry))
                {
                    newAccounts++;
                }
            }
            var id = Str(f.Entry["id"])!;
            if (Str(f.Entry["from"]?["author"]) == "repo-owner")
            {
                f.Entry["author"] = authors.IdFor(owner, OwnerId(f.Row), Str(f.Toc["author"]), f.OldAuthor is { Length: > 0 } a ? a : null);
            }
            result.Addons.Add(f.Entry);
            if (RepoId(f.Row) is { } repoId)
            {
                result.RepoIds[id] = repoId;
            }
            listed.Add((f.Entry, f.Toc, f.Row));
            if (f.OldAuthor is null)
            {
                var warnings = new JsonArray();
                if (Strings(f.Entry["trust"]?["badges"]).Contains("new"))
                {
                    warnings.Add("newProject");
                }
                if (NewAccount(f.Entry))
                {
                    warnings.Add("newAccount");
                }
                log["listed"]!.AsArray().Add(new JsonObject
                {
                    ["addon"] = id, ["name"] = Str(f.Entry["name"]), ["repo"] = f.Repo, ["owner"] = owner, ["pages"] = f.Pages.DeepClone(), ["warnings"] = warnings,
                });
            }
        }
        log["listedToday"] = today_.Count + newOnes;
        if (notAdded > 0)
        {
            result.Notices.Add($"{notAdded} add-ons could be listed from the pages their .toc declares, but none was added: no daily limit is set, or players' reports couldn't be checked.");
        }
        return listed;
    }

    /// <summary>What a withdrawal's reason says it was, for the maintainer's record: declaration, owner, repo, fork or gap (players' reports).</summary>
    static string WithdrawalKind(string reason) =>
        reason.Contains("isn't in its newest tagged version", StringComparison.Ordinal) ? "untagged"
        : reason.Contains("players", StringComparison.Ordinal) ? "gap"
        : reason.Contains("declares other pages", StringComparison.Ordinal) ? "declaration"
        : reason.Contains("another owner", StringComparison.Ordinal) ? "owner"
        : reason.Contains("fork", StringComparison.Ordinal) ? "fork"
        : "repo";

    /// <summary>
    /// How much of the day's limit may be listed by a build in the given hour (UTC, 0-23): a share growing with the hours,
    /// rounded up, the whole limit in the last hour. Without an hour (tests, a run by hand), the whole limit.
    /// </summary>
    public static int DeclaredShare(int cap, int? hour) =>
        hour is int h && cap > 0 ? (int)Math.Min(cap, ((long)cap * (Math.Clamp(h, 0, 23) + 1) + 23) / 24) : cap;

    /// <summary>
    /// The entry a repo listed from its declared pages is near-identical to: any listed one with the same main folder, or an
    /// established one whose name or main folder, as lower-case letters and digits, is the same as the repo's name or main
    /// folder or one letter off (6 or more of them). A common word alone ("forever", "elvui") is no match. Entries from the
    /// repo's own GitHub owner are skipped.
    /// </summary>
    public static string? NearAlike(string name, string mainFolder, string repo, IEnumerable<JsonObject> addons)
    {
        static string Plain(string? s) => new((s ?? "").ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        var mine = new[] { Plain(name), Plain(mainFolder) }.Where(s => s.Length > 0).Distinct().ToList();
        var owner = repo.Split('/')[0];
        foreach (var a in addons)
        {
            var owners = (a["sources"]?.AsArray() ?? []).OfType<JsonObject>().Where(s => Str(s["type"]) == "github").Select(s => Str(s["repo"])?.Split('/')[0])
                .Append(DeclaredRepo(a)?.Split('/')[0]).OfType<string>();
            if (owners.Contains(owner, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }
            if (string.Equals(Str(a["folders"]?[0]), mainFolder, StringComparison.OrdinalIgnoreCase))
            {
                return Str(a["id"]);
            }
            var theirs = Str(a["standing"]) == "provisional" ? [] : new[] { Plain(Str(a["name"])), Plain(Str(a["folders"]?[0])) }.Where(s => s.Length > 0);
            if (theirs.Any(t => mine.Any(m => m == t || OneLetterOff(m, t))))
            {
                return Str(a["id"]);
            }
        }
        return null;
    }

    /// <summary>
    /// The release check found nothing to download: no release, a latest release with no .zip for an open edition, or
    /// releases that hold no add-on ("elsewhere"), and none passed.
    /// </summary>
    public static bool NothingToDownload(JsonObject check) => Settings.Open.All(e => check["good"]?[e] is null)
        && (Str(check["state"]) is "no-release" or "elsewhere" || Settings.Open.Any(e => Str(check["results"]?[e]?["reason"]) == "the release has no .zip file"));

    /// <summary>
    /// The folder a .toc is for: its name without an edition suffix ("Thing_Forever.toc" and "Thing/Thing.toc" give
    /// "Thing"), as the game names an add-on's folder after its .toc, wherever the repo keeps it ("src/Thing.toc").
    /// </summary>
    public static string TocFolder(string path, IReadOnlyList<string> suffixes)
    {
        var stem = Path.GetFileNameWithoutExtension(path.Split('/')[^1]);
        return suffixes.FirstOrDefault(s => stem.Length > s.Length && stem.EndsWith(s, StringComparison.OrdinalIgnoreCase)) is { } suffix ? stem[..^suffix.Length] : stem;
    }

    /// <summary>The CurseForge and Wago pages a repo's own .toc declares, as site:ID keys.</summary>
    public static List<(string Site, string Id, string Key)> DeclaredPages(JsonObject row)
    {
        var pages = new List<(string Site, string Id, string Key)>();
        foreach (var (key, field, pattern, _) in SiteLinks.Sites.Where(s => s.Key is "curseforge" or "wago"))
        {
            if (Str(row["toc"]?[field])?.Trim() is { } id && pattern.IsMatch(id) && (key != "curseforge" || int.TryParse(id, out _)))
            {
                pages.Add((key, id, $"{key}:{id}"));
            }
        }
        return pages;
    }

    /// <summary>The CurseForge and Wago pages an entry's sources name, as site:ID keys.</summary>
    static IEnumerable<string> SourcePages(JsonObject entry) => (entry["sources"]?.AsArray() ?? []).OfType<JsonObject>()
        .Select(s => Str(s["type"]) switch { "curseforge" => $"curseforge:{s["projectId"]}", "wago" => $"wago:{Str(s["id"])}", _ => null }).OfType<string>();

    /// <summary>The CurseForge and Wago pages an entry has, by its sources or its links, as site:ID keys.</summary>
    static IEnumerable<string> ListedPages(JsonObject entry) => SourcePages(entry).Concat(new[] { "curseforge", "wago" }
        .Select(site => Str(entry["links"]?[site]) is { } url ? $"{site}:{url.TrimEnd('/').Split('/')[^1]}" : null).OfType<string>());

    /// <summary>The UTC day of a release's published time ("2026-11-20T10:00:00Z" gives "2026-11-20"), or null when it has none.</summary>
    public static string? Released(string? published) =>
        DateTimeOffset.TryParse(published, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
            ? at.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            : null;

    /// <summary>
    /// An override's hand-checked editions, as the catalog lists a checked release's: in the catalog's edition order, each
    /// with its Interface, upToDate when that is the edition's current Interface, and its folders and release day when
    /// given. Editions the catalog doesn't cover are returned apart, to be reported.
    /// </summary>
    public static (JsonObject Editions, List<string> Unknown) HandEditions(JsonObject hand, JsonObject catalogEditions)
    {
        var editions = new JsonObject();
        foreach (var (e, edition) in catalogEditions)
        {
            if (hand[e] is not JsonObject h)
            {
                continue;
            }
            var listed = new JsonObject { ["interface"] = Str(h["interface"]), ["upToDate"] = Str(h["interface"]) == Str(edition?["interface"]) };
            if (h["folders"] is JsonArray folders)
            {
                listed["folders"] = folders.DeepClone();
            }
            if (Str(h["released"]) is { } released)
            {
                listed["released"] = released;
            }
            editions[e] = listed;
        }
        return (editions, hand.Select(e => e.Key).Where(e => catalogEditions[e] is null).ToList());
    }

    /// <summary>An override's fields replace the generated ones (links key by key); each such value's source is "override".</summary>
    public static void Apply(JsonObject entry, JsonObject o)
    {
        var from = entry["from"] as JsonObject;
        foreach (var (key, value) in o)
        {
            // editions: only an entry made from an override takes them (HandEditions), never a checked release's.
            if (OverrideOnly.Contains(key) || key == "editions")
            {
                continue;
            }
            if (key == "links" && entry["links"] is JsonObject links && value is JsonObject extra)
            {
                foreach (var (k, v) in extra)
                {
                    // null removes a link (a wrong one a player reported); a site link set here is confirmed by a person.
                    if (v is null)
                    {
                        links.Remove(k);
                        from?.Remove(k);
                        continue;
                    }
                    links[k] = v.DeepClone();
                    if (from is not null && SiteLinks.Keys.Contains(k))
                    {
                        from[k] = "override";
                    }
                }
                continue;
            }
            // A link (an override naming a repo whose sources list CurseForge or Wago only) keeps the release's GitHub source.
            if (key == "sources" && value is JsonArray over && entry["sources"] is JsonArray made
                && !over.Any(s => Str(s?["type"]) == "github") && made.Any(s => Str(s?["type"]) == "github"))
            {
                entry["sources"] = new JsonArray(made.Where(s => Str(s?["type"]) == "github").Concat(over).Select(s => s?.DeepClone()).ToArray());
                continue;
            }
            entry[key] = value?.DeepClone();
            if (from is not null && key is "name" or "summary" or "summaries" or "author" or "tags" or "icon")
            {
                from[key] = "override";
            }
        }
    }

    /// <summary>The path of an IconTexture inside one of the add-on's own folders, or null for game art.</summary>
    public static string? IconPath(string? texture, IReadOnlyList<string> folders)
    {
        if (texture is null)
        {
            return null;
        }
        var parts = texture.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4 || !parts[0].Equals("Interface", StringComparison.OrdinalIgnoreCase) || !parts[1].Equals("AddOns", StringComparison.OrdinalIgnoreCase)
            || parts.Any(p => p is "." or ".."))
        {
            return null;
        }
        var folder = folders.FirstOrDefault(f => f.Equals(parts[2], StringComparison.OrdinalIgnoreCase));
        return folder is null ? null : string.Join('/', [folder, .. parts[3..]]);
    }

    public static bool NotOneName(string author) => author.IndexOfAny([',', ';', '&', '/']) >= 0
        || author.Contains(" and ", StringComparison.OrdinalIgnoreCase) || author.Contains("contributors", StringComparison.OrdinalIgnoreCase)
        || author.Contains(" others", StringComparison.OrdinalIgnoreCase) || author.Contains("team", StringComparison.OrdinalIgnoreCase);

    /// <summary>Groups of listings that share a CurseForge project or a folder.</summary>
    /// <summary>The fewest GitHub stars a repo needs to count as the clear original of an add-on others re-upload.</summary>
    public const long OriginalStars = 10;

    /// <summary>
    /// The clear original among repos that ship one add-on: the one repo that is both the oldest and the most starred,
    /// with at least OriginalStars, or none. Both are hard for a re-upload to fake at once.
    /// </summary>
    /// <summary>An entry's editions (its "editions" keys), as a release check's "good" object.</summary>
    static JsonObject EditionsOf(JsonObject entry) => new((entry["editions"] as JsonObject ?? []).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)new JsonObject())));

    /// <summary>Two repos with one add-on: a folder or a CurseForge project in common.</summary>
    static bool SharesAddon(Listing a, Listing b) => a.Folders.Intersect(b.Folders, StringComparer.OrdinalIgnoreCase).Any()
        || a.CurseForge is { } cf && cf == b.CurseForge;

    /// <summary>
    /// A port and its original: two owners' repos with one add-on for editions that don't overlap. The original is the
    /// clear original of the two (<see cref="Original"/>); null when they share an edition, an owner, or neither is clear.
    /// </summary>
    public static Listing? PortOriginal(Listing a, Listing b) => !string.Equals(a.Owner, b.Owner, StringComparison.OrdinalIgnoreCase)
        && a.Good.Count > 0 && b.Good.Count > 0 && !a.Good.Any(p => b.Good.ContainsKey(p.Key)) ? Original([a, b]) : null;

    /// <summary>A group of copies split where its repos share no edition: a port and its original stay apart (step 2b).</summary>
    static IEnumerable<List<Listing>> ByEdition(List<Listing> group)
    {
        var parent = Enumerable.Range(0, group.Count).ToArray();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
        for (var i = 0; i < group.Count; i++)
        {
            for (var j = i + 1; j < group.Count; j++)
            {
                if (group[i].Good.Any(p => group[j].Good.ContainsKey(p.Key)))
                {
                    parent[Find(i)] = Find(j);
                }
            }
        }
        return Enumerable.Range(0, group.Count).GroupBy(Find).Select(g => g.Select(i => group[i]).ToList());
    }

    public static Listing? Original(List<Listing> group)
    {
        static long Stars(Listing l) => l.Row["stars"] is not JsonValue v ? 0 : v.TryGetValue<long>(out var n) ? n : v.TryGetValue<int>(out var i) ? i : 0;
        static string Created(Listing l) => Str(l.Row["created"]) ?? "9999";
        var starred = group.OrderByDescending(Stars).ToList();
        var leader = starred[0];
        var others = group.Where(l => !string.Equals(l.Owner, leader.Owner, StringComparison.OrdinalIgnoreCase)).ToList();
        return Stars(leader) >= OriginalStars && others.All(o => Stars(o) < Stars(leader) && string.CompareOrdinal(Created(leader), Created(o)) < 0) ? leader : null;
    }

    static List<List<Listing>> Groups(List<Listing> listings)
    {
        var parent = Enumerable.Range(0, listings.Count).ToArray();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
        var byKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < listings.Count; i++)
        {
            var keys = listings[i].Folders.Select(f => "f:" + f);
            if (listings[i].CurseForge is { } cf)
            {
                keys = keys.Append("c:" + cf);
            }
            foreach (var key in keys)
            {
                if (byKey.TryGetValue(key, out var j))
                {
                    parent[Find(i)] = Find(j);
                }
                else
                {
                    byKey[key] = i;
                }
            }
        }
        return Enumerable.Range(0, listings.Count).GroupBy(Find).Select(g => g.Select(i => listings[i]).ToList()).ToList();
    }

    public static JsonArray Array(IEnumerable<string> values) => new(values.Select(v => (JsonNode)v).ToArray());

    public static JsonObject Ordered(JsonObject entry)
    {
        var ordered = new JsonObject();
        foreach (var key in FieldOrder.Where(entry.ContainsKey).Concat(entry.Select(p => p.Key).Where(k => !FieldOrder.Contains(k))).ToList())
        {
            ordered[key] = entry[key]?.DeepClone();
        }
        return ordered;
    }

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Why this run looks broken, or null: it would list fewer than half the add-ons the catalog lists now (a truncated
    /// checks.json, say). Then nothing is written and the last good files stay.
    /// </summary>
    public static string? Shrank(JsonObject previous, Result result)
    {
        var before = previous["addons"]?.AsArray().Count ?? 0;
        return before >= 20 && result.Addons.Count * 2 < before
            ? $"This run lists {result.Addons.Count} add-ons, against {before} in the catalog now: it looks broken, so nothing was written."
            : null;
    }

    /// <summary>
    /// The new catalog.json. When entries, authors or the format changed, its version becomes the day's date and that
    /// day's build number (2026.11.28.3); otherwise it stays.
    /// </summary>
    public static string Write(Result result, JsonObject previous, DateOnly today, JsonObject? renamed = null)
    {
        renamed = renamed is { Count: > 0 } ? renamed : null;
        var authors = new JsonObject(result.Authors.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => KeyValuePair.Create(a.Key, a.Value?.DeepClone())));
        var addons = new JsonArray(result.Addons.Select(a => (JsonNode)Ordered(a)).ToArray());
        var version = Str(previous["version"]);
        var formatChanged = previous["schemaVersion"]?.GetValue<int>() != Settings.SchemaVersion;
        var changed = !JsonNode.DeepEquals(previous["addons"], addons) || !JsonNode.DeepEquals(previous["authors"], authors)
            || !JsonNode.DeepEquals(previous["tagList"], result.TagList) || !JsonNode.DeepEquals(previous["rankings"], result.Rankings)
            || !JsonNode.DeepEquals(previous["renamed"], renamed);
        var next = formatChanged || changed || version is null ? NextVersion(version, today) : version;
        var root = new JsonObject
        {
            ["$schema"] = "./schema/catalog.schema.json",
            ["schemaVersion"] = Settings.SchemaVersion,
            ["version"] = next,
            ["editions"] = previous["editions"]!.DeepClone(),
        };
        if (result.TagList is not null)
        {
            root["tagList"] = result.TagList.DeepClone();
        }
        if (result.Rankings is not null)
        {
            root["rankings"] = result.Rankings.DeepClone();
        }
        if (renamed is not null)
        {
            root["renamed"] = renamed.DeepClone();
        }
        root["authors"] = authors;
        root["addons"] = addons;
        return root.ToJsonString(Options) + "\n";
    }

    /// <summary>
    /// The version after <paramref name="previous"/> built on <paramref name="today"/>: the date and 1, or one more than
    /// the previous build number on the same day. A semantic version (before the date form) counts as an earlier day.
    /// </summary>
    public static string NextVersion(string? previous, DateOnly today)
    {
        var date = today.ToString("yyyy.MM.dd", System.Globalization.CultureInfo.InvariantCulture);
        var number = 1;
        if (previous is not null && previous.StartsWith(date + ".", StringComparison.Ordinal)
            && int.TryParse(previous.AsSpan(date.Length + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n))
        {
            number = n + 1;
        }
        return $"{date}.{number.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
    }
}

/// <summary>
/// confirmed.json (schema/confirmed.schema.json): versions of CurseForge and Wago add-ons that players reported through
/// the relay and the maintainer confirmed by merging the reports workflow's pull request. Each goes on its source in
/// catalog.json as "confirmed", by edition, for the editions the entry lists. Nothing else sets it: an override's is
/// dropped.
/// </summary>
/// <summary>
/// tags.json (schema/tags.schema.json): tags chosen for every entry from the add-on's name, summary, folders and README,
/// with the author's own Category and topics as a hint. A row on the current list decides its entry's tags, marked
/// from.tags "inferred"; the author's keyword-matched tags are only the fallback for an entry with no row yet. An
/// override's tags are never touched. "other" is used only when nothing else is. A row on the unhinted list (2) keeps
/// the author's first and fills up to 3, as before, and one from an earlier list is used only for an entry with no tags
/// of its own, until the re-tag replaces them. Each row keeps a fingerprint of what its tags were chosen from, so they
/// can be chosen again when it changes.
/// </summary>
static class InferredTags
{
    /// <summary>The first 16 hex digits of the SHA-256 of the name, summary and folders, one per line.</summary>
    public static string Fingerprint(JsonObject entry)
    {
        var text = string.Join("\n", new[] { Generator.Str(entry["name"]) ?? "", Generator.Str(entry["summary"]) ?? "" }
            .Concat((entry["folders"]?.AsArray() ?? []).Select(f => Generator.Str(f) ?? "")));
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    public static List<string> Apply(List<JsonObject> addons, JsonObject? file)
    {
        var notices = new List<string>();
        var rows = file?["addons"]?.AsObject() ?? new JsonObject();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var changed = 0;
        foreach (var entry in addons)
        {
            var id = entry["id"]!.GetValue<string>();
            ids.Add(id);
            if (Generator.Str(entry["from"]?["tags"]) == "override" || rows[id] is not JsonObject row)
            {
                continue;
            }
            var own = Generator.Strings(entry["tags"]);
            var list = row["list"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
            if (own.Count > 0 && list != Tags.ListVersion && list != Tags.UnhintedListVersion)
            {
                continue;
            }
            if (Generator.Str(row["fingerprint"]) != Fingerprint(entry))
            {
                changed++;
            }
            // On the current list the row decides (the author's words were its hint); before it, the author's come first.
            var decides = list == Tags.ListVersion;
            var tags = Merge(decides ? [] : own, Generator.Strings(row["tags"]));
            if (tags.Count == 0 || (!decides && tags.SequenceEqual(own)))
            {
                continue;
            }
            entry["tags"] = new JsonArray(tags.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray());
            if ((decides || own.Count == 0) && entry["from"] is JsonObject from)
            {
                from["tags"] = "inferred";
            }
        }
        if (changed > 0)
        {
            notices.Add($"tags.json: {changed} entries changed since their tags were chosen");
        }
        notices.AddRange(rows.Where(r => !ids.Contains(r.Key)).Select(r => $"tags.json: {r.Key} isn't listed in the catalog; left out"));
        return notices;
    }

    /// <summary>The author's tags first, then the chosen ones, each once, at most 3; "other" only when nothing else is.</summary>
    public static List<string> Merge(List<string> own, List<string> chosen)
    {
        // When none of the author's tags is among the chosen ones, the chosen main tag goes first: the author's Category
        // or topics then miss what the add-on mainly does. Never "other".
        var real = chosen.Where(t => t != "other" && Tags.List.Any(l => l.Id == t)).ToList();
        if (own.Count > 0 && real.Count > 0 && !own.Intersect(real).Any())
        {
            own = [real[0], .. own];
        }
        var tags = own.Concat(chosen).Where(t => Tags.List.Any(l => l.Id == t)).Distinct().ToList();
        if (tags.Any(t => t != "other"))
        {
            tags.Remove("other");
        }
        return tags.Take(3).ToList();
    }
}

static class Confirmed
{
    static bool NamedByPlayers(JsonNode? source) => Generator.Str(source?["namedBy"]) == "players";

    /// <summary>
    /// The overrides without a CurseForge page players named whose Project ID the maintainer hasn't filled in yet (a claim's
    /// pull request before it's checked): nothing is listed from it, and an override left with no source at all is left out.
    /// </summary>
    public static Dictionary<string, JsonObject> Pending(Dictionary<string, JsonObject> overrides, List<string> notices)
    {
        var kept = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (id, o) in overrides)
        {
            var sources = o["sources"] as JsonArray;
            var pending = sources?.Where(s => NamedByPlayers(s) && Generator.Str(s?["type"]) == "curseforge" && s?["projectId"] is null).ToList() ?? [];
            if (pending.Count == 0)
            {
                kept[id] = o;
                continue;
            }
            var copy = o.DeepClone().AsObject();
            var left = new JsonArray(sources!.Where(s => !pending.Contains(s)).Select(s => s!.DeepClone()).ToArray());
            if (left.Count == 0 && o["repo"] is null)
            {
                notices.Add($"{id}: its CurseForge page, named by players, has no Project ID yet; left out until the maintainer fills it in");
                continue;
            }
            copy["sources"] = left;
            kept[id] = copy;
            notices.Add($"{id}: its CurseForge page, named by players, has no Project ID yet; not listed until the maintainer fills it in");
        }
        return kept;
    }

    /// <summary>
    /// A page players named (the source's namedBy) loses the mark, and the day it was checked, once a confirmed version's
    /// .toc declares the same ID: the author has said so since.
    /// </summary>
    public static List<string> NamedByPlayers(List<JsonObject> addons, JsonObject? confirmed)
    {
        var notices = new List<string>();
        foreach (var entry in addons)
        {
            var id = entry["id"]!.GetValue<string>();
            foreach (var source in entry["sources"]?.AsArray().OfType<JsonObject>().Where(s => NamedByPlayers(s)) ?? [])
            {
                var type = Generator.Str(source["type"])!;
                var project = type == "curseforge" ? source["projectId"]?.ToString() : Generator.Str(source["id"]);
                var declared = (confirmed?["addons"]?[id]?[type] as JsonObject ?? []).Any(e => Generator.Str(e.Value?["declares"]?[type]) == project);
                if (project is not null && declared)
                {
                    source.Remove("namedBy");
                    source.Remove("checked");
                    notices.Add($"{id}: its author now declares the {type} page players named; the mark is dropped (remove it from the override too)");
                }
            }
        }
        return notices;
    }

    public static List<string> Apply(List<JsonObject> addons, JsonObject? confirmed)
    {
        var notices = new List<string>();
        var byId = confirmed?["addons"]?.AsObject() ?? new JsonObject();
        var used = new HashSet<(string, string, string)>();
        foreach (var entry in addons)
        {
            var id = entry["id"]!.GetValue<string>();
            var editions = entry["editions"]?.AsObject();
            foreach (var source in entry["sources"]?.AsArray().OfType<JsonObject>() ?? [])
            {
                source.Remove("confirmed");
                var type = Generator.Str(source["type"]);
                if (type is not ("curseforge" or "wago") || byId[id]?[type] is not JsonObject byEdition)
                {
                    continue;
                }
                var listed = new JsonObject();
                foreach (var (edition, value) in byEdition.OrderBy(e => e.Key, StringComparer.Ordinal))
                {
                    if (editions?[edition] is null || value is not JsonObject v)
                    {
                        continue;
                    }
                    listed[edition] = new JsonObject { ["version"] = v["version"]?.DeepClone(), ["sha256"] = v["sha256"]?.DeepClone(), ["date"] = v["date"]?.DeepClone() };
                    used.Add((id, type, edition));
                }
                if (listed.Count > 0)
                {
                    source["confirmed"] = listed;
                }
            }
        }
        foreach (var (id, bySource) in byId)
        {
            foreach (var (type, byEdition) in bySource?.AsObject() ?? [])
            {
                foreach (var (edition, _) in byEdition?.AsObject() ?? [])
                {
                    if (!used.Contains((id, type, edition)))
                    {
                        notices.Add($"confirmed.json: {id} {type} {edition} isn't listed in the catalog; left out");
                    }
                }
            }
        }
        return notices;
    }
}

/// <summary>
/// versions.json (schema/versions.schema.json): for each listed add-on released on GitHub, its last good release for each
/// edition the release check passed it for (or found not updated yet), after the check's hold. Keyed by ID, then edition.
/// </summary>
static class Versions
{
    public const int SchemaVersion = 1;

    public static JsonObject Addons(Result result, JsonObject catalog)
    {
        var order = (catalog["editions"] as JsonObject)?.Select(e => e.Key).ToList() ?? [];
        var addons = new JsonObject();
        foreach (var (id, (repo, good)) in result.Good.OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            // Only when the entry's own GitHub source is the repo the release was checked from.
            var entry = result.Addons.FirstOrDefault(a => a["id"]!.GetValue<string>() == id);
            var source = entry?["sources"]?.AsArray().OfType<JsonObject>().FirstOrDefault(s => Generator.Str(s["type"]) == "github");
            if (entry?["linkOnly"] is not null)
            {
                continue; // the app sends players to the author's page: it never downloads the file
            }
            if (source is null || !string.Equals(Generator.Str(source["repo"]), repo, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            // A contested entry's releases as last published, unchanged (Generator.HoldContested).
            if (result.HeldVersions.TryGetValue(id, out var held))
            {
                var kept = held.DeepClone().AsObject();
                foreach (var (_, release) in kept)
                {
                    // Published before the exact time was recorded: the day's start.
                    if (release is JsonObject r && r["publishedAt"] is null && PublishedAt(Generator.Str(r["published"])) is { } at)
                    {
                        r["publishedAt"] = at;
                    }
                }
                addons[id] = kept;
                continue;
            }
            var editions = new JsonObject();
            foreach (var (edition, node) in good.OrderBy(g => order.IndexOf(g.Key) is var i && i < 0 ? int.MaxValue : i).ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                if (node is not JsonObject g || Generator.Str(g["file"]) is not { } file || Generator.Str(g["sha256"]) is not { } sha || Generator.Str(g["url"]) is not { } url)
                {
                    continue;
                }
                var release = new JsonObject
                {
                    ["release"] = Generator.Str(g["release"]),
                    ["file"] = file,
                    ["url"] = url,
                };
                if (g["size"]?.GetValue<long>() is { } size)
                {
                    release["size"] = size;
                }
                release["sha256"] = sha;
                release["interface"] = Generator.Str(g["interface"]);
                release["upToDate"] = g["upToDate"]?.GetValue<bool>() ?? false;
                if (Generator.EditionFolders(g) is { } installs)
                {
                    release["folders"] = Generator.Array(installs);
                }
                // The script files the release ships (the check notes them; they don't fail it), for the app's warning.
                if (g["scripts"] is JsonArray { Count: > 0 } scripts)
                {
                    release["scripts"] = scripts.DeepClone();
                }
                var stamp = Generator.Str(g["published"]) ?? "";
                release["published"] = stamp[..Math.Min(10, stamp.Length)];
                if (PublishedAt(stamp) is { } publishedAt)
                {
                    release["publishedAt"] = publishedAt;
                }
                editions[edition] = release;
            }
            if (editions.Count > 0)
            {
                addons[id] = editions;
            }
        }
        return addons;
    }

    /// <summary>
    /// When the release was published, to the second in UTC (<c>2026-11-20T10:00:00Z</c>), from the check's timestamp, or the
    /// day's start from a day alone; null when it can't be read. The app measures its waits from it.
    /// </summary>
    public static string? PublishedAt(string? published) =>
        DateTimeOffset.TryParse(published, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var at)
            ? at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) : null;

    /// <summary>The new versions.json, or null when its add-ons are the same as the previous file's (then it isn't rewritten).</summary>
    public static string? Write(Result result, JsonObject catalog, string? previous, DateTime now)
    {
        var addons = Addons(result, catalog);
        JsonNode? before = null;
        try
        {
            before = previous is null ? null : JsonNode.Parse(previous);
        }
        catch (JsonException)
        {
        }
        if (before?["schemaVersion"]?.GetValue<int>() == SchemaVersion && JsonNode.DeepEquals(before["addons"], addons))
        {
            return null;
        }
        var root = new JsonObject
        {
            ["$schema"] = "./schema/versions.schema.json",
            ["schemaVersion"] = SchemaVersion,
            ["checked"] = now.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            ["addons"] = addons,
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, IndentSize = 2, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
    }
}

/// <summary>
/// checksums.json (schema/checksums.schema.json): a history of the files each listed add-on was known by, so an add-on
/// manager can recognise a zip exactly even when it isn't the latest. Each run adds the checked GitHub releases
/// (versions.json) and the confirmed CurseForge and Wago versions (from confirmed.json, on the sources), and keeps what
/// the previous file had, since the latest-only files can't rebuild it: per add-on, edition and source, the last
/// MaxPerSource files, none older than MaxDays. An add-on no longer listed goes. A checksum listed under two add-ons is
/// marked shared, so a reader treats it as no exact match.
/// </summary>
/// <summary>
/// ids.json, written by the generator and only ever added to: every add-on and author ID the catalog has published, with
/// what it belonged to, kept after the entry or author is gone, so an ID is never reused. An add-on: its GitHub repos,
/// CurseForge projects, main folder and repositories' permanent IDs; the same add-on coming back from one of its repositories
/// or projects gets its ID again, and a repo with only the name is held for the maintainer. An author:
/// the GitHub account it was made from, when it was.
/// </summary>
/// <summary>
/// renames.json: add-on IDs renamed before the 0.9.0 beta, each { from, to, repo, reason, date }. A rename is due while
/// from still belongs to repo (its ids.json record, else the previous catalog's entry): the entry, its ids.json record and its
/// file history (versions.json, checksums.json) move to to, and from is freed. Applied, it's a no-op kept as the record.
/// From the beta on, IDs never change.
/// </summary>
static class Renames
{
    public sealed record Rename(string From, string To, string Repo, bool ReusesId = false);

    public static List<Rename> Read(string path) => !File.Exists(path) ? [] : (JsonNode.Parse(File.ReadAllText(path))!["renames"]?.AsArray() ?? [])
        .OfType<JsonObject>().Select(r => new Rename(Generator.Str(r["from"])!, Generator.Str(r["to"])!, Generator.Str(r["repo"])!, r["reusesId"]?.GetValue<bool>() == true)).ToList();

    /// <summary>
    /// Old IDs never handed out again, so the published map stays unambiguous: every from, except one a later line
    /// takes back on purpose (reusesId, before the beta only).
    /// </summary>
    public static HashSet<string> Reserved(List<Rename> all) =>
        all.Select(r => r.From).Where(from => !all.Any(r => r.ReusesId && r.To == from)).ToHashSet(StringComparer.Ordinal);

    /// <summary>The renames still to apply, in order. One whose new ID is taken (and not freed by an earlier one) stops the run.</summary>
    public static List<Rename> Due(List<Rename> renames, JsonObject catalog, JsonObject? ids)
    {
        var entries = (catalog["addons"]?.AsArray() ?? []).OfType<JsonObject>().ToList();
        var due = new List<Rename>();
        for (var index = 0; index < renames.Count; index++)
        {
            var r = renames[index];
            if (!r.ReusesId && renames.Take(index).Any(p => p.From == r.To))
            {
                throw new InvalidOperationException($"renames.json: {r.To} was renamed before, so {r.From} can't take it (an old ID is never reused).");
            }
            bool Names(IEnumerable<string?> repos) => repos.Any(x => string.Equals(x, r.Repo, StringComparison.OrdinalIgnoreCase));
            var belongs = ids?["addons"]?[r.From] is JsonObject record
                ? Names((record["repos"]?.AsArray() ?? []).Select(x => Generator.Str(x)))
                : entries.FirstOrDefault(a => Generator.Str(a["id"]) == r.From) is { } entry
                    && Names((entry["sources"]?.AsArray() ?? []).Select(s => Generator.Str(s?["repo"])));
            if (!belongs)
            {
                continue;
            }
            // Taken, unless an earlier rename in the list frees it.
            if ((ids?["addons"]?[r.To] is not null || entries.Any(a => Generator.Str(a["id"]) == r.To)) && !due.Any(d => d.From == r.To) || due.Any(d => d.To == r.To))
            {
                throw new InvalidOperationException($"renames.json: {r.To} is taken, so {r.From} can't be renamed to it.");
            }
            due.Add(r);
        }
        return due;
    }

    /// <summary>
    /// catalog.json's renamed map: each old ID no entry has now, to the listed entry it became, following later renames of
    /// the new ID (a chain ends at the entry). An old ID taken again by another entry, or one whose entry is gone, is left out.
    /// </summary>
    public static JsonObject Map(List<Rename> all, IEnumerable<string> listedIds)
    {
        var listed = listedIds.ToHashSet(StringComparer.Ordinal);
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < all.Count; i++)
        {
            if (listed.Contains(all[i].From))
            {
                continue;
            }
            var (target, at) = (all[i].To, i);
            while (all.FindIndex(at + 1, r => r.From == target) is var next and >= 0)
            {
                (target, at) = (all[next].To, next);
            }
            if (listed.Contains(target))
            {
                map[all[i].From] = target;
            }
        }
        return new JsonObject(map.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value))));
    }

    /// <summary>Moves each due rename's old ID to its new one: the previous catalog's entry, its ids.json record and its versions.</summary>
    public static void Apply(JsonObject catalog, JsonObject? ids, JsonObject? versions, List<Rename> due)
    {
        foreach (var r in due)
        {
            foreach (var a in (catalog["addons"]?.AsArray() ?? []).OfType<JsonObject>().Where(a => Generator.Str(a["id"]) == r.From).ToList())
            {
                a["id"] = r.To;
            }
            MoveKeys(ids?["addons"] as JsonObject, [r]);
            MoveKeys(versions?["addons"] as JsonObject, [r]);
        }
    }

    /// <summary>Moves each due rename's key in an object keyed by add-on ID.</summary>
    public static void MoveKeys(JsonObject? byId, List<Rename> due)
    {
        foreach (var r in due)
        {
            if (byId?[r.From] is { } node)
            {
                byId.Remove(r.From);
                byId[r.To] = node;
            }
        }
    }

    /// <summary>The same for a file's text (its "addons"), as the writers read the last published file.</summary>
    public static string? MoveKeys(string? json, List<Rename> due)
    {
        if (json is null || due.Count == 0)
        {
            return json;
        }
        try
        {
            var o = JsonNode.Parse(json)!.AsObject();
            MoveKeys(o["addons"] as JsonObject, due);
            return o.ToJsonString();
        }
        catch (JsonException)
        {
            return json;
        }
    }
}

static class Ids
{
    public const int SchemaVersion = 1;

    public static IEnumerable<string> AddonIds(JsonObject? ids) => (ids?["addons"] as JsonObject ?? []).Select(a => a.Key);

    /// <summary>
    /// The ID a listing's add-on had before, and whether it's certainly the same add-on. The same repository (its permanent
    /// ID, whatever its name now) or CurseForge project is; a repo with the name only (another repository's ID, or none
    /// known on either side) isn't, since a name can be taken over. A folder alone is never enough: anyone can name a
    /// folder, and players' libraries follow the ID.
    /// </summary>
    /// <summary>False only when both the add-on's recorded repositories and the listing's repo have permanent IDs, and none is the same.</summary>
    public static bool SameRepository(JsonObject? ids, string id, Listing l) =>
        Generator.RepoId(l.Row) is not { } repoId || Longs(ids?["addons"]?[id]?["repoIds"]).ToList() is not { Count: > 0 } known || known.Contains(repoId);

    /// <summary>The repositories' permanent IDs recorded for an add-on ID.</summary>
    public static List<long> RepoIdsOf(JsonObject? ids, string id) => Longs(ids?["addons"]?[id]?["repoIds"]).ToList();

    static IEnumerable<long> Longs(JsonNode? n) => (n as JsonArray ?? []).Select(v => v is JsonValue j && j.TryGetValue<long>(out var x) ? x : 0).Where(x => x > 0);

    public static (string Id, bool Same)? Before(JsonObject? ids, Listing l)
    {
        var addons = (ids?["addons"] as JsonObject ?? []).OrderBy(a => a.Key, StringComparer.Ordinal).ToList();
        if (Generator.RepoId(l.Row) is { } repoId && addons.FirstOrDefault(a => Longs(a.Value?["repoIds"]).Contains(repoId)).Key is { } byRepo)
        {
            return (byRepo, true);
        }
        if (l.CurseForge is { } cf && addons.FirstOrDefault(a => Longs(a.Value?["curseforge"]).Contains(cf)).Key is { } byProject)
        {
            return (byProject, true);
        }
        return addons.FirstOrDefault(a => Strings(a.Value?["repos"]).Contains(l.Repo, StringComparer.OrdinalIgnoreCase)).Key is { } byName ? (byName, false) : null;
    }

    /// <summary>
    /// Author IDs used before with no GitHub account recorded, gone from the catalog and with no hand-written record:
    /// none is given out again.
    /// </summary>
    public static IEnumerable<string> UnboundAuthors(JsonObject? ids, JsonObject? published, JsonObject? curated) =>
        (ids?["authors"] as JsonObject ?? []).Where(a => a.Value?["githubId"] is null && !(published?.ContainsKey(a.Key) ?? false)
            && !(curated?.ContainsKey(a.Key) ?? false)).Select(a => a.Key);

    static List<string> Strings(JsonNode? node) => (node as JsonArray ?? []).Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList();

    /// <summary>The list with this run's IDs added (never one removed or changed), or null when nothing is new.</summary>
    public static string? Write(Result result, JsonObject? before)
    {
        var addons = (before?["addons"] as JsonObject)?.DeepClone().AsObject() ?? new JsonObject();
        foreach (var entry in result.Addons)
        {
            var id = Generator.Str(entry["id"])!;
            var record = addons[id] as JsonObject ?? (JsonObject)(addons[id] = new JsonObject());
            var (repos, cf, folders) = Generator.Keys(entry);
            Add(record, "repos", repos.Select(r => (JsonNode)JsonValue.Create(r)!), (a, b) => string.Equals(a.GetValue<string>(), b.GetValue<string>(), StringComparison.OrdinalIgnoreCase));
            Add(record, "curseforge", cf.Select(p => (JsonNode)JsonValue.Create(p)!), (a, b) => a.GetValue<int>() == b.GetValue<int>());
            Add(record, "folders", folders.Take(1).Select(f => (JsonNode)JsonValue.Create(f)!), (a, b) => string.Equals(a.GetValue<string>(), b.GetValue<string>(), StringComparison.OrdinalIgnoreCase));
            Add(record, "repoIds", result.RepoIds.TryGetValue(id, out var repoId) ? [JsonValue.Create(repoId)!] : [], (a, b) => a.GetValue<long>() == b.GetValue<long>());
        }
        var authors = (before?["authors"] as JsonObject)?.DeepClone().AsObject() ?? new JsonObject();
        foreach (var (id, author) in result.Authors)
        {
            var record = authors[id] as JsonObject ?? (JsonObject)(authors[id] = new JsonObject());
            if (record["githubId"] is null && author?["githubId"] is JsonValue g && g.TryGetValue<long>(out var account))
            {
                record["githubId"] = account;
            }
        }
        static JsonObject Sorted(JsonObject o) => new(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())));
        var (sortedAddons, sortedAuthors) = (Sorted(addons), Sorted(authors));
        if (before?["schemaVersion"] is JsonValue sv && sv.TryGetValue<int>(out var version) && version == SchemaVersion
            && JsonNode.DeepEquals(before["addons"], sortedAddons) && JsonNode.DeepEquals(before["authors"], sortedAuthors))
        {
            return null;
        }
        var root = new JsonObject { ["$schema"] = "./schema/ids.schema.json", ["schemaVersion"] = SchemaVersion, ["addons"] = sortedAddons, ["authors"] = sortedAuthors };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, IndentSize = 2, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
    }

    static void Add(JsonObject record, string key, IEnumerable<JsonNode> values, Func<JsonNode, JsonNode, bool> same)
    {
        var list = record[key] as JsonArray ?? (JsonArray)(record[key] = new JsonArray());
        foreach (var value in values)
        {
            if (!list.Any(v => v is not null && same(v, value)))
            {
                list.Add(value);
            }
        }
        if (list.Count == 0)
        {
            record.Remove(key);
        }
    }
}

/// <summary>
/// What helps a player find add-ons, checked before it's published: each entry's Similar list (from similar.json) and
/// the download orders (rankings, worked out by the run). Everything is cut to what the format allows: catalog IDs only,
/// never an entry naming itself, a reason in plain words, and no library trending or picked.
/// </summary>
/// <summary>
/// Popular and Trending, worked out from GitHub's public download counts by arithmetic alone, with the release check's
/// own downloads (checks.json's "fetched", by day) taken off. Only entries with download counts (one add-on to a repo)
/// are measured; the rest come after, in the app's order. Published under "all"; players' reports can add an edition's
/// own orders later.
/// - Popular: the total, less every download the check recorded making.
/// - Trending: the gain over the latest reading's week (from discovery's dated readings, downloadHistory), less the
///   check's downloads in between, per 7 days. An entry trends when that gain is well above the background every
///   add-on gets (the median over the catalog) in each of the last two weeks, so a jump from nothing is held back a week;
///   most gained for its size first. Libraries never trend (Finding drops them).
/// </summary>
static class Ranking
{
    /// <summary>Downloads a week above the background for the latest week, and for the week before it.</summary>
    public const double MinGain = 15, MinGainBefore = 5;
    public const int MinDays = 5, MaxTrending = 40;

    public sealed record Measure(string Id, long Popular, double? Gain, double? GainBefore, long Base, string? Day, DateOnly? First = null, bool Pickable = false);

    /// <summary>New this month's screens: an account this new is brand new; an add-on this old (first release) is established.</summary>
    public const int BrandNewOwnerDays = 30, EstablishedDays = 90, MinAgeDays = 7;

    /// <summary>The first release's day, when discovery read every release (the newest 100 hold them all).</summary>
    public static DateOnly? FirstRelease(JsonObject? row)
    {
        var count = row?["releases"]?["count"] is JsonValue c && c.TryGetValue<int>(out var n) ? n : 0;
        var days = (row?["releases"]?["days"] as JsonArray ?? []).Select(Generator.Str).OfType<string>()
            .Select(d => DateOnly.TryParseExact(d, "yyyy-MM-dd", out var day) ? day : (DateOnly?)null).OfType<DateOnly>().ToList();
        return count is > 0 and <= 100 && days.Count > 0 ? days.Min() : null;
    }

    /// <summary>
    /// Whether an entry may be New this month's pick: new by its first release (the "new" badge), listed from its GitHub
    /// release, never Check first (careful) or From players, and its owner's account not brand new unless the author
    /// already has an established add-on in the catalog.
    /// </summary>
    public static bool Pickable(JsonObject entry, DateOnly today, IReadOnlySet<string> establishedAuthors)
    {
        var trust = entry["trust"];
        if (!(trust?["badges"] as JsonArray ?? []).Any(b => Generator.Str(b) == "new") || trust?["careful"]?.GetValue<bool>() != false
            || entry["places"] is not null || (entry["sources"] as JsonArray ?? []).Any(s => Generator.Str(s?["namedBy"]) == "players")
            || !(entry["sources"] as JsonArray ?? []).Any(s => Generator.Str(s?["type"]) == "github"))
        {
            return false;
        }
        var brandNew = Generator.Str(trust?["ownerSince"]) is not { } since || !DateOnly.TryParseExact(since, "yyyy-MM-dd", out var owner)
            || today.DayNumber - owner.DayNumber < BrandNewOwnerDays;
        return !brandNew || (Generator.Str(entry["author"]) is { } author && establishedAuthors.Contains(author));
    }

    /// <summary>Authors with an add-on in the catalog whose repo is at least EstablishedDays old and that isn't new itself.</summary>
    public static HashSet<string> Established(List<JsonObject> addons, DateOnly today) => addons
        .Where(a => !(a["trust"]?["badges"] as JsonArray ?? []).Any(b => Generator.Str(b) == "new")
            && Generator.Str(a["trust"]?["repoSince"]) is { } since && DateOnly.TryParseExact(since, "yyyy-MM-dd", out var day) && today.DayNumber - day.DayNumber >= EstablishedDays)
        .Select(a => Generator.Str(a["author"])).OfType<string>().ToHashSet(StringComparer.Ordinal);

    static DateOnly Day(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The check's downloads by day for a repo, from its checks.json row.</summary>
    public static Dictionary<DateOnly, long> Fetched(JsonObject? check)
    {
        var days = new Dictionary<DateOnly, long>();
        foreach (var (d, n) in check?["fetched"] as JsonObject ?? [])
        {
            if (DateOnly.TryParseExact(d, "yyyy-MM-dd", out var day) && n is JsonValue v && v.TryGetValue<long>(out var count) && count > 0)
            {
                days[day] = count;
            }
        }
        return days;
    }

    /// <summary>
    /// The gain per 7 days up to reading <paramref name="end"/>, from the latest reading at least MinDays before it, less
    /// the check's downloads after that reading up to this one; with the index of the reading it started from.
    /// </summary>
    public static (double Rate, int From)? Gain(List<(DateOnly Day, long Total)> readings, int end, Dictionary<DateOnly, long> fetched)
    {
        for (var j = end - 1; j >= 0; j--)
        {
            var days = readings[end].Day.DayNumber - readings[j].Day.DayNumber;
            if (days >= MinDays)
            {
                var ours = fetched.Where(f => f.Key > readings[j].Day && f.Key <= readings[end].Day).Sum(f => f.Value);
                return (Math.Max(0, readings[end].Total - readings[j].Total - ours) * 7.0 / days, j);
            }
        }
        return null;
    }

    public static Measure? MeasureOf(JsonObject entry, JsonObject? row, JsonObject? check)
    {
        if (entry["downloads"]?["total"] is not JsonValue t || !t.TryGetValue<long>(out var total))
        {
            return null;
        }
        var fetched = Fetched(check);
        var readings = (row?["downloadHistory"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(h => Generator.Str(h["day"]) is not null && h["total"] is JsonValue)
            .Select(h => (Day: Day(Generator.Str(h["day"])!), Total: h["total"]!.GetValue<long>())).OrderBy(h => h.Day).ToList();
        // An entry with warning signs (a brand-new owner account, a single release) is measured for Popular but never
        // trends: that's where scripted downloads would come from.
        var warned = (entry["trust"]?["warnings"] as JsonArray ?? []).Any(w => Generator.Str(w) is "new-owner" or "single-release");
        var latest = readings.Count > 0 && !warned ? Gain(readings, readings.Count - 1, fetched) : null;
        var before = latest is { } l ? Gain(readings, l.From, fetched) : null;
        return new(Generator.Str(entry["id"])!, Math.Max(0, total - fetched.Values.Sum()), latest?.Rate, before?.Rate,
            latest is { } from ? readings[from.From].Total : total, readings.Count > 0 ? readings[^1].Day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : null);
    }

    /// <summary>The orders from the measures; null when nothing could be measured.</summary>
    public static JsonObject? Orders(List<Measure> measures, string fallbackDay)
    {
        if (measures.Count == 0)
        {
            return null;
        }
        var gains = measures.Where(m => m.Gain is not null).Select(m => m.Gain!.Value).Order().ToList();
        var background = gains.Count == 0 ? 0 : gains[gains.Count / 2];
        var popular = measures.OrderByDescending(m => m.Popular).ThenBy(m => m.Id, StringComparer.Ordinal).Select(m => (JsonNode)m.Id).ToArray();
        var trending = measures
            .Where(m => m.Gain - background >= MinGain && m.GainBefore - background >= MinGainBefore)
            .OrderByDescending(m => (m.Gain!.Value - background) / Math.Sqrt(m.Base + 100)).ThenBy(m => m.Id, StringComparer.Ordinal)
            .Take(MaxTrending).Select(m => (JsonNode)m.Id).ToArray();
        var asOf = measures.Select(m => m.Day).OfType<string>().DefaultIfEmpty(fallbackDay).Max(StringComparer.Ordinal)!;
        // New this month: the screened new add-ons ranked by downloads for their age (at least a week), a handful.
        var asOfDay = Day(asOf);
        var pick = measures.Where(m => m.Pickable && m.First is not null)
            .OrderByDescending(m => m.Popular / (double)Math.Max(MinAgeDays, asOfDay.DayNumber - m.First!.Value.DayNumber)).ThenBy(m => m.Id, StringComparer.Ordinal)
            .Take(Finding.MaxPick).Select(m => (JsonNode)m.Id).ToArray();
        return new JsonObject
        {
            ["all"] = new JsonObject { ["asOf"] = asOf, ["popular"] = new JsonArray(popular), ["trending"] = new JsonArray(trending), ["newPick"] = new JsonArray(pick) },
        };
    }

    public static JsonObject? Compute(List<JsonObject> addons, Dictionary<string, JsonObject> candidates, List<JsonObject> checks)
    {
        var checkByRepo = checks.Where(c => Generator.Str(c["repo"]) is not null && c["tagPrefix"] is null)
            .GroupBy(c => Generator.Str(c["repo"])!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var rowByRepo = new Dictionary<string, JsonObject>(candidates, StringComparer.OrdinalIgnoreCase);
        var measures = new List<Measure>();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var established = Established(addons, today);
        foreach (var entry in addons)
        {
            var repo = (entry["sources"] as JsonArray ?? []).OfType<JsonObject>().Where(s => Generator.Str(s["type"]) == "github" && s["tagPrefix"] is null)
                .Select(s => Generator.Str(s["repo"])).FirstOrDefault(r => r is not null);
            if (repo is not null && MeasureOf(entry, rowByRepo.GetValueOrDefault(repo), checkByRepo.GetValueOrDefault(repo)) is { } m)
            {
                measures.Add(m with { First = FirstRelease(rowByRepo.GetValueOrDefault(repo)), Pickable = Pickable(entry, today, established) });
            }
        }
        return Orders(measures, DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }
}

/// <summary>
/// The version an author tagged on GitHub, for an entry tied to its repo (by the repo's permanent ID) whose releases have
/// nothing to download. Only where the tag clearly is the version: the packager's .pkgmeta with a main .toc whose Version
/// is @project-version@ (filled from the tag, then only one shaped like a version), or a tag named as the main .toc's
/// Version. Never an alpha or beta tag.
/// From discovery's row (its newest tags with their dates), so it costs no request of its own. Says what the author
/// tagged and when, never that a page has it.
/// </summary>
static class Tagged
{
    public static JsonObject? From(JsonObject? row, JsonNode? repoId, DateTime? now = null)
    {
        if (row is null || repoId is not JsonValue v || !long.TryParse(v.ToJsonString(), out var id) || Generator.RepoId(row) != id)
        {
            return null;
        }
        var tags = (row["tags"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(t => (Name: Generator.Str(t["name"]), Date: Generator.Str(t["date"])))
            // A commit's date is the committer's to set: one dated ahead of today is ignored, so it can't pass as the newest.
            .Where(t => t.Name is not null && t.Date is { Length: >= 10 } && !PreRelease(t.Name)
                && string.CompareOrdinal(t.Date[..10], (now ?? DateTime.UtcNow).AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) <= 0)
            .OrderByDescending(t => t.Date, StringComparer.Ordinal).ToList();
        var version = Generator.Str(row["toc"]?["version"])?.Trim();
        var packaged = row["pkgmeta"]?.GetValue<bool>() == true && version == "@project-version@";
        // The packager's tag only when it's shaped like a version ("1.2", "v1.2"): never a data or another add-on's tag.
        var tag = packaged ? tags.FirstOrDefault(t => Regex.IsMatch(t.Name!, @"^[vV]?\d")) : tags.FirstOrDefault(t => version is not null && Plain(t.Name!) == Plain(version));
        return tag.Name is null ? null : new JsonObject { ["version"] = Plain(tag.Name), ["date"] = tag.Date![..10] };
    }

    /// <summary>
    /// A tag that looks like a pre-release (tags carry no pre-release flag): alpha, beta, rc, pre, dev, test or nightly
    /// anywhere in its name, or a version with a hyphenated suffix ("1.2-rc1", "v2.0.0-b3").
    /// </summary>
    public static bool PreRelease(string name) =>
        Regex.IsMatch(name, "alpha|beta|rc|pre|dev|test|nightly", RegexOptions.IgnoreCase) || Regex.IsMatch(name, @"^[vV]?\d+(\.\d+)*-.");

    /// <summary>A tag's version without a leading v ("v1.2" is 1.2).</summary>
    static string Plain(string name) => name.Length > 1 && name[0] is 'v' or 'V' && char.IsDigit(name[1]) ? name[1..] : name;
}

static class Finding
{
    public const int MaxSimilar = 4, MaxReason = 80, MaxPick = 8;
    public const string LibraryTag = "addon-dev";

    public static void Apply(Result result, JsonObject? similar, JsonObject? rankings, JsonObject? editions)
    {
        var listed = result.Addons.Select(a => Generator.Str(a["id"])!).ToHashSet(StringComparer.Ordinal);
        foreach (var entry in result.Addons)
        {
            var id = Generator.Str(entry["id"])!;
            entry.Remove("similar");
            // A similar.json row ({ similar, fingerprint, shortlist }), or the list itself.
            var row = similar?["addons"]?[id];
            if (Similar(row is JsonObject o ? o["similar"] : row, id, listed) is { Count: > 0 } list)
            {
                entry["similar"] = list;
            }
        }
        result.Rankings = Rankings(rankings, result.Addons, editions);
    }

    /// <summary>A reason the app can show as it is: plain words, no link, no markup, one line, not too long.</summary>
    public static bool PlainReason(string? why) => why is { Length: > 0 and <= MaxReason } w && w.Trim() == w
        && !w.Contains("://", StringComparison.Ordinal) && !w.Contains("www.", StringComparison.OrdinalIgnoreCase)
        && !w.Any(c => c is '<' or '>' or '[' or ']' or '`' or '*' or '#' or '|' || char.IsControl(c));

    public static JsonArray Similar(JsonNode? raw, string self, IReadOnlySet<string> listed)
    {
        var list = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal) { self };
        foreach (var item in (raw as JsonArray ?? []).OfType<JsonObject>())
        {
            if (list.Count == MaxSimilar)
            {
                break;
            }
            if (Generator.Str(item["id"]) is { } other && listed.Contains(other) && Generator.Str(item["why"]) is { } why && PlainReason(why) && seen.Add(other))
            {
                list.Add(new JsonObject { ["id"] = other, ["why"] = why });
            }
        }
        return list;
    }

    /// <summary>
    /// The orders by edition key ("all", or an edition the catalog covers): IDs of entries listed for that key, each
    /// once; never a library in trending or the pick; the pick cut to a handful. Null when there's nothing.
    /// </summary>
    public static JsonObject? Rankings(JsonObject? raw, IReadOnlyList<JsonObject> addons, JsonObject? editions)
    {
        if (raw is null)
        {
            return null;
        }
        var result = new JsonObject();
        foreach (var (key, value) in raw.OrderBy(p => p.Key == "all" ? "" : p.Key, StringComparer.Ordinal))
        {
            if (value is not JsonObject block || (key != "all" && !(editions?.ContainsKey(key) ?? false)))
            {
                continue;
            }
            var inKey = addons.Where(a => key == "all" || (a["editions"] as JsonObject)?.ContainsKey(key) == true).ToList();
            var ids = inKey.Select(a => Generator.Str(a["id"])!).ToHashSet(StringComparer.Ordinal);
            var libraries = inKey.Where(a => Generator.Strings(a["tags"]).Contains(LibraryTag)).Select(a => Generator.Str(a["id"])!).ToHashSet(StringComparer.Ordinal);
            JsonArray Ids(string name, bool noLibraries, int max)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var kept = (block[name] as JsonArray ?? []).Select(Generator.Str).OfType<string>()
                    .Where(id => ids.Contains(id) && !(noLibraries && libraries.Contains(id)) && seen.Add(id)).Take(max);
                return new JsonArray(kept.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray());
            }
            var asOf = Generator.Str(block["asOf"]);
            if (asOf is null || !DateOnly.TryParseExact(asOf, "yyyy-MM-dd", out _))
            {
                continue;
            }
            result[key] = new JsonObject
            {
                ["asOf"] = asOf,
                ["popular"] = Ids("popular", false, int.MaxValue),
                ["trending"] = Ids("trending", true, int.MaxValue),
                ["newPick"] = Ids("newPick", true, MaxPick),
            };
        }
        return result.Count > 0 ? result : null;
    }
}

static class Checksums
{
    public const int SchemaVersion = 1, MaxPerSource = 10, MaxDays = 365;

    public sealed record Row(string Sha256, string Edition, string Source, string Version, string Date);

    /// <summary>The files this run knows of, by add-on: GitHub releases from versions.json, confirmed versions from the sources.</summary>
    public static Dictionary<string, List<Row>> Current(Result result, JsonObject catalog, DateOnly today)
    {
        var rows = new Dictionary<string, List<Row>>(StringComparer.Ordinal);
        void Add(string id, Row row) => (rows.TryGetValue(id, out var list) ? list : rows[id] = []).Add(row);
        foreach (var (id, editions) in Versions.Addons(result, catalog))
        {
            foreach (var (edition, node) in editions!.AsObject())
            {
                var published = Generator.Str(node?["published"]);
                Add(id, new(Generator.Str(node?["sha256"])!, edition, "github", Generator.Str(node?["release"]) ?? "",
                    published is { Length: 10 } ? published : today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
            }
        }
        foreach (var entry in result.Addons)
        {
            var id = entry["id"]!.GetValue<string>();
            foreach (var source in entry["sources"]?.AsArray().OfType<JsonObject>() ?? [])
            {
                foreach (var (edition, node) in source["confirmed"] as JsonObject ?? [])
                {
                    if (Generator.Str(node?["sha256"]) is { } sha && Generator.Str(node?["date"]) is { } date)
                    {
                        Add(id, new(sha, edition, Generator.Str(source["type"])!, Generator.Str(node?["version"]) ?? "", date));
                    }
                }
            }
        }
        return rows;
    }

    /// <summary>The history: the previous one's rows for listed add-ons, with this run's added, bounded and marked.</summary>
    public static JsonObject Addons(Dictionary<string, List<Row>> current, JsonObject? previous, IEnumerable<string> listed, DateOnly today)
    {
        var ids = listed.ToHashSet(StringComparer.Ordinal);
        var oldest = today.AddDays(-MaxDays).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var all = new Dictionary<string, List<Row>>(StringComparer.Ordinal);
        foreach (var (id, node) in previous?["addons"] as JsonObject ?? [])
        {
            if (ids.Contains(id))
            {
                all[id] = (node as JsonArray ?? []).OfType<JsonObject>().Where(r => Generator.Str(r["sha256"]) is not null)
                    .Select(r => new Row(Generator.Str(r["sha256"])!, Generator.Str(r["edition"]) ?? "", Generator.Str(r["source"]) ?? "",
                        Generator.Str(r["version"]) ?? "", Generator.Str(r["date"]) ?? "")).ToList();
            }
        }
        foreach (var (id, rows) in current.Where(c => ids.Contains(c.Key)))
        {
            var list = all.TryGetValue(id, out var l) ? l : all[id] = [];
            // A file already known keeps the day it was first seen.
            list.AddRange(rows.Where(r => !list.Any(k => k.Sha256 == r.Sha256 && k.Edition == r.Edition && k.Source == r.Source)));
        }
        var kept = all.ToDictionary(a => a.Key, a => a.Value
            .Where(r => string.CompareOrdinal(r.Date, oldest) >= 0)
            .GroupBy(r => (r.Edition, r.Source))
            .SelectMany(g => g.OrderByDescending(r => r.Date, StringComparer.Ordinal).Take(MaxPerSource))
            .OrderByDescending(r => r.Date, StringComparer.Ordinal).ThenBy(r => r.Edition, StringComparer.Ordinal)
            .ThenBy(r => r.Source, StringComparer.Ordinal).ThenBy(r => r.Sha256, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var owners = kept.SelectMany(k => k.Value.Select(r => (r.Sha256, Id: k.Key))).Distinct()
            .GroupBy(r => r.Sha256).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var addons = new JsonObject();
        foreach (var (id, rows) in kept.Where(k => k.Value.Count > 0).OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            addons[id] = new JsonArray(rows.Select(r =>
            {
                var row = new JsonObject { ["sha256"] = r.Sha256, ["edition"] = r.Edition, ["source"] = r.Source, ["version"] = r.Version, ["date"] = r.Date };
                if (owners.Contains(r.Sha256))
                {
                    row["shared"] = true;
                }
                return (JsonNode)row;
            }).ToArray());
        }
        return addons;
    }

    /// <summary>The new checksums.json, or null when nothing changed (then it isn't rewritten).</summary>
    public static string? Write(Result result, JsonObject catalog, string? previous, DateOnly today)
    {
        JsonObject? before = null;
        try
        {
            before = previous is null ? null : JsonNode.Parse(previous) as JsonObject;
        }
        catch (JsonException)
        {
        }
        var addons = Addons(Current(result, catalog, today), before, result.Addons.Select(a => a["id"]!.GetValue<string>()), today);
        if (before?["schemaVersion"]?.GetValue<int>() == SchemaVersion && JsonNode.DeepEquals(before["addons"], addons))
        {
            return null;
        }
        var root = new JsonObject { ["$schema"] = "./schema/checksums.schema.json", ["schemaVersion"] = SchemaVersion, ["addons"] = addons };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, IndentSize = 2, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
    }
}

/// <summary>
/// JPEG, for add-ons whose icon is one: baseline or progressive Huffman coding, greyscale or YCbCr (RGB when Adobe's
/// marker says so), any sampling up to 4x4, restart intervals. Null for anything else (arithmetic or lossless coding,
/// 12-bit, CMYK) or larger than the limit. Every read is bounds-checked: a damaged file throws, and the caller leaves it out.
/// </summary>
static class Jpeg
{
    static readonly int[] ZigZag = [0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63];
    static readonly double[] Cosines = Enumerable.Range(0, 64)
        .Select(i => (i % 8 == 0 ? Math.Sqrt(0.5) : 1) * Math.Cos((2 * (i / 8) + 1) * (i % 8) * Math.PI / 16)).ToArray(); // [x * 8 + u]
    const int MostScans = 100;

    sealed class Table
    {
        public readonly int[] MaxCode = new int[17], ValPtr = new int[17], MinCode = new int[17];
        public byte[] Values = [];
    }

    sealed class Part
    {
        public int Id, H, V, Quant, Dc, Ac, Pred, BlocksWide, BlocksHigh, LineBlocks;
        public short[] Coefficients = []; // each block's 64, in zigzag order
    }

    /// <summary>The entropy-coded bits, with 0xFF 0x00 unstuffed; at a marker it gives zeros, as decoders do.</summary>
    sealed class Reader(byte[] d, int at)
    {
        public int At = at;
        int bits, count;
        bool marker;

        public int Bit()
        {
            if (count == 0)
            {
                if (marker || At >= d.Length)
                {
                    marker = true;
                    return 0;
                }
                var b = d[At];
                if (b == 0xFF)
                {
                    if (At + 1 >= d.Length || d[At + 1] != 0)
                    {
                        marker = true;
                        return 0;
                    }
                    At += 2;
                }
                else
                {
                    At++;
                }
                bits = b;
                count = 8;
            }
            count--;
            return (bits >> count) & 1;
        }

        public int Bits(int n)
        {
            var v = 0;
            for (var i = 0; i < n; i++)
            {
                v = (v << 1) | Bit();
            }
            return v;
        }

        public int Extend(int size)
        {
            if (size > 15)
            {
                throw new InvalidDataException("coefficient size");
            }
            if (size == 0)
            {
                return 0;
            }
            var v = Bits(size);
            return v < 1 << (size - 1) ? v - (1 << size) + 1 : v;
        }

        public int Decode(Table t)
        {
            var code = 0;
            for (var length = 1; length <= 16; length++)
            {
                code = (code << 1) | Bit();
                if (code <= t.MaxCode[length])
                {
                    var i = t.ValPtr[length] + code - t.MinCode[length];
                    return i >= 0 && i < t.Values.Length ? t.Values[i] : throw new InvalidDataException("Huffman value");
                }
            }
            throw new InvalidDataException("Huffman code");
        }

        /// <summary>Past the next restart marker, with no bits left over.</summary>
        public void Restart()
        {
            count = 0;
            marker = false;
            while (At + 1 < d.Length && !(d[At] == 0xFF && d[At + 1] is >= 0xD0 and <= 0xD7))
            {
                At++;
            }
            At += 2;
        }
    }

    public static (int Width, int Height, byte[] Rgba)? Decode(byte[] d, int max)
    {
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8)
        {
            return null;
        }
        var quant = new int[]?[4];
        var dcTables = new Table?[4];
        var acTables = new Table?[4];
        Part[] parts = [];
        int w = 0, h = 0, hMax = 1, vMax = 1, mcusWide = 0, mcusHigh = 0, restart = 0, scans = 0;
        bool progressive = false, rgb = false;
        var at = 2;
        while (at + 4 <= d.Length)
        {
            if (d[at] != 0xFF || d[at + 1] is 0xFF or 0x00 || d[at + 1] is >= 0xD0 and <= 0xD7)
            {
                at++; // fill bytes and stray restart markers
                continue;
            }
            var marker = d[at + 1];
            if (marker == 0xD9)
            {
                break;
            }
            var length = (d[at + 2] << 8) | d[at + 3];
            int start = at + 4, end = at + 2 + length;
            if (length < 2 || end > d.Length)
            {
                throw new InvalidDataException("segment length");
            }
            switch (marker)
            {
                case 0xDB:
                    for (var p = start; p < end;)
                    {
                        int wide = d[p] >> 4, id = d[p] & 15;
                        p++;
                        if (id > 3 || wide > 1)
                        {
                            throw new InvalidDataException("quantization table");
                        }
                        var q = new int[64];
                        for (var k = 0; k < 64; k++, p += wide + 1)
                        {
                            q[k] = wide == 0 ? d[p] : (d[p] << 8) | d[p + 1];
                        }
                        quant[id] = q;
                    }
                    break;
                case 0xC4:
                    for (var p = start; p < end;)
                    {
                        int type = d[p] >> 4, id = d[p] & 15;
                        if (type > 1 || id > 3)
                        {
                            throw new InvalidDataException("Huffman table");
                        }
                        var counts = d.AsSpan(p + 1, 16).ToArray();
                        var total = counts.Sum(c => c);
                        var table = new Table { Values = d.AsSpan(p + 17, total).ToArray() };
                        p += 17 + total;
                        for (int length2 = 1, code = 0, k = 0; length2 <= 16; length2++, code <<= 1)
                        {
                            table.ValPtr[length2] = k;
                            table.MinCode[length2] = code;
                            code += counts[length2 - 1];
                            k += counts[length2 - 1];
                            table.MaxCode[length2] = counts[length2 - 1] > 0 ? code - 1 : -1;
                        }
                        (type == 0 ? dcTables : acTables)[id] = table;
                    }
                    break;
                case 0xDD:
                    restart = (d[start] << 8) | d[start + 1];
                    break;
                case 0xEE:
                    rgb = length >= 14 && d.AsSpan(start, 5).SequenceEqual("Adobe"u8) && d[start + 11] == 0;
                    break;
                case 0xC0 or 0xC1 or 0xC2:
                    if (parts.Length > 0 || d[start] != 8)
                    {
                        return null; // a second frame, or not 8-bit
                    }
                    progressive = marker == 0xC2;
                    h = (d[start + 1] << 8) | d[start + 2];
                    w = (d[start + 3] << 8) | d[start + 4];
                    var n = d[start + 5];
                    if (w <= 0 || h <= 0 || w > max || h > max || n is not (1 or 3))
                    {
                        return null;
                    }
                    parts = new Part[n];
                    for (var i = 0; i < n; i++)
                    {
                        var p = start + 6 + i * 3;
                        parts[i] = new Part { Id = d[p], H = d[p + 1] >> 4, V = d[p + 1] & 15, Quant = d[p + 2] };
                        if (parts[i].H is < 1 or > 4 || parts[i].V is < 1 or > 4 || parts[i].Quant > 3)
                        {
                            return null;
                        }
                    }
                    hMax = parts.Max(c => c.H);
                    vMax = parts.Max(c => c.V);
                    mcusWide = (w + 8 * hMax - 1) / (8 * hMax);
                    mcusHigh = (h + 8 * vMax - 1) / (8 * vMax);
                    foreach (var c in parts)
                    {
                        c.BlocksWide = ((w * c.H + hMax - 1) / hMax + 7) / 8;
                        c.BlocksHigh = ((h * c.V + vMax - 1) / vMax + 7) / 8;
                        c.LineBlocks = mcusWide * c.H;
                        c.Coefficients = new short[c.LineBlocks * mcusHigh * c.V * 64];
                    }
                    break;
                case >= 0xC3 and <= 0xCF:
                    return null; // lossless, hierarchical or arithmetic coding
                case 0xDA:
                    if (parts.Length == 0 || ++scans > MostScans)
                    {
                        return null;
                    }
                    var count = d[start];
                    if (count is < 1 or > 4 || start + 4 + count * 2 > end)
                    {
                        throw new InvalidDataException("scan header");
                    }
                    var scan = new List<Part>();
                    for (var i = 0; i < count; i++)
                    {
                        var p = start + 1 + i * 2;
                        var c = parts.FirstOrDefault(x => x.Id == d[p]) ?? throw new InvalidDataException("scan component");
                        (c.Dc, c.Ac) = (d[p + 1] >> 4, d[p + 1] & 15);
                        if (c.Dc > 3 || c.Ac > 3)
                        {
                            throw new InvalidDataException("scan tables");
                        }
                        scan.Add(c);
                    }
                    var s0 = start + 1 + count * 2;
                    int ss = d[s0], se = d[s0 + 1], ah = d[s0 + 2] >> 4, al = d[s0 + 2] & 15;
                    if (!progressive)
                    {
                        (ss, se, ah, al) = (0, 63, 0, 0);
                    }
                    else if (ss > se || se > 63 || al > 13 || (ss == 0 && se != 0) || (ss > 0 && count != 1))
                    {
                        throw new InvalidDataException("progressive scan");
                    }
                    at = Scan(d, end, scan, dcTables, acTables, restart, progressive, ss, se, ah, al, mcusWide, mcusHigh);
                    continue;
            }
            at = end;
        }
        return parts.Length == 0 ? null : Pixels(parts, quant, w, h, hMax, vMax, rgb);
    }

    /// <summary>One scan's coefficients; returns where its next marker is.</summary>
    static int Scan(byte[] d, int at, List<Part> scan, Table?[] dcTables, Table?[] acTables, int restart, bool progressive,
        int ss, int se, int ah, int al, int mcusWide, int mcusHigh)
    {
        var r = new Reader(d, at);
        int eobrun = 0, state = 0, next = 0, pending = 0;
        foreach (var c in scan)
        {
            c.Pred = 0;
        }
        var single = scan.Count == 1;
        var total = single ? scan[0].BlocksWide * scan[0].BlocksHigh : mcusWide * mcusHigh;
        for (var m = 0; m < total; m++)
        {
            if (restart > 0 && m > 0 && m % restart == 0)
            {
                r.Restart();
                (eobrun, state) = (0, 0);
                foreach (var c in scan)
                {
                    c.Pred = 0;
                }
            }
            if (single)
            {
                Block(scan[0], m / scan[0].BlocksWide, m % scan[0].BlocksWide);
                continue;
            }
            foreach (var c in scan)
            {
                for (var v = 0; v < c.V; v++)
                {
                    for (var hh = 0; hh < c.H; hh++)
                    {
                        Block(c, m / mcusWide * c.V + v, m % mcusWide * c.H + hh);
                    }
                }
            }
        }
        var p = r.At;
        while (p + 1 < d.Length && !(d[p] == 0xFF && d[p + 1] != 0 && d[p + 1] is not (>= 0xD0 and <= 0xD7)))
        {
            p++;
        }
        return p;

        void Block(Part c, int row, int col)
        {
            var z = c.Coefficients;
            var o = (row * c.LineBlocks + col) * 64;
            var dc = dcTables[c.Dc];
            var ac = acTables[c.Ac];
            if (!progressive || (ss == 0 && ah == 0))
            {
                c.Pred += r.Extend(r.Decode(dc ?? throw new InvalidDataException("no DC table"))) << al;
                z[o] = (short)c.Pred;
                if (progressive)
                {
                    return;
                }
                for (var k = 1; k < 64;)
                {
                    var rs = r.Decode(ac ?? throw new InvalidDataException("no AC table"));
                    int s = rs & 15, run = rs >> 4;
                    if (s == 0)
                    {
                        if (run < 15)
                        {
                            break;
                        }
                        k += 16;
                        continue;
                    }
                    k += run;
                    if (k > 63)
                    {
                        throw new InvalidDataException("coefficient index");
                    }
                    z[o + k++] = (short)r.Extend(s);
                }
            }
            else if (ss == 0)
            {
                if (r.Bit() == 1)
                {
                    z[o] |= (short)(1 << al);
                }
            }
            else if (ah == 0)
            {
                if (eobrun > 0)
                {
                    eobrun--;
                    return;
                }
                for (var k = ss; k <= se;)
                {
                    var rs = r.Decode(ac ?? throw new InvalidDataException("no AC table"));
                    int s = rs & 15, run = rs >> 4;
                    if (s == 0)
                    {
                        if (run < 15)
                        {
                            eobrun = r.Bits(run) + (1 << run) - 1;
                            break;
                        }
                        k += 16;
                        continue;
                    }
                    k += run;
                    if (k > 63)
                    {
                        throw new InvalidDataException("coefficient index");
                    }
                    z[o + k++] = (short)(r.Extend(s) * (1 << al));
                }
            }
            else
            {
                // Refinement: a bit for each coefficient already nonzero, and newly nonzero ones of size 1.
                for (var k = ss; k <= se;)
                {
                    var i = o + k;
                    switch (state)
                    {
                        case 0:
                            var rs = r.Decode(ac ?? throw new InvalidDataException("no AC table"));
                            int s = rs & 15, run = rs >> 4;
                            if (s == 0)
                            {
                                if (run < 15)
                                {
                                    eobrun = r.Bits(run) + (1 << run);
                                    state = 4;
                                }
                                else
                                {
                                    (pending, state) = (16, 1);
                                }
                            }
                            else
                            {
                                if (s != 1)
                                {
                                    throw new InvalidDataException("refinement size");
                                }
                                next = r.Extend(1);
                                (pending, state) = (run, run > 0 ? 2 : 3);
                            }
                            continue;
                        case 1 or 2:
                            if (z[i] != 0)
                            {
                                z[i] += (short)((z[i] < 0 ? -1 : 1) * (r.Bit() << al));
                            }
                            else if (--pending == 0)
                            {
                                state = state == 2 ? 3 : 0;
                            }
                            break;
                        case 3:
                            if (z[i] != 0)
                            {
                                z[i] += (short)((z[i] < 0 ? -1 : 1) * (r.Bit() << al));
                            }
                            else
                            {
                                z[i] = (short)(next * (1 << al));
                                state = 0;
                            }
                            break;
                        default:
                            if (z[i] != 0)
                            {
                                z[i] += (short)((z[i] < 0 ? -1 : 1) * (r.Bit() << al));
                            }
                            break;
                    }
                    k++;
                }
                if (state == 4 && --eobrun == 0)
                {
                    state = 0;
                }
            }
        }
    }

    static (int Width, int Height, byte[] Rgba) Pixels(Part[] parts, int[]?[] quant, int w, int h, int hMax, int vMax, bool rgb)
    {
        var planes = new byte[parts.Length][];
        var block = new double[64];
        var rows = new double[64];
        for (var n = 0; n < parts.Length; n++)
        {
            var c = parts[n];
            var q = quant[c.Quant] ?? throw new InvalidDataException("no quantization table");
            var stride = c.LineBlocks * 8;
            var blocks = c.Coefficients.Length / 64;
            var plane = planes[n] = new byte[blocks * 64];
            for (var b = 0; b < blocks; b++)
            {
                for (var k = 0; k < 64; k++)
                {
                    block[ZigZag[k]] = c.Coefficients[b * 64 + k] * q[k];
                }
                for (var v = 0; v < 8; v++)
                {
                    for (var x = 0; x < 8; x++)
                    {
                        var sum = 0.0;
                        for (var u = 0; u < 8; u++)
                        {
                            sum += block[v * 8 + u] * Cosines[x * 8 + u];
                        }
                        rows[v * 8 + x] = sum;
                    }
                }
                int top = b / c.LineBlocks * 8, left = b % c.LineBlocks * 8;
                for (var y = 0; y < 8; y++)
                {
                    for (var x = 0; x < 8; x++)
                    {
                        var sum = 0.0;
                        for (var v = 0; v < 8; v++)
                        {
                            sum += rows[v * 8 + x] * Cosines[y * 8 + v];
                        }
                        plane[(top + y) * stride + left + x] = (byte)Math.Clamp((int)Math.Round(sum / 4 + 128), 0, 255);
                    }
                }
            }
        }
        var rgba = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                int Sample(int n) => parts[n].H == hMax && parts[n].V == vMax
                    ? planes[n][y * parts[n].LineBlocks * 8 + x]
                    : Blend(planes[n], parts[n].LineBlocks * 8, (parts[n].BlocksWide * 8, parts[n].BlocksHigh * 8),
                        (x + 0.5) * parts[n].H / hMax - 0.5, (y + 0.5) * parts[n].V / vMax - 0.5);
                var t = (y * w + x) * 4;
                if (parts.Length == 1)
                {
                    rgba[t] = rgba[t + 1] = rgba[t + 2] = (byte)Sample(0);
                }
                else if (rgb)
                {
                    (rgba[t], rgba[t + 1], rgba[t + 2]) = ((byte)Sample(0), (byte)Sample(1), (byte)Sample(2));
                }
                else
                {
                    double luma = Sample(0), cb = Sample(1) - 128, cr = Sample(2) - 128;
                    rgba[t] = (byte)Math.Clamp((int)Math.Round(luma + 1.402 * cr), 0, 255);
                    rgba[t + 1] = (byte)Math.Clamp((int)Math.Round(luma - 0.344136 * cb - 0.714136 * cr), 0, 255);
                    rgba[t + 2] = (byte)Math.Clamp((int)Math.Round(luma + 1.772 * cb), 0, 255);
                }
                rgba[t + 3] = 255;
            }
        }
        return (w, h, rgba);

        // A subsampled component between its samples (bilinear, centred), as decoders upsample colour.
        static int Blend(byte[] plane, int stride, (int Width, int Height) size, double sx, double sy)
        {
            sx = Math.Clamp(sx, 0, size.Width - 1);
            sy = Math.Clamp(sy, 0, size.Height - 1);
            int x0 = (int)sx, y0 = (int)sy, x1 = Math.Min(x0 + 1, size.Width - 1), y1 = Math.Min(y0 + 1, size.Height - 1);
            double fx = sx - x0, fy = sy - y0;
            var top = plane[y0 * stride + x0] * (1 - fx) + plane[y0 * stride + x1] * fx;
            var bottom = plane[y1 * stride + x0] * (1 - fx) + plane[y1 * stride + x1] * fx;
            return (int)Math.Round(top * (1 - fy) + bottom * fy);
        }
    }
}

/// <summary>
/// Where an entry's icon may come from: an image in the release file (<see cref="Path"/> in the zip at <see cref="Url"/>)
/// or a file in its repo (<see cref="Url"/> alone). A large source must be big and square enough, and is shrunk.
/// </summary>
sealed record IconSource(string Url, string? Path, string Kind, bool Large)
{
    public string Key => Path is null ? Url : Url + "#" + Path;
}

/// <summary>
/// Icons from the add-on's own files (never game art): the image its author names for the catalog, else a logo file in
/// its repo, else the main .toc's IconTexture, converted to PNG and kept in icons/ as &lt;id&gt;.png.
/// </summary>
static class Icons
{
    const int MaxSide = 512;
    static readonly string[] Extensions = ["", ".blp", ".tga", ".png", ".jpg", ".jpeg"];

    public static async Task<byte[]?> DownloadAsync(HttpClient http, string url)
    {
        if (!url.StartsWith("https://github.com/", StringComparison.Ordinal))
        {
            return null;
        }
        try
        {
            return await http.GetByteArrayAsync(url);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    /// <summary>icons.json: each icon's sources (<see cref="Key"/>), and where it came from when that isn't toc-icon.</summary>
    static (JsonObject Icons, JsonObject Kinds) ReadCache(string dir)
    {
        var path = Path.Combine(dir, "icons.json");
        if (!File.Exists(path))
        {
            return (new JsonObject(), new JsonObject());
        }
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        return (root["icons"]!.AsObject(), root["kinds"] as JsonObject ?? new JsonObject());
    }

    static void Set(JsonObject entry, string id, string kind, string file)
    {
        entry["icon"] = Settings.IconBase + id + ".png";
        entry["iconSize"] = Size(File.ReadAllBytes(file));
        if (entry["from"] is JsonObject from)
        {
            from["icon"] = kind;
        }
    }

    /// <summary>A PNG's shorter side in pixels, or null when it isn't a PNG.</summary>
    public static int? Size(byte[] png) => png.Length > 24 && png.AsSpan(0, 8).SequenceEqual(PngSignature) ? Math.Min(BigEndian(png, 16), BigEndian(png, 20)) : null;

    /// <summary>What icons.json remembers an entry's sources by: an icon is fetched again only when they change.</summary>
    public static string Key(IEnumerable<IconSource> sources) => string.Join(" | ", sources.Select(s => s.Key));

    /// <summary>
    /// An entry's icon sources, best first: the image its author names for the catalog (the main .toc's X-Forever-Icon),
    /// then the logo files the check found in its repo at the release's tag, then the .toc's IconTexture. Only from the
    /// add-on's own folders or its own repo, never game art.
    /// </summary>
    public static List<IconSource> Sources(Listing l, JsonObject toc)
    {
        var sources = new List<IconSource>();
        var zip = Generator.Str(l.Main["url"]);
        if (zip is not null && Generator.IconPath(Generator.Str(toc["foreverIcon"]), l.Folders) is { } named)
        {
            sources.Add(new(zip, named, "author-icon", Large: true));
        }
        if (l.Check is { } check && Generator.Str(check["logosAt"]) is { } at && check["logos"] is JsonArray logos)
        {
            foreach (var path in logos.Select(Generator.Str).OfType<string>().Where(SafePath))
            {
                sources.Add(new($"https://github.com/{l.Repo}/raw/{Escape(at)}/{Escape(path)}", null, "repo-logo", Large: true));
            }
        }
        if (zip is not null && Generator.IconPath(Generator.Str(toc["iconTexture"]), l.Folders) is { } icon)
        {
            sources.Add(new(zip, icon, "toc-icon", Large: false));
        }
        return sources;

        static string Escape(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        static bool SafePath(string path) => path.Length is > 0 and < 300 && path.Split('/').All(p => p.Length > 0 && p is not ("." or ".."))
            && path.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is ' ' or '_' or '.' or '-' or '/');
    }

    /// <summary>Fetches the icons whose sources changed, keeps the rest, and removes icons no entry uses any more.</summary>
    public static async Task UpdateAsync(Result result, Inputs inputs, string dir, Func<string, Task<byte[]?>> download)
    {
        Directory.CreateDirectory(dir);
        var (cache, kinds) = ReadCache(dir);
        var kept = new SortedDictionary<string, (string Key, string Kind)>(StringComparer.Ordinal);
        var files = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        var unreadable = new List<string>();
        foreach (var (entry, sources) in result.IconJobs)
        {
            var id = entry["id"]!.GetValue<string>();
            var key = Key(sources);
            var file = Path.Combine(dir, id + ".png");
            var cached = cache[id]?.GetValue<string>();
            var cachedKind = kinds[id]?.GetValue<string>() ?? "toc-icon";
            var hasFile = File.Exists(file);
            if (cached == key && hasFile)
            {
                Set(entry, id, cachedKind, file);
                kept[id] = (key, cachedKind);
                continue;
            }
            var failed = false;
            (byte[] Png, string Kind)? got = null;
            foreach (var source in sources)
            {
                if (!files.TryGetValue(source.Url, out var bytes))
                {
                    files[source.Url] = bytes = await download(source.Url);
                }
                if (bytes is null)
                {
                    failed = true; // a download that failed this time: a better source may be back next run
                    continue;
                }
                var image = source.Path is null ? bytes : Extract(bytes, source.Path);
                if ((image is null ? null : source.Large ? Large(image) : ToPng(image)) is { } png)
                {
                    got = (png, source.Kind);
                    break;
                }
            }
            if (failed && cached is not null && hasFile)
            {
                Set(entry, id, cachedKind, file); // keep the icon it had, and try its sources again next run
                kept[id] = ("?" + key, cachedKind);
                continue;
            }
            if (got is not { } icon)
            {
                unreadable.Add(id);
                continue;
            }
            File.WriteAllBytes(file, icon.Png);
            Set(entry, id, icon.Kind, file);
            kept[id] = (failed ? "?" + key : key, icon.Kind);
        }
        foreach (var file in Directory.GetFiles(dir, "*.png"))
        {
            if (!kept.ContainsKey(Path.GetFileNameWithoutExtension(file)))
            {
                File.Delete(file);
            }
        }
        WriteCache(dir, kept);
        if (unreadable.Count > 0)
        {
            result.Notices.Add($"Icons that couldn't be read (left out): {unreadable.Count} ({string.Join(", ", unreadable.Take(10))})");
        }
    }

    /// <summary>With --no-icons: entries keep the icons already in icons/.</summary>
    public static void Keep(Result result, Inputs inputs, string dir)
    {
        var (cache, kinds) = ReadCache(dir);
        foreach (var (entry, _) in result.IconJobs)
        {
            var id = entry["id"]!.GetValue<string>();
            var file = Path.Combine(dir, id + ".png");
            if (cache[id] is not null && File.Exists(file))
            {
                Set(entry, id, kinds[id]?.GetValue<string>() ?? "toc-icon", file);
            }
        }
    }

    static void WriteCache(string dir, SortedDictionary<string, (string Key, string Kind)> icons)
    {
        var root = new JsonObject
        {
            ["$comment"] = "Written by scripts/generate.cs: each icon's sources (release file#path, or a file in the repo), so it's fetched again only when they change (a leading ? retries them), and where it came from when that isn't the .toc's IconTexture.",
            ["icons"] = new JsonObject(icons.Select(i => KeyValuePair.Create(i.Key, (JsonNode?)i.Value.Key))),
            ["kinds"] = new JsonObject(icons.Where(i => i.Value.Kind != "toc-icon").Select(i => KeyValuePair.Create(i.Key, (JsonNode?)i.Value.Kind))),
        };
        File.WriteAllText(Path.Combine(dir, "icons.json"), root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, IndentSize = 2, NewLine = "\n" }) + "\n");
    }

    /// <summary>The file at <paramref name="path"/> in the zip (WoW leaves the extension out); null when there's none.</summary>
    public static byte[]? Extract(byte[] zipBytes, string path)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(zipBytes, writable: false), ZipArchiveMode.Read);
            foreach (var ext in Extensions)
            {
                var wanted = path + ext;
                var entry = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals(wanted, StringComparison.OrdinalIgnoreCase));
                if (entry is null || entry.Length > 16 << 20)
                {
                    continue;
                }
                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                return buffer.ToArray();
            }
        }
        catch (InvalidDataException)
        {
        }
        return null;
    }

    /// <summary>
    /// A PNG of a PNG, JPEG, BLP2 or TGA image (a PNG up to <see cref="MaxSide"/> px kept as it is); one larger than that is
    /// shrunk to <see cref="LargeSide"/> px on its longer side. Null when it isn't one of those or can't be read.
    /// </summary>
    public static byte[]? ToPng(byte[] data)
    {
        try
        {
            var isPng = data.Length > 24 && data.AsSpan(0, 8).SequenceEqual(PngSignature);
            if (isPng && BigEndian(data, 16) is > 0 and <= MaxSide && BigEndian(data, 20) is > 0 and <= MaxSide)
            {
                return data;
            }
            var image = isPng ? Png(data, LargeMax) : Decode(data, LargeMax);
            if (image is not { } i)
            {
                return null;
            }
            var (w, h, rgba) = Math.Max(i.Width, i.Height) > MaxSide ? Shrink(i.Width, i.Height, i.Rgba, LargeSide) : (i.Width, i.Height, i.Rgba);
            return EncodePng(w, h, rgba);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException or InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>A JPEG, BLP2 or TGA image's pixels (the game's formats besides PNG), or null.</summary>
    static (int Width, int Height, byte[] Rgba)? Decode(byte[] data, int max) =>
        data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8 ? Jpeg.Decode(data, max)
        : data.Length > 4 && data.AsSpan(0, 4).SequenceEqual("BLP2"u8) ? Blp(data, max) : Tga(data, max);

    /// <summary>The shorter side a large source (an author's icon, a repo logo) needs, and the longer side it's shrunk to.</summary>
    public const int LargeMin = 128, LargeSide = 256;
    const int LargeMax = 2048;

    /// <summary>
    /// A PNG of a PNG, JPEG, BLP2 or TGA image at least <see cref="LargeMin"/> px on its shorter side and nearly square (at
    /// most 5:4), shrunk to <see cref="LargeSide"/> px on its longer side; null otherwise.
    /// </summary>
    public static byte[]? Large(byte[] data)
    {
        try
        {
            var image = data.Length > 8 && data.AsSpan(0, 8).SequenceEqual(PngSignature) ? Png(data, LargeMax) : Decode(data, LargeMax);
            if (image is not { } i || Math.Min(i.Width, i.Height) < LargeMin || Math.Max(i.Width, i.Height) * 4 > Math.Min(i.Width, i.Height) * 5)
            {
                return null;
            }
            var (w, h, rgba) = Shrink(i.Width, i.Height, i.Rgba, LargeSide);
            return EncodePng(w, h, rgba);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException or InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>
    /// The image shrunk to <paramref name="side"/> px on its longer side (unchanged when it fits), each pixel the average
    /// of the ones it covers, weighted by their alpha so transparent pixels' colour never bleeds into the edges.
    /// </summary>
    public static (int Width, int Height, byte[] Rgba) Shrink(int w, int h, byte[] rgba, int side)
    {
        if (Math.Max(w, h) <= side)
        {
            return (w, h, rgba);
        }
        var nw = w >= h ? side : Math.Max(1, (int)Math.Round((double)w * side / h));
        var nh = h >= w ? side : Math.Max(1, (int)Math.Round((double)h * side / w));
        var output = new byte[nw * nh * 4];
        for (var y = 0; y < nh; y++)
        {
            int y0 = y * h / nh, y1 = Math.Max(y0 + 1, (y + 1) * h / nh);
            for (var x = 0; x < nw; x++)
            {
                int x0 = x * w / nw, x1 = Math.Max(x0 + 1, (x + 1) * w / nw);
                long r = 0, g = 0, b = 0, a = 0, n = 0;
                for (var sy = y0; sy < y1; sy++)
                {
                    for (var sx = x0; sx < x1; sx++)
                    {
                        var s = (sy * w + sx) * 4;
                        int alpha = rgba[s + 3];
                        r += rgba[s] * alpha;
                        g += rgba[s + 1] * alpha;
                        b += rgba[s + 2] * alpha;
                        a += alpha;
                        n++;
                    }
                }
                var t = (y * nw + x) * 4;
                if (a > 0)
                {
                    output[t] = (byte)((r + a / 2) / a);
                    output[t + 1] = (byte)((g + a / 2) / a);
                    output[t + 2] = (byte)((b + a / 2) / a);
                }
                output[t + 3] = (byte)((a + n / 2) / n);
            }
        }
        return (nw, nh, output);
    }

    /// <summary>
    /// A PNG's pixels: greyscale, RGB, palette, grey with alpha or RGBA, 1 to 16 bits, with tRNS transparency; not
    /// interlaced. Null when it isn't one or is larger than <paramref name="max"/> on a side.
    /// </summary>
    public static (int Width, int Height, byte[] Rgba)? Png(byte[] d, int max)
    {
        if (d.Length < 33 || !d.AsSpan(0, 8).SequenceEqual(PngSignature))
        {
            return null;
        }
        int w = 0, h = 0, depth = 0, type = 0, interlace = 0;
        byte[]? palette = null, trns = null;
        var data = new MemoryStream();
        for (var at = 8; at + 12 <= d.Length;)
        {
            var length = BigEndian(d, at);
            if (length < 0 || at + 12L + length > d.Length)
            {
                return null;
            }
            var body = d.AsSpan(at + 8, length);
            switch (Encoding.ASCII.GetString(d, at + 4, 4))
            {
                case "IHDR" when length >= 13:
                    (w, h, depth, type, interlace) = (BigEndian(d, at + 8), BigEndian(d, at + 12), d[at + 16], d[at + 17], d[at + 20]);
                    break;
                case "PLTE":
                    palette = body.ToArray();
                    break;
                case "tRNS":
                    trns = body.ToArray();
                    break;
                case "IDAT":
                    data.Write(body);
                    break;
            }
            at += 12 + length;
        }
        var channels = type switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        if (w <= 0 || h <= 0 || w > max || h > max || interlace != 0 || channels == 0 || depth is not (1 or 2 or 4 or 8 or 16)
            || (type is 2 or 4 or 6 && depth < 8) || (type == 3 && (depth == 16 || palette is null)))
        {
            return null;
        }
        var bits = channels * depth;
        var stride = (w * bits + 7) / 8;
        var step = Math.Max(1, bits / 8);
        var raw = new byte[(stride + 1) * h];
        data.Position = 0;
        using (var z = new ZLibStream(data, CompressionMode.Decompress))
        {
            z.ReadExactly(raw);
        }
        var line = new byte[stride];
        var above = new byte[stride];
        var rgba = new byte[w * h * 4];
        var top = (1 << Math.Min(depth, 8)) - 1;
        for (var y = 0; y < h; y++)
        {
            var filter = raw[y * (stride + 1)];
            for (var i = 0; i < stride; i++)
            {
                int left = i >= step ? line[i - step] : 0, up = above[i], corner = i >= step ? above[i - step] : 0;
                int predicted = filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, corner),
                    _ => throw new InvalidDataException("filter"),
                };
                line[i] = (byte)(raw[y * (stride + 1) + 1 + i] + predicted);
            }
            for (var x = 0; x < w; x++)
            {
                var t = (y * w + x) * 4;
                int Full(int c) => depth == 16 ? (line[(x * channels + c) * 2] << 8) | line[(x * channels + c) * 2 + 1]
                    : depth == 8 ? line[x * channels + c]
                    : (line[x * depth / 8] >> (8 - depth - x * depth % 8)) & top;
                byte Eight(int c) => (byte)(depth == 16 ? Full(c) >> 8 : depth == 8 ? Full(c) : Full(c) * 255 / top);
                bool Clear(params int[] values) => trns is not null && trns.Length >= values.Length * 2
                    && values.Select((v, k) => ((trns[k * 2] << 8) | trns[k * 2 + 1]) == v).All(same => same);
                switch (type)
                {
                    case 0:
                        rgba[t] = rgba[t + 1] = rgba[t + 2] = Eight(0);
                        rgba[t + 3] = Clear(Full(0)) ? (byte)0 : (byte)255;
                        break;
                    case 2:
                        (rgba[t], rgba[t + 1], rgba[t + 2]) = (Eight(0), Eight(1), Eight(2));
                        rgba[t + 3] = Clear(Full(0), Full(1), Full(2)) ? (byte)0 : (byte)255;
                        break;
                    case 3:
                        var index = Full(0);
                        if (index * 3 + 2 >= palette!.Length)
                        {
                            throw new InvalidDataException("palette");
                        }
                        (rgba[t], rgba[t + 1], rgba[t + 2]) = (palette[index * 3], palette[index * 3 + 1], palette[index * 3 + 2]);
                        rgba[t + 3] = trns is not null && index < trns.Length ? trns[index] : (byte)255;
                        break;
                    case 4:
                        rgba[t] = rgba[t + 1] = rgba[t + 2] = Eight(0);
                        rgba[t + 3] = Eight(1);
                        break;
                    default:
                        (rgba[t], rgba[t + 1], rgba[t + 2], rgba[t + 3]) = (Eight(0), Eight(1), Eight(2), Eight(3));
                        break;
                }
            }
            (line, above) = (above, line);
        }
        return (w, h, rgba);

        static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }

    static int BigEndian(byte[] d, int at) => (d[at] << 24) | (d[at + 1] << 16) | (d[at + 2] << 8) | d[at + 3];
    static int U16(byte[] d, int at) => d[at] | (d[at + 1] << 8);
    static int U32(byte[] d, int at) => d[at] | (d[at + 1] << 8) | (d[at + 2] << 16) | (d[at + 3] << 24);

    /// <summary>TGA: true colour, greyscale or colour-mapped (a 24 or 32-bit map), plain or run-length encoded.</summary>
    public static (int Width, int Height, byte[] Rgba)? Tga(byte[] d, int max = MaxSide)
    {
        int idLength = d[0], colorMap = d[1], type = d[2];
        int w = U16(d, 12), h = U16(d, 14), bpp = d[16], descriptor = d[17];
        int mapFirst = U16(d, 3), mapLength = U16(d, 5), mapBits = d[7];
        var mapped = type is 1 or 9;
        if (colorMap is not (0 or 1) || type is not (1 or 2 or 3 or 9 or 10 or 11) || mapped != (colorMap == 1) || (colorMap == 1 && mapBits is not (24 or 32))
            || w == 0 || w > max || h == 0 || h > max)
        {
            return null;
        }
        var grey = type is 3 or 11;
        var bytes = bpp / 8;
        if ((grey && bytes != 1) || (mapped && bytes is not (1 or 2)) || (!grey && !mapped && bytes is not (3 or 4)))
        {
            return null;
        }
        var mapAt = 18 + idLength;
        var pixels = new byte[w * h * bytes];
        var at = mapAt + (colorMap == 1 ? mapLength * mapBits / 8 : 0);
        if (type is 1 or 2 or 3)
        {
            System.Array.Copy(d, at, pixels, 0, pixels.Length);
        }
        else
        {
            for (var p = 0; p < pixels.Length;)
            {
                var header = d[at++];
                var count = (header & 0x7f) + 1;
                if ((header & 0x80) != 0)
                {
                    for (var i = 0; i < count; i++, p += bytes)
                    {
                        System.Array.Copy(d, at, pixels, p, bytes);
                    }
                    at += bytes;
                }
                else
                {
                    System.Array.Copy(d, at, pixels, p, count * bytes);
                    at += count * bytes;
                    p += count * bytes;
                }
            }
        }
        var rgba = new byte[w * h * 4];
        var topDown = (descriptor & 0x20) != 0;
        var rightToLeft = (descriptor & 0x10) != 0;
        for (var y = 0; y < h; y++)
        {
            var row = topDown ? y : h - 1 - y;
            for (var x = 0; x < w; x++)
            {
                var s = (y * w + x) * bytes;
                var t = (row * w + (rightToLeft ? w - 1 - x : x)) * 4;
                if (grey)
                {
                    rgba[t] = rgba[t + 1] = rgba[t + 2] = pixels[s];
                    rgba[t + 3] = 255;
                }
                else if (mapped)
                {
                    var index = (bytes == 1 ? pixels[s] : U16(pixels, s)) - mapFirst;
                    if (index < 0 || index >= mapLength)
                    {
                        return null;
                    }
                    var c = mapAt + index * (mapBits / 8);
                    rgba[t] = d[c + 2];
                    rgba[t + 1] = d[c + 1];
                    rgba[t + 2] = d[c];
                    rgba[t + 3] = mapBits == 32 ? d[c + 3] : (byte)255;
                }
                else
                {
                    rgba[t] = pixels[s + 2];
                    rgba[t + 1] = pixels[s + 1];
                    rgba[t + 2] = pixels[s];
                    rgba[t + 3] = bytes == 4 ? pixels[s + 3] : (byte)255;
                }
            }
        }
        if ((mapped ? mapBits == 32 : bytes == 4 && !grey) && Enumerable.Range(0, w * h).All(i => rgba[i * 4 + 3] == 0))
        {
            // Its alpha bytes are unused (all zero), as some tools write them: shown as is, it would be invisible.
            for (var i = 0; i < w * h; i++)
            {
                rgba[i * 4 + 3] = 255;
            }
        }
        return (w, h, rgba);
    }

    /// <summary>BLP2, the game's texture format: palettized, DXT1/3/5 or plain BGRA (not its JPEG kind).</summary>
    public static (int Width, int Height, byte[] Rgba)? Blp(byte[] d, int max = MaxSide)
    {
        int compression = d[8], alphaDepth = d[9], alphaType = d[10];
        int w = U32(d, 12), h = U32(d, 16), offset = U32(d, 20);
        if (U32(d, 4) != 1 || w <= 0 || w > max || h <= 0 || h > max)
        {
            return null;
        }
        var rgba = new byte[w * h * 4];
        switch (compression)
        {
            case 1:
                for (var i = 0; i < w * h; i++)
                {
                    var c = 148 + d[offset + i] * 4;
                    rgba[i * 4] = d[c + 2];
                    rgba[i * 4 + 1] = d[c + 1];
                    rgba[i * 4 + 2] = d[c];
                    var a = offset + w * h;
                    rgba[i * 4 + 3] = alphaDepth switch
                    {
                        0 => 255,
                        1 => (byte)(((d[a + i / 8] >> (i % 8)) & 1) * 255),
                        4 => (byte)(((d[a + i / 2] >> (i % 2 * 4)) & 0xf) * 17),
                        8 => d[a + i],
                        _ => throw new ArgumentException("alpha depth"),
                    };
                }
                return (w, h, rgba);
            case 2:
                var blockBytes = alphaType == 0 || alphaDepth <= 1 ? 8 : 16;
                var at = offset;
                for (var by = 0; by < (h + 3) / 4; by++)
                {
                    for (var bx = 0; bx < (w + 3) / 4; bx++, at += blockBytes)
                    {
                        DecodeBlock(d, at, blockBytes == 8 ? -1 : alphaType == 1 ? 3 : 5, alphaDepth == 1, rgba, w, h, bx * 4, by * 4);
                    }
                }
                return (w, h, rgba);
            case 3:
                for (var i = 0; i < w * h; i++)
                {
                    var s = offset + i * 4;
                    rgba[i * 4] = d[s + 2];
                    rgba[i * 4 + 1] = d[s + 1];
                    rgba[i * 4 + 2] = d[s];
                    rgba[i * 4 + 3] = alphaDepth == 0 ? (byte)255 : d[s + 3]; // no alpha: the fourth byte isn't one
                }
                return (w, h, rgba);
            default:
                return null;
        }
    }

    /// <summary>One 4x4 DXT block: <paramref name="dxt"/> is -1 for DXT1 (colour only), 3 or 5.</summary>
    static void DecodeBlock(byte[] d, int at, int dxt, bool dxt1Alpha, byte[] rgba, int w, int h, int x0, int y0)
    {
        var alpha = new byte[16];
        var colourAt = at;
        if (dxt == 3)
        {
            for (var i = 0; i < 16; i++)
            {
                alpha[i] = (byte)(((d[at + i / 2] >> (i % 2 * 4)) & 0xf) * 17);
            }
            colourAt += 8;
        }
        else if (dxt == 5)
        {
            int a0 = d[at], a1 = d[at + 1];
            var table = new int[8];
            table[0] = a0;
            table[1] = a1;
            for (var i = 2; i < 8; i++)
            {
                table[i] = a0 > a1 ? ((8 - i) * a0 + (i - 1) * a1) / 7 : i < 6 ? ((6 - i) * a0 + (i - 1) * a1) / 5 : i == 6 ? 0 : 255;
            }
            ulong bits = 0;
            for (var i = 0; i < 6; i++)
            {
                bits |= (ulong)d[at + 2 + i] << (8 * i);
            }
            for (var i = 0; i < 16; i++)
            {
                alpha[i] = (byte)table[(int)((bits >> (3 * i)) & 7)];
            }
            colourAt += 8;
        }
        else
        {
            System.Array.Fill(alpha, (byte)255);
        }
        int c0 = U16(d, colourAt), c1 = U16(d, colourAt + 2);
        var colours = new (int R, int G, int B, int A)[4];
        colours[0] = Rgb565(c0);
        colours[1] = Rgb565(c1);
        if (c0 > c1 || dxt != -1)
        {
            colours[2] = Mix(colours[0], colours[1], 2, 1, 3);
            colours[3] = Mix(colours[0], colours[1], 1, 2, 3);
        }
        else
        {
            colours[2] = Mix(colours[0], colours[1], 1, 1, 2);
            colours[3] = (0, 0, 0, dxt1Alpha ? 0 : 255);
        }
        var indices = U32(d, colourAt + 4);
        for (var i = 0; i < 16; i++)
        {
            int x = x0 + i % 4, y = y0 + i / 4;
            if (x >= w || y >= h)
            {
                continue;
            }
            var c = colours[(indices >> (2 * i)) & 3];
            var t = (y * w + x) * 4;
            rgba[t] = (byte)c.R;
            rgba[t + 1] = (byte)c.G;
            rgba[t + 2] = (byte)c.B;
            rgba[t + 3] = (byte)(dxt == -1 ? c.A : alpha[i]);
        }

        static (int, int, int, int) Rgb565(int c) => (((c >> 11) & 31) * 255 / 31, ((c >> 5) & 63) * 255 / 63, (c & 31) * 255 / 31, 255);
        static (int, int, int, int) Mix((int R, int G, int B, int A) a, (int R, int G, int B, int A) b, int wa, int wb, int n) =>
            ((a.R * wa + b.R * wb) / n, (a.G * wa + b.G * wb) / n, (a.B * wa + b.B * wb) / n, 255);
    }

    static readonly byte[] PngSignature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0d, 0x0a, 0x1a, 0x0a];

    /// <summary>An 8-bit RGBA PNG.</summary>
    public static byte[] EncodePng(int w, int h, byte[] rgba)
    {
        var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            for (var y = 0; y < h; y++)
            {
                z.WriteByte(0);
                z.Write(rgba, y * w * 4, w * 4);
            }
        }
        var png = new MemoryStream();
        png.Write(PngSignature);
        var header = new byte[13];
        header[0] = (byte)(w >> 24); header[1] = (byte)(w >> 16); header[2] = (byte)(w >> 8); header[3] = (byte)w;
        header[4] = (byte)(h >> 24); header[5] = (byte)(h >> 16); header[6] = (byte)(h >> 8); header[7] = (byte)h;
        header[8] = 8;
        header[9] = 6;
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", raw.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    public static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> length = [(byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length];
        s.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = Crc(Crc(0xffffffffu, typeBytes), data) ^ 0xffffffffu;
        s.Write([(byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc]);
    }

    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++)
        {
            c = (c & 1) != 0 ? 0xedb88320u ^ (c >> 1) : c >> 1;
        }
        return c;
    }).ToArray();

    static uint Crc(uint crc, byte[] data)
    {
        foreach (var b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xff] ^ (crc >> 8);
        }
        return crc;
    }
}

/// <summary>
/// The bot's file (listed/<id>.json) under the maintainer's (overrides/<id>.json). A field the override sets is the
/// override's, and the bot's value is ignored. Editions, languages, optional add-ons and sources merge: the override's
/// first, then the bot's additions, the override's winning for the same edition or site. scripts/reports.cs has the
/// same rule (its Listed class), and splits what it writes back out with it.
/// </summary>
static class Listed
{
    public static JsonObject Combine(JsonObject? listed, JsonObject? over)
    {
        var combined = listed?.DeepClone().AsObject() ?? new JsonObject();
        foreach (var (key, value) in over ?? [])
        {
            combined[key] = (key, value, combined[key]) switch
            {
                ("editions", JsonObject mine, JsonObject bots) => new JsonObject(mine.Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone()))
                    .Concat(bots.Where(p => !mine.ContainsKey(p.Key)).Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())))),
                ("languages" or "optional", JsonArray mine, JsonArray bots) => new JsonArray(mine.Concat(bots.Where(b => !mine.Any(m => JsonNode.DeepEquals(m, b))))
                    .Select(n => n?.DeepClone()).ToArray()),
                ("sources", JsonArray mine, JsonArray bots) => new JsonArray(mine.Concat(bots.Where(b => !mine.Any(m => Generator.Str(m?["type"]) == Generator.Str(b?["type"]))))
                    .Select(n => n?.DeepClone()).ToArray()),
                _ => value?.DeepClone(),
            };
        }
        return combined;
    }

    static readonly string[] StateOrder = ["current", "behind", "unseen", "quiet", "reported"];

    /// <summary>
    /// An entry's places, in the order the app lists them (current first, reported last), each only while the entry has
    /// a link to that page: a place never brings a page the entry's links don't have.
    /// </summary>
    public static List<string> Places(IEnumerable<JsonObject> addons)
    {
        var notices = new List<string>();
        foreach (var entry in addons.Where(a => a["places"] is JsonArray))
        {
            var links = entry["links"] as JsonObject;
            bool HasPage(string? site) => site == "github"
                ? links?["repository"] is not null || (entry["sources"]?.AsArray() ?? []).Any(s => Generator.Str(s?["type"]) == "github")
                : site is not null && links?[site] is not null;
            var all = entry["places"]!.AsArray().OfType<JsonObject>().ToList();
            var kept = all.Where(p => HasPage(Generator.Str(p["site"]))).GroupBy(p => Generator.Str(p["site"])).Select(g => g.First())
                .OrderBy(p => Array.IndexOf(StateOrder, Generator.Str(p["state"]))).ToList();
            foreach (var p in all.Except(kept))
            {
                notices.Add($"{entry["id"]}: its {p["site"]} place has no page in its links, so it's left out");
            }
            if (kept.Count > 0)
            {
                entry["places"] = new JsonArray(kept.Select(p => (JsonNode)p.DeepClone()).ToArray());
            }
            else
            {
                entry.Remove("places");
            }
        }
        return notices;
    }
}

static class SelfTest
{
    static int failures;

    static void Check(string name, bool ok)
    {
        if (!ok)
        {
            failures++;
            Console.Error.WriteLine($"FAIL {name}");
        }
    }

    static JsonObject Obj(string json) => JsonNode.Parse(json)!.AsObject();
    static string? Str(JsonNode? n) => n?.GetValue<string>();
    static List<string> List(JsonNode? n) => Generator.Strings(n);

    static JsonObject Row(string repo, string title, string? notes, string? description = null, string? readme = null, string? author = null,
        string? category = null, string? curseforge = null, string[]? deps = null, string[]? optional = null, string? icon = null, string[]? topics = null) => new()
    {
        ["repo"] = repo,
        ["description"] = description,
        ["readme"] = readme,
        ["topics"] = Generator.Array(topics ?? []),
        ["toc"] = new JsonObject
        {
            ["title"] = title, ["notes"] = notes, ["author"] = author, ["category"] = category, ["curseforge"] = curseforge, ["iconTexture"] = icon,
            ["localizedNotes"] = notes is null ? null : new JsonObject { ["deDE"] = "Auf Deutsch", ["xx"] = "bad locale" },
            ["dependencies"] = Generator.Array(deps ?? []), ["optionalDependencies"] = Generator.Array(optional ?? []),
        },
    };

    static JsonObject Check_(string repo, string[] folders, params string[] editions)
    {
        var good = new JsonObject();
        foreach (var e in editions)
        {
            good[e] = new JsonObject
            {
                ["release"] = "v1", ["published"] = "2026-11-20T10:00:00Z", ["upToDate"] = true, ["interface"] = e == "forever" ? "16001" : "11509",
                ["url"] = $"https://github.com/{repo}/releases/download/v1/x.zip", ["folders"] = Generator.Array(folders), ["main"] = folders[0],
                ["file"] = "x.zip", ["size"] = 1234L, ["sha256"] = new string('a', 64),
            };
        }
        return new JsonObject { ["repo"] = repo, ["state"] = "checked", ["good"] = good };
    }

    static JsonObject Prefixed(JsonObject check, string prefix)
    {
        check["tagPrefix"] = prefix;
        return check;
    }

    static byte[] Zip(params (string Path, byte[] Bytes)[] entries)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, bytes) in entries)
            {
                using var s = zip.CreateEntry(path).Open();
                s.Write(bytes);
            }
        }
        return stream.ToArray();
    }

    /// <summary>A 2x2 32-bit TGA: red, green (top row) and blue, white (bottom row), stored bottom-up.</summary>
    static byte[] Tga()
    {
        var d = new byte[18 + 16];
        d[2] = 2; d[12] = 2; d[14] = 2; d[16] = 32; d[17] = 8;
        byte[] pixels = [255, 0, 0, 255, 255, 255, 255, 255, 0, 0, 255, 255, 0, 255, 0, 255]; // BGRA: blue, white, red, green
        pixels.CopyTo(d, 18);
        return d;
    }

    /// <summary>Add-ons on GitHub with nothing to download there, listed from the pages their .toc declares (Generator.Declared).</summary>
    static void DeclaredChecks()
    {
        var day = new DateOnly(2026, 11, 30);
        JsonObject DRow(string repo, string tocPath, string? cf, string? wago, string created = "2019-01-01T00:00:00Z", int releases = 0,
            string ownerCreated = "2010-01-01T00:00:00Z", long repoId = 0, int stars = 1, string title = "Gather Thing")
        {
            var row = Row(repo, title, "Gathers things.", curseforge: cf);
            row["toc"]!["path"] = tocPath;
            row["toc"]!["wago"] = wago;
            row["toc"]!["interfaces"] = Generator.Array(["16001"]);
            row["tocs"] = new JsonArray(row["toc"]!.DeepClone());
            row["editions"] = Generator.Array(["forever"]);
            row["created"] = created;
            row["ownerCreated"] = ownerCreated;
            row["releases"] = new JsonObject { ["count"] = releases };
            row["stars"] = stars;
            row["issues"] = true;
            if (repoId > 0)
            {
                row["repoId"] = repoId;
            }
            return row;
        }
        var ready = new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), true);
        Inputs In(JsonObject[] rows, int cap = 5, string previous = "[]", Generator.Hold? hold = null, string ids = """{"addons":{},"authors":{}}""",
            Dictionary<string, JsonObject>? overrides = null, List<JsonObject>? checks = null) =>
            new(Obj("""{"editions":{"forever":{"interface":"16001","tocSuffixes":["_Forever","-Forever"]}},"addons":""" + previous + ""","authors":{}}"""),
                rows.ToDictionary(r => Str(r["repo"])!, r => r, StringComparer.OrdinalIgnoreCase),
                checks ?? rows.Select(r => new JsonObject { ["repo"] = r["repo"]!.DeepClone(), ["state"] = "no-release" }).ToList(),
                overrides ?? new Dictionary<string, JsonObject>(StringComparer.Ordinal), Obj("{}"), []) { Held = hold ?? ready, DeclaredCap = cap, Ids = Obj(ids) };
        JsonObject? Find(Result r, string id) => r.Addons.FirstOrDefault(a => Str(a["id"]) == id);
        bool Dropped(Result r, string start, string repo) => r.Dropped.Any(d => d.Key.StartsWith(start, StringComparison.Ordinal) && d.Value.Contains(repo));
        bool HeldFor(Result r, string repo, string reason) => r.HeldRepos.Any(h => h.Repo == repo && h.Reason.Contains(reason, StringComparison.Ordinal));

        Check("declared: the main folder from the .toc's path, without an edition suffix",
            Generator.TocFolder("GatherThing_Forever.toc", ["_Forever"]) == "GatherThing" && Generator.TocFolder("Thing/Thing.toc", []) == "Thing"
            && Generator.TocFolder("public/Thing-Forever.toc", ["-Forever"]) == "Thing");
        var multi = DRow("m/Suite", "Suite/Suite.toc", "21", null, title: "Suite");
        multi["tocs"] = JsonNode.Parse("""[{"path":"Suite/Suite.toc","title":"Suite","interfaces":["16001"]},{"path":"Suite_Options/Suite_Options.toc","title":"Suite Options","interfaces":["16001"],"dependencies":["Suite"]}]""");
        var several = DRow("n/Many", "Hubbub/Hubbub.toc", "22", null, title: "Hubbub");
        several["tocs"] = JsonNode.Parse("""[{"path":"Hubbub/Hubbub.toc","title":"Hubbub","interfaces":["16001"]},{"path":"Fathom/Fathom.toc","title":"Fathom","interfaces":["16001"]}]""");
        var deep = DRow("o/Tool", "crates/tests/fixtures/Other_Forever.toc", "23", null, title: "Other");
        var layouts = Generator.Build(In([multi, several, deep]), day);
        Check("declared: the folders beside its own; a repo of several add-ons, or a .toc deeper than one folder down, isn't listed",
            List(Find(layouts, "suite")?["folders"]).SequenceEqual(["Suite", "Suite_Options"]) && layouts.Addons.Count == 1
            && Dropped(layouts, "nothing to download on GitHub, and the repo holds several add-ons", "n/Many") && Dropped(layouts, "nothing to download on GitHub, and its .toc isn't at the repo's root", "o/Tool"));

        var gather = DRow("a/GatherThing", "GatherThing.toc", "334918", "O67jQPN3", repoId: 41);
        var basic = Generator.Build(In([gather]), day);
        var entry = Find(basic, "gatherthing");
        Check("declared: listed from its pages, provisional, with no github source; unconfirmed, it has no repository link and its author no links",
            entry is not null && entry["sources"]!.ToJsonString() == """[{"type":"curseforge","projectId":334918},{"type":"wago","id":"O67jQPN3"}]"""
            && Str(entry["standing"]) == "provisional" && Str(entry["from"]?["entry"]) == "declared" && Str(entry["from"]?["repository"]) == "a/GatherThing"
            && entry["links"]?["repository"] is null && entry["links"]?["issues"] is null && entry["authorUnconfirmed"]?.GetValue<bool>() == true
            && basic.Authors[Str(entry["author"])!] is JsonObject unconfirmedAuthor && unconfirmedAuthor["profiles"] is null && unconfirmedAuthor["sponsor"] is null
            && entry["links"]?["curseforge"] is not null && entry["links"]?["wago"] is not null
            && entry["places"]!.ToJsonString() == """[{"site":"curseforge","state":"unseen","evidence":"declared"},{"site":"wago","state":"unseen","evidence":"declared"}]"""
            && entry["editions"]!.ToJsonString() == """{"forever":{"interface":"16001","upToDate":true}}""" && List(entry["folders"]).SequenceEqual(["GatherThing"])
            && Str(entry["author"]) is { Length: > 0 } && basic.RepoIds.GetValueOrDefault("gatherthing") == 41 && basic.Held == 0);

        var confirmedHold = new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal), new Dictionary<string, string>(), true,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a/GatherThing" });
        var confirmedEntry = Find(Generator.Build(In([gather], hold: confirmedHold), day), "gatherthing");
        var stillConfirmed = Find(Generator.Build(In([gather], previous: $"[{confirmedEntry!.ToJsonString()}]", ids: """{"addons":{"gatherthing":{"repoIds":[41]}},"authors":{}}"""), day), "gatherthing");
        Check("declared: once players' confirmed files name the repo, its link and author are shown, and stay",
            Str(confirmedEntry["links"]?["repository"]) == "https://github.com/a/GatherThing" && Str(confirmedEntry["links"]?["issues"]) == "https://github.com/a/GatherThing/issues"
            && confirmedEntry["authorUnconfirmed"] is null && stillConfirmed?["links"]?["repository"] is not null && stillConfirmed["authorUnconfirmed"] is null);

        var tagRow = DRow("a/GatherThing", "GatherThing.toc", "334918", null, repoId: 41);
        tagRow["pkgmeta"] = true;
        tagRow["toc"]!["version"] = "@project-version@";
        tagRow["tags"] = JsonNode.Parse("""[{"name":"8.2.0","date":"2026-10-18T10:00:00Z"}]""");
        Check("declared: the version the author tagged",
            Find(Generator.Build(In([tagRow]), day), "gatherthing")?["tagged"]?.ToJsonString() == """{"version":"8.2.0","date":"2026-10-18"}""");

        var noRule = Generator.Build(In([gather], cap: 0), day);
        var unchecked_ = Generator.Build(In([gather], hold: new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal))), day);
        var unread = Generator.Build(In([gather], hold: new Generator.Hold(false, new HashSet<string>(StringComparer.Ordinal))), day);
        Check("declared: none listed without the day's limit, players' reports checked, or a readable held list",
            noRule.Addons.Count == 0 && unchecked_.Addons.Count == 0 && unread.Addons.Count == 0 && noRule.Held == 0
            && noRule.Notices.Any(n => n.StartsWith("1 add-ons could be listed from the pages", StringComparison.Ordinal)));

        var popular = DRow("b/Popular", "Popular/Popular.toc", "11", null, stars: 50, title: "Popular");
        var quiet = DRow("c/Quiet", "Quiet/Quiet.toc", "12", null, stars: 2, title: "Quiet");
        var capped = Generator.Build(In([popular, quiet], cap: 1), day);
        var earlier = Generator.Build(In([popular], cap: 1, previous: """[{"id":"today","name":"Today","summary":"x","author":"z","added":"2026-11-30","folders":["Today"],"sources":[{"type":"wago","id":"Abcdef12"}],"links":{"repository":"https://github.com/z/Today"},"from":{"entry":"declared"}}]"""), day);
        Check("declared: the day's limit takes the most starred first and names the rest; those listed earlier today count",
            Find(capped, "popular") is not null && Find(capped, "quiet") is null && Dropped(capped, "nothing to download on GitHub; waits for another day", "c/Quiet")
            && Find(earlier, "popular") is null && Dropped(earlier, "nothing to download on GitHub; waits for another day", "b/Popular"));

        var young = DRow("d/Young", "Young/Young.toc", "13", null, created: "2026-11-01T00:00:00Z", title: "Young");
        var youngReleased = DRow("e/Released", "Released/Released.toc", "14", null, created: "2026-11-01T00:00:00Z", releases: 2, title: "Released");
        var newOwner = DRow("f/NewOwner", "NewOwner/NewOwner.toc", "15", null, ownerCreated: "2026-11-20T00:00:00Z", title: "New Owner");
        var ages = Generator.Build(In([young, youngReleased, newOwner]), day);
        Check("declared: a new repo or owner's account is listed straight away, with the warnings any entry gets, and they're in the maintainer's record",
            Find(ages, "young") is { } y && List(y["trust"]?["badges"]).Contains("new") && Find(ages, "newowner") is { } no && List(no["trust"]?["warnings"]).Contains("new-owner")
            && Find(ages, "released") is not null && ages.Held == 0
            && ages.Declared!["listed"]!.AsArray().Select(l => $"{l!["addon"]}:{string.Join('+', List(l["warnings"]))}").Order().SequenceEqual(["newowner:newAccount", "released:", "young:newProject"])
            && Str(ages.Declared["day"]) == "2026-11-30" && ages.Declared["listedToday"]!.GetValue<int>() == 3 && ages.Declared["cap"]!.GetValue<int>() == 5
            && ages.Declared["listed"]![0]!["pages"]!.ToJsonString() is var pagesJson && pagesJson.Contains("\"site\":\"curseforge\"", StringComparison.Ordinal));
        var sameOwner = new[] { DRow("p/One", "One/One.toc", "31", null, stars: 9, title: "One"), DRow("p/Two", "Two/Two.toc", "32", null, stars: 8, title: "Two"), DRow("q/Three", "Three/Three.toc", "33", null, title: "Three") };
        var perOwner = Generator.Build(In(sameOwner) with { DeclaredPerOwner = 1 }, day);
        var noLimits = Generator.Build(In(sameOwner), day);
        var newAccountRows = new[] { DRow("r/NewA", "NewA/NewA.toc", "34", null, ownerCreated: "2026-11-25T00:00:00Z", stars: 5, title: "New A"),
            DRow("s/NewB", "NewB/NewB.toc", "35", null, ownerCreated: "2026-11-25T00:00:00Z", title: "New B"), DRow("t/Old", "Old/Old.toc", "36", null, title: "Old One") };
        var newAccountLimit = Generator.Build(In(newAccountRows) with { DeclaredNewAccounts = 1 }, day);
        Check("declared: the optional limits per GitHub account and for new accounts hold the rest for another day; absent, they do nothing",
            Find(perOwner, "one") is not null && Find(perOwner, "two") is null && Find(perOwner, "three") is not null
            && Dropped(perOwner, "nothing to download on GitHub; waits for another day to be listed from its declared pages (the day's limit for one GitHub account)", "p/Two")
            && perOwner.Declared!["waitedForCap"]!.AsArray().Select(w => Str(w!["repo"])).SequenceEqual(["p/Two"]) && noLimits.Addons.Count == 3
            && Find(newAccountLimit, "newa") is not null && Find(newAccountLimit, "newb") is null && Find(newAccountLimit, "old") is not null
            && Dropped(newAccountLimit, "nothing to download on GitHub; waits for another day to be listed from its declared pages (the day's limit for new GitHub accounts)", "s/NewB"));

        var fork = DRow("g/Fork", "Fork/Fork.toc", "16", null, title: "Fork");
        fork["fork"] = true;
        var copy = DRow("h/Copy", "Copy/Copy.toc", "334918", null, title: "Copy");
        var shared = Generator.Build(In([fork, gather, copy]), day);
        Check("declared: a fork isn't listed; a page two repos declare holds both for the maintainer",
            shared.Addons.Count == 0 && HeldFor(shared, "a/GatherThing", "another repository's .toc declares the same page") && HeldFor(shared, "h/Copy", "another repository's"));

        var hand = new Dictionary<string, JsonObject>(StringComparer.Ordinal)
        {
            ["hand"] = Obj("""{"name":"Hand","summary":"By hand.","author":"x","sources":[{"type":"curseforge","projectId":334918}],"folders":["HandThing"]}"""),
            ["other"] = Obj("""{"name":"Other","summary":"By hand.","author":"x","sources":[{"type":"wago","id":"Zzzzzz99"}],"folders":["Quiet"]}"""),
        };
        var taken = Generator.Build(In([gather, quiet, DRow("i/HandPlus", "HandPlus/HandPlus.toc", "17", null, title: "Hand Plus"), DRow("j/Handy", "Handyy/Handyy.toc", "18", null, title: "HandThing")]) with { Overrides = hand }, day);
        Check("declared: a page or folder a listed entry has, or a near-identical name, is held for the maintainer, with why in its record; a shared word alone isn't",
            Find(taken, "gatherthing") is null && HeldFor(taken, "a/GatherThing", "a listed entry has the same page (curseforge 334918)")
            && HeldFor(taken, "c/Quiet", "a listed entry has its folder, Quiet") && HeldFor(taken, "j/Handy", "near-identical to the entry hand") && Find(taken, "handplus") is not null
            && taken.Declared!["toMaintainer"]!.AsArray().Select(t => $"{t!["repo"]}:{List(t["reasons"])[0]}:{t["with"]}").Order()
                .SequenceEqual(["a/GatherThing:pageListed:hand", "c/Quiet:folderOverlap:other", "j/Handy:lookAlike:hand"]));
        var early = Generator.Build(In(sameOwner) with { DeclaredCap = 24, DeclaredHour = 0 }, day);
        var later = Generator.Build(In(sameOwner) with { DeclaredCap = 24, DeclaredHour = 1 }, day);
        var noHour = Generator.Build(In(sameOwner) with { DeclaredCap = 24 }, day);
        Check("declared: the day's limit is spread over its hours, the most starred first; without an hour the whole limit applies",
            early.Addons.Count == 1 && Find(early, "one") is not null && early.Declared!["waitedForCap"]!.AsArray().Count == 2
            && Str(early.Declared["cap"]?.ToString()) == "24" && later.Addons.Count == 2 && noHour.Addons.Count == 3
            && Generator.DeclaredShare(50, 0) == 3 && Generator.DeclaredShare(50, 11) == 25 && Generator.DeclaredShare(50, 23) == 50
            && Generator.DeclaredShare(5, 0) == 1 && Generator.DeclaredShare(5, null) == 5 && Generator.DeclaredShare(0, 12) == 0);
        Check("declared: near-identical is the same letters, or one letter off from 6 on; a common word inside a name isn't",
            Generator.NearAlike("ElvUI Unhalted", "ElvUI_Unhalted", "x/y", [Obj("""{"id":"elvui","name":"ElvUI","folders":["ElvUI"]}""")]) is null
            && Generator.NearAlike("TipTac", "TipTac", "x/y", [Obj("""{"id":"tiptac","name":"TipTac","folders":["TipTac"]}""")]) == "tiptac"
            && Generator.NearAlike("Bagnonn", "Bagnonn", "x/y", [Obj("""{"id":"bagnon","name":"Bagnon","folders":["Bagnon"]}""")]) == "bagnon"
            && Generator.NearAlike("Tally", "Tally", "x/y", [Obj("""{"id":"talky","name":"Talky","folders":["Talky"]}""")]) is null);

        // Listed before: withdrawn (held, carried forward) when what it was listed on stops holding.
        var listedBefore = $"[{entry!.ToJsonString()}]";
        var idsBefore = """{"addons":{"gatherthing":{"repoIds":[41]}},"authors":{}}""";
        var kept = Generator.Build(In([gather], cap: 0, previous: listedBefore, ids: idsBefore,
            overrides: new(StringComparer.Ordinal) { ["gatherthing"] = Obj("""{"places":[{"site":"wago","state":"current","evidence":"declared"},{"site":"curseforge","state":"unseen","evidence":"declared"}]}""") }), day);
        Check("declared: one listed before stays without the day's limit, keeps its ID and added day, and takes what the reports added",
            kept.Addons.Count == 1 && Find(kept, "gatherthing") is { } k && Str(k["added"]) == Str(entry["added"]) && Str(k["places"]?[0]?["state"]) == "current");
        var otherPage = DRow("a/GatherThing", "GatherThing.toc", "334918", "Other123", repoId: 41);
        var moved = DRow("b/GatherThing", "GatherThing.toc", "334918", "O67jQPN3", repoId: 41);
        var retaken = DRow("a/GatherThing", "GatherThing.toc", "334918", "O67jQPN3", repoId: 99);
        var pulled = new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["a/GatherThing"] = "withdrawn: players' files from its pages name another GitHub repository (x/y)" }, true);
        var w1 = Generator.Build(In([otherPage], previous: listedBefore, ids: idsBefore), day);
        var w2 = Generator.Build(In([moved], previous: listedBefore, ids: idsBefore), day);
        var w3 = Generator.Build(In([retaken], previous: listedBefore, ids: idsBefore), day);
        var w4 = Generator.Build(In([gather], previous: listedBefore, ids: idsBefore, hold: pulled), day);
        var w5 = Generator.Build(In([gather], ids: idsBefore, hold: pulled), day);
        Check("declared: each withdrawal is in the maintainer's record with its kind",
            w1.Declared!["withdrawn"]![0]!["reason"]!.GetValue<string>() == "declaration" && w2.Declared!["withdrawn"]![0]!["reason"]!.GetValue<string>() == "owner"
            && w3.Declared!["withdrawn"]![0]!["reason"]!.GetValue<string>() == "repo" && w4.Declared!["withdrawn"]![0]!["reason"]!.GetValue<string>() == "gap"
            && w5.Declared!["withdrawn"]!.AsArray().Count == 0);
        Check("declared: withdrawn when its declaration, owner or repository changes, or players' reports withdraw it, and stays withdrawn",
            w1.Addons.Count == 0 && HeldFor(w1, "a/GatherThing", "withdrawn: its .toc declares other pages")
            && w2.Addons.Count == 0 && HeldFor(w2, "b/GatherThing", "withdrawn: its repository belongs to another owner now")
            && w3.Addons.Count == 0 && HeldFor(w3, "a/GatherThing", "withdrawn: its name is another repository now")
            && w4.Addons.Count == 0 && HeldFor(w4, "a/GatherThing", "withdrawn: players' files") && w5.Addons.Count == 0 && HeldFor(w5, "a/GatherThing", "withdrawn: players' files"));

        // The edition at the newest tag.
        JsonObject AtTag(JsonObject row, params string[] interfaces)
        {
            var copy = row.DeepClone().AsObject();
            copy["tagTocs"] = new JsonObject { ["tag"] = "1.0", ["tocs"] = interfaces.Length == 0 ? new JsonArray()
                : new JsonArray(new JsonObject { ["path"] = "GatherThing.toc", ["interfaces"] = Generator.Array(interfaces) }) };
            return copy;
        }
        var tagged = Generator.Build(In([AtTag(gather, "120100", "16001")]), day);
        var untagged = Generator.Build(In([AtTag(gather, "120100")]), day);
        var noFile = Generator.Build(In([AtTag(gather)]), day);
        Check("declared: with tags, listed only when its .toc at the newest tag names the edition too; otherwise held for the maintainer",
            Find(tagged, "gatherthing") is not null && tagged.Held == 0
            && untagged.Addons.Count == 0 && HeldFor(untagged, "a/GatherThing", "forever isn't in its newest tagged version (1.0)")
            && untagged.Declared!["toMaintainer"]![0]!["reasons"]!.ToJsonString() == "[\"untagged\"]" && untagged.Declared["withdrawn"]!.AsArray().Count == 0
            && noFile.Addons.Count == 0 && HeldFor(noFile, "a/GatherThing", "isn't in its newest tagged version"));
        var pulledUntagged = Generator.Build(In([AtTag(gather, "120100")], previous: listedBefore, ids: idsBefore), day);
        var carried = Generator.Build(In([gather], previous: listedBefore, ids: idsBefore, hold: new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["a/GatherThing"] = "withdrawn: forever isn't in its newest tagged version (1.0)" }, true)), day);
        Check("declared: one listed before whose newest tag doesn't name the edition is withdrawn, with its kind, and stays withdrawn",
            pulledUntagged.Addons.Count == 0 && HeldFor(pulledUntagged, "a/GatherThing", "withdrawn: forever isn't in its newest tagged version (1.0)")
            && Str(pulledUntagged.Declared!["withdrawn"]![0]!["reason"]) == "untagged" && Str(pulledUntagged.Declared["withdrawn"]![0]!["note"]) == "forever isn't in its newest tagged version (1.0)"
            && carried.Addons.Count == 0 && Str(carried.Declared!["withdrawn"]![0]!["reason"]) == "untagged");
        Generator.Hold Withdrew(string why) => new(true, new HashSet<string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["a/GatherThing"] = why }, true);
        const string untaggedWhy = "withdrawn: forever isn't in its newest tagged version (1.0)";
        var lifted = Generator.Build(In([AtTag(gather, "120100", "16001")], ids: idsBefore, hold: Withdrew(untaggedWhy)), day);
        var stillUntagged = Generator.Build(In([AtTag(gather, "120100")], ids: idsBefore, hold: Withdrew(untaggedWhy)), day);
        var otherKind = Generator.Build(In([AtTag(gather, "120100", "16001")], ids: idsBefore,
            hold: Withdrew("withdrawn: players' files from its pages name another GitHub repository (x/y)")), day);
        Check("declared: an untagged withdrawal is lifted once the newest tag names the edition, with its ID; until then it stays withdrawn",
            Find(lifted, "gatherthing") is not null && lifted.Held == 0
            && stillUntagged.Addons.Count == 0 && HeldFor(stillUntagged, "a/GatherThing", untaggedWhy)
            && stillUntagged.Declared!["toMaintainer"]!.AsArray().Count == 0
            && carried.Addons.Count == 0 && HeldFor(carried, "a/GatherThing", untaggedWhy));
        Check("declared: any other withdrawal stays, whatever the tag says",
            otherKind.Addons.Count == 0 && HeldFor(otherKind, "a/GatherThing", "withdrawn: players' files"));

        var released = Check_("a/GatherThing", ["GatherThing"], "forever");
        var unproven = Generator.Build(In([gather], previous: listedBefore, ids: idsBefore, checks: [released]), day);
        Check("declared: a release alone doesn't move it to GitHub: until players' files name the repo it stays listed from its pages",
            Find(unproven, "gatherthing") is { } u && u["sources"]!.AsArray().All(s => Str(s?["type"]) != "github") && Str(u["from"]?["entry"]) == "declared"
            && unproven.Held == 0 && unproven.Addons.Count == 1 && Dropped(unproven, "listed from its pages until", "a/GatherThing"));
        var repoConfirmed = new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), true,
            new HashSet<string>(["a/GatherThing"], StringComparer.OrdinalIgnoreCase));
        var zip = Generator.Build(In([gather], previous: listedBefore, ids: idsBefore, checks: [released], hold: repoConfirmed), day);
        // A new repo with a release whose add-on players have from a page: listed from that page when its own .toc declares
        // it, held when it declares another (or none).
        Generator.Hold PlayersHave(params string[] pages) => new(true, new HashSet<string>(["gatherthing"], StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), true, null,
            new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal) { ["gatherthing"] = new HashSet<string>(pages, StringComparer.Ordinal) });
        var samePage = Generator.Build(In([gather], checks: [released], hold: PlayersHave("curseforge:334918")), day);
        var anotherPage = Generator.Build(In([gather], checks: [released], hold: PlayersHave("curseforge:999")), day);
        // A re-upload with the author's .toc copied declares the same page: the mirror screen still holds it.
        var copied = DRow("m/gatherthing-mirror", "GatherThing.toc", "334918", "O67jQPN3", repoId: 42);
        var mirrorPage = Generator.Build(In([copied], checks: [Check_("m/gatherthing-mirror", ["GatherThing"], "forever")], hold: PlayersHave("curseforge:334918")), day);
        Check("declared: a repo declaring the page players have is still held when it looks like a mirror",
            mirrorPage.Addons.Count == 0 && HeldFor(mirrorPage, "m/gatherthing-mirror", "mirror"));
        // A re-upload account on the never-add list is still read, but its copy declaring the same page claims nothing.
        var blockedCopy = DRow("m/GatherCopy", "GatherThing.toc", "334918", "O67jQPN3", repoId: 43);
        var contestedPage = Generator.Build(In([gather, blockedCopy]), day);
        var blockedClaim = Generator.Build(In([gather, blockedCopy]) with { OptOut = ["m"] }, day);
        Check("declared: a blocked repo declaring the same page doesn't hold the author's",
            contestedPage.Addons.Count == 0 && Find(blockedClaim, "gatherthing") is not null && blockedClaim.Addons.Count == 1);
        var noCap = Generator.Build(In([gather], cap: 0, checks: [released], hold: PlayersHave("wago:O67jQPN3")), day);
        Check("declared: a new repo with a release whose .toc declares the page players have it from is listed from that page; another page is held",
            Find(samePage, "gatherthing") is { } sp && sp["sources"]!.AsArray().All(s => Str(s?["type"]) != "github") && Str(sp["from"]?["entry"]) == "declared"
            && sp["authorUnconfirmed"]?.GetValue<bool>() == true && samePage.Held == 0
            && anotherPage.Addons.Count == 0 && HeldFor(anotherPage, "a/GatherThing", "players have its add-on")
            && noCap.Addons.Count == 0 && noCap.Held == 0);
        Check("declared: a release with a .zip moves it to the GitHub listing, with its ID, once players' files name the repo",
            Find(zip, "gatherthing") is { } z && z["sources"]!.AsArray().Any(s => Str(s?["type"]) == "github") && Str(z["from"]?["entry"]) is null && zip.Held == 0 && zip.Addons.Count == 1
            && zip.Declared!["moved"]!.ToJsonString() == """[{"addon":"gatherthing","repo":"a/GatherThing"}]""");

        var path = Path.GetTempFileName();
        File.WriteAllText(path, """{"folders":["x"],"withdraw":[{"repo":"a/B","reason":"withdrawn: why"}],"checked":true,"confirmed":["c/D"],"places":{"x":["curseforge:12","wago:aB3"]}}""");
        var read = Generator.ReadHeld(path);
        var placesRead = read.Places?["x"].SetEquals(["curseforge:12", "wago:aB3"]) == true;
        File.WriteAllText(path, """{"folders":["x"],"contested":["thing"]}""");
        var contestedRead = Generator.ReadHeld(path).Contested?.Contains("thing") == true;
        File.WriteAllText(path, """{"folders":["x"],"contested":["Thing"]}""");
        var badContested = Generator.ReadHeld(path).Readable;
        File.WriteAllText(path, """{"folders":["x"],"places":{"x":["https://example.com"]}}""");
        var badPlaces = Generator.ReadHeld(path).Readable;
        File.WriteAllText(path, """{"folders":[],"withdraw":[{"repo":"a/B"}]}""");
        var bad = Generator.ReadHeld(path);
        File.Delete(path);
        Check("declared: the held list's withdrawals and whether reports were checked are read; a bad one is unreadable",
            read is { Readable: true, Checked: true } && read.Withdraw!["a/b"] == "withdrawn: why" && read.Confirmed!.Contains("c/d") && !bad.Readable
            && placesRead && !badPlaces && contestedRead && !badContested);
    }

    public static async Task<int> Run()
    {
        // Every file the generator reads by default is a build input (.github/build-inputs.txt, which publishing and the
        // stale alarm use), unless it's one of the build's own outputs or the checker branch's files. Run from the repo root.
        var generatorSource = File.ReadAllText(Path.Combine("scripts", "generate.cs"));
        var readByDefault = Regex.Matches(generatorSource, "\\b\\w+Arg = \"([^\"]+)\"").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var buildInputs = File.ReadAllLines(Path.Combine(".github", "build-inputs.txt")).Select(l => l.Trim().TrimEnd('/'))
            .Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet(StringComparer.Ordinal);
        string[] notInputs = ["catalog.json", "candidates.json", "checks.json", "versions.json", "checksums.json", "ids.json", "icons", "addons"];
        var notListed = readByDefault.Except(buildInputs).Except(notInputs).Order(StringComparer.Ordinal).ToList();
        Check($"build inputs: every file the generator reads is in .github/build-inputs.txt (missing: {string.Join(", ", notListed)})",
            readByDefault.Count > 10 && notListed.Count == 0);

        // Confirmed versions from confirmed.json, on their sources.
        var hash = new string('a', 64);
        var withSources = Obj("""{"id":"q","editions":{"forever":{}},"sources":[{"type":"github","repo":"o/q"},{"type":"curseforge","projectId":1,"confirmed":{"forever":{"version":"old","sha256":"HASH","date":"2026-01-01"}}},{"type":"wago","slug":"q"}]}""".Replace("HASH", hash));
        var confirmedNotices = Confirmed.Apply([withSources], Obj("""{"addons":{"q":{"curseforge":{"forever":{"version":"1.2","sha256":"HASH","date":"2026-11-20","reports":3},"retail":{"version":"1.2","sha256":"HASH","date":"2026-11-20","reports":1}}},"gone":{"wago":{"forever":{"version":"1","sha256":"HASH","date":"2026-11-20","reports":1}}}}}""".Replace("HASH", hash)));
        var cf = withSources["sources"]![1]!;
        Check("confirmed: on its source, for the editions the entry lists, without the report count", Str(cf["confirmed"]!["forever"]!["version"]) == "1.2"
            && cf["confirmed"]!["forever"]!["reports"] is null && cf["confirmed"]!["retail"] is null && withSources["sources"]![2]!["confirmed"] is null);
        Check("confirmed: one for an entry or edition that isn't listed is a notice", confirmedNotices.Count == 2
            && confirmedNotices.Any(n => n.Contains("gone wago forever", StringComparison.Ordinal)) && confirmedNotices.Any(n => n.Contains("q curseforge retail", StringComparison.Ordinal)));
        Confirmed.Apply([withSources], null);

        // The checksum history.
        static Checksums.Row Sum(char c, string date, string edition = "forever", string source = "curseforge") => new(new string(c, 64), edition, source, "v" + date, date);
        var sumDay = new DateOnly(2026, 11, 29);
        var history = Checksums.Addons(new() { ["a"] = [Sum('a', "2026-11-29")], ["b"] = [Sum('b', "2026-11-28", source: "github")] },
            Obj("""{"schemaVersion":1,"addons":{"a":[{"sha256":"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc","edition":"forever","source":"curseforge","version":"old","date":"2026-10-01"},{"sha256":"dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd","edition":"forever","source":"curseforge","version":"ancient","date":"2025-10-01"}],"gone":[{"sha256":"eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee","edition":"forever","source":"wago","version":"1","date":"2026-11-01"}]}}"""),
            ["a", "b"], sumDay);
        Check("checksums: kept as it goes, newest first; older than a year, or no longer listed, goes",
            history["a"]!.AsArray().Select(r => Str(r!["version"])).SequenceEqual(["v2026-11-29", "old"]) && history["gone"] is null
            && Str(history["b"]![0]!["source"]) == "github");
        var known = Checksums.Addons(new() { ["a"] = [Sum('c', "2026-11-29")] }, Obj("""{"addons":{"a":[{"sha256":"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc","edition":"forever","source":"curseforge","version":"old","date":"2026-10-01"}]}}"""), ["a"], sumDay);
        Check("checksums: a file already known keeps the day it was first seen", known["a"]!.AsArray().Count == 1 && Str(known["a"]![0]!["date"]) == "2026-10-01");
        var manySums = Checksums.Addons(new() { ["a"] = Enumerable.Range(1, 12).Select(n => new Checksums.Row(n.ToString("x64"), "forever", "wago", $"{n}", $"2026-11-{n:00}")).Append(Sum('f', "2026-11-02", source: "curseforge")).ToList() },
            null, ["a"], sumDay);
        Check("checksums: the last ten per edition and source", manySums["a"]!.AsArray().Count(r => Str(r!["source"]) == "wago") == Checksums.MaxPerSource
            && Str(manySums["a"]!.AsArray().Last(r => Str(r!["source"]) == "wago")!["version"]) == "3" && manySums["a"]!.AsArray().Any(r => Str(r!["source"]) == "curseforge"));
        var shared = Checksums.Addons(new() { ["a"] = [Sum('a', "2026-11-29")], ["b"] = [Sum('a', "2026-11-29", source: "github"), Sum('b', "2026-11-29")] }, null, ["a", "b"], sumDay);
        Check("checksums: one listed under two add-ons is marked shared, and only that one",
            shared["a"]![0]!["shared"]?.GetValue<bool>() == true && shared["b"]!.AsArray().Count(r => r!["shared"] is not null) == 1);
        var sameAddon = Checksums.Addons(new() { ["a"] = [Sum('a', "2026-11-29"), Sum('a', "2026-11-29", edition: "retail")] }, null, ["a"], sumDay);
        Check("checksums: the same file for two editions of one add-on isn't shared", sameAddon["a"]!.AsArray().All(r => r!["shared"] is null));

        // Pages players named.
        var pendingNotices = new List<string>();
        var pending = Confirmed.Pending(new Dictionary<string, JsonObject>
        {
            ["waiting"] = Obj("""{"sources":[{"type":"curseforge","projectId":null,"namedBy":"players","checked":"2026-11-27"}]}"""),
            ["alsoon"] = Obj("""{"sources":[{"type":"wago","id":"Abc123xy"},{"type":"curseforge","projectId":null,"namedBy":"players","checked":"2026-11-27"}]}"""),
            ["filled"] = Obj("""{"sources":[{"type":"curseforge","projectId":5,"namedBy":"players","checked":"2026-11-27"}]}"""),
        }, pendingNotices);
        Check("named by players: a CurseForge page with no Project ID yet isn't listed, and an override with nothing else is left out",
            !pending.ContainsKey("waiting") && pending["alsoon"]["sources"]!.AsArray().Count == 1 && pending["filled"]["sources"]![0]!["projectId"]!.GetValue<int>() == 5
            && pendingNotices.Count == 2);
        var named = Obj("""{"id":"n","sources":[{"type":"curseforge","projectId":5,"namedBy":"players","checked":"2026-11-27"},{"type":"wago","id":"Abc123xy","namedBy":"players","checked":"2026-11-27"}]}""");
        var namedNotices = Confirmed.NamedByPlayers([named], Obj("""{"addons":{"n":{"curseforge":{"forever":{"version":"1","sha256":"x","date":"2026-11-28","reports":1,"declares":{"curseforge":"5"}}},"wago":{"forever":{"version":"1","sha256":"x","date":"2026-11-28","reports":1,"declares":{"wago":"Other999"}}}}}}"""));
        Check("named by players: the mark goes once the author declares the same ID, and stays while they declare another",
            named["sources"]![0]!["namedBy"] is null && named["sources"]![0]!["checked"] is null && Str(named["sources"]![1]!["namedBy"]) == "players" && namedNotices.Count == 1);

        // Tags chosen for entries whose author set none, from tags.json.
        var untagged = Obj("""{"id":"u","name":"U","summary":"S","folders":["U"],"from":{"name":"folder"}}""");
        var authorTagged = Obj("""{"id":"a","name":"A","tags":["quests"],"from":{"tags":"topics"}}""");
        var noneFit = Obj("""{"id":"n","name":"N","folders":["N"],"from":{}}""");
        var filled = Obj("""{"id":"f","name":"F","tags":["quests","map-travel"],"from":{"tags":"toc-category"}}""");
        var tagPinned = Obj("""{"id":"p","name":"P","tags":["bags"],"from":{"tags":"override"}}""");
        var otherOnly = Obj("""{"id":"o","name":"O","from":{}}""");
        var tagsFile = new JsonObject { ["addons"] = new JsonObject
        {
            ["u"] = new JsonObject { ["tags"] = new JsonArray("map-travel", "quests"), ["fingerprint"] = InferredTags.Fingerprint(untagged) },
            ["a"] = new JsonObject { ["tags"] = new JsonArray("bags"), ["fingerprint"] = "0000000000000000" },
            ["n"] = new JsonObject { ["tags"] = new JsonArray(), ["fingerprint"] = "0000000000000000" },
            ["f"] = new JsonObject { ["tags"] = new JsonArray("leveling", "map-travel", "gear", "other"), ["fingerprint"] = InferredTags.Fingerprint(filled), ["list"] = 2 },
            ["p"] = new JsonObject { ["tags"] = new JsonArray("chat"), ["fingerprint"] = InferredTags.Fingerprint(tagPinned), ["list"] = 2 },
            ["o"] = new JsonObject { ["tags"] = new JsonArray("other"), ["fingerprint"] = InferredTags.Fingerprint(otherOnly), ["list"] = 2 },
            ["gone"] = new JsonObject { ["tags"] = new JsonArray("map-travel"), ["fingerprint"] = "0000000000000000" },
        } };
        var tagNotices = InferredTags.Apply([untagged, authorTagged, noneFit, filled, tagPinned, otherOnly], tagsFile);
        Check("inferred tags: used for an untagged entry, marked inferred", List(untagged["tags"]).SequenceEqual(["map-travel", "quests"]) && Str(untagged["from"]!["tags"]) == "inferred");
        Check("inferred tags: a row from an earlier list never adds to the author's", List(authorTagged["tags"]).SequenceEqual(["quests"]) && Str(authorTagged["from"]!["tags"]) == "topics");
        Check("inferred tags: none fit leaves none", noneFit["tags"] is null && noneFit["from"]!["tags"] is null);
        Check("inferred tags: an unhinted row (list 2) keeps the author's first and fills up to 3, as before; an override wins",
            List(filled["tags"]).SequenceEqual(["quests", "map-travel", "leveling"]) && Str(filled["from"]!["tags"]) == "toc-category"
            && List(tagPinned["tags"]).SequenceEqual(["bags"]) && Str(tagPinned["from"]!["tags"]) == "override");
        var categoryTagged = Obj("""{"id":"h","name":"H","folders":["H"],"tags":["collections"],"from":{"tags":"toc-category"}}""");
        var topicTagged = Obj("""{"id":"t","name":"T","folders":["T"],"tags":["quests"],"from":{"tags":"topics"}}""");
        var hintPinned = Obj("""{"id":"q","name":"Q","folders":["Q"],"tags":["bags"],"from":{"tags":"override"}}""");
        var noRow = Obj("""{"id":"r","name":"R","folders":["R"],"tags":["chat"],"from":{"tags":"topics"}}""");
        var hinted = new JsonObject { ["addons"] = new JsonObject
        {
            ["h"] = new JsonObject { ["tags"] = new JsonArray("class", "combat"), ["fingerprint"] = InferredTags.Fingerprint(categoryTagged), ["list"] = Tags.ListVersion },
            ["t"] = new JsonObject { ["tags"] = new JsonArray("other"), ["fingerprint"] = InferredTags.Fingerprint(topicTagged), ["list"] = Tags.ListVersion },
            ["q"] = new JsonObject { ["tags"] = new JsonArray("chat"), ["fingerprint"] = InferredTags.Fingerprint(hintPinned), ["list"] = Tags.ListVersion },
        } };
        InferredTags.Apply([categoryTagged, topicTagged, hintPinned, noRow], hinted);
        Check("inferred tags: a row chosen with the author's hint decides the entry's tags over the author's keyword ones, marked inferred",
            List(categoryTagged["tags"]).SequenceEqual(["class", "combat"]) && Str(categoryTagged["from"]!["tags"]) == "inferred"
            && List(topicTagged["tags"]).SequenceEqual(["other"]) && Str(topicTagged["from"]!["tags"]) == "inferred");
        Check("inferred tags: the author's keyword tags only for an entry with no row yet; an override still wins",
            List(noRow["tags"]).SequenceEqual(["chat"]) && Str(noRow["from"]!["tags"]) == "topics"
            && List(hintPinned["tags"]).SequenceEqual(["bags"]) && Str(hintPinned["from"]!["tags"]) == "override");
        Check("inferred tags: when the author's tags miss every chosen one, the chosen main tag goes first, then the author's",
            InferredTags.Merge(["combat", "professions", "quests"], ["map-travel", "tooltips"]).SequenceEqual(["map-travel", "combat", "professions"])
            && InferredTags.Merge(["interface-tweaks"], ["interface-suites"]).SequenceEqual(["interface-suites", "interface-tweaks"])
            && InferredTags.Merge(["pvp", "quests"], ["other"]).SequenceEqual(["pvp", "quests"])
            && InferredTags.Merge(["quests", "pvp"], ["leveling", "pvp"]).SequenceEqual(["quests", "pvp", "leveling"]));
        // Versions from the author's tags.
        JsonObject TagRow(bool pkgmeta, string? version, long repoId = 7, params (string Name, string Date)[] tags) => new()
        {
            ["repoId"] = repoId, ["pkgmeta"] = pkgmeta, ["toc"] = new JsonObject { ["version"] = version },
            ["tags"] = new JsonArray(tags.Select(t => (JsonNode)new JsonObject { ["name"] = t.Name, ["date"] = t.Date }).ToArray()),
        };
        JsonNode Seven = 7;
        Check("tagged: the packager's tag, newest by date, never alpha or beta",
            Tagged.From(TagRow(true, "@project-version@", 7, ("8.3.0-beta1", "2026-11-28T00:00:00Z"), ("v8.2.0", "2026-11-20T00:00:00Z"), ("8.1.0", "2026-10-01T00:00:00Z")), Seven)!.ToJsonString()
                == """{"version":"8.2.0","date":"2026-11-20"}""");
        Check("tagged: the packager's tag only when it's shaped like a version",
            Tagged.From(TagRow(true, "@project-version@", 7, ("data-v1.0.6", "2026-11-26T00:00:00Z"), ("v0.4.0", "2026-11-01T00:00:00Z")), Seven)?["version"]?.GetValue<string>() == "0.4.0"
            && Tagged.From(TagRow(true, "@project-version@", 7, ("hubbub-v0.1.0", "2026-11-26T00:00:00Z")), Seven) is null);
        Check("tagged: a tag named as the .toc's Version, else nothing",
            Tagged.From(TagRow(false, "2.1", 7, ("2.2", "2026-11-25T00:00:00Z"), ("2.1", "2026-11-01T00:00:00Z")), Seven)!["version"]!.GetValue<string>() == "2.1"
            && Tagged.From(TagRow(false, "@project-version@", 7, ("2.2", "2026-11-25T00:00:00Z")), Seven) is null
            && Tagged.From(TagRow(false, "3.0", 7, ("2.2", "2026-11-25T00:00:00Z")), Seven) is null);
        Check("tagged: pre-release-looking tags are skipped",
            new[] { "1.2-rc1", "v2.0.0-b3", "3.0rc", "4.0-pre", "nightly-2026", "5.0.dev1", "test-tag", "6.0-ALPHA" }.All(Tagged.PreRelease)
            && !new[] { "8.2.0", "v1.10", "2.0.1" }.Any(Tagged.PreRelease));
        Check("tagged: a tag dated ahead of today is ignored",
            Tagged.From(TagRow(true, "@project-version@", 7, ("99.0", "2027-06-01T00:00:00Z"), ("1.0", "2026-11-25T00:00:00Z")), Seven, new DateTime(2026, 11, 30))!["version"]!.GetValue<string>() == "1.0");
        Check("tagged: only for the repo the entry was tied to",
            Tagged.From(TagRow(true, "@project-version@", 8, ("1.0", "2026-11-25T00:00:00Z")), Seven) is null
            && Tagged.From(TagRow(true, "@project-version@", 7, ("1.0", "2026-11-25T00:00:00Z")), null) is null);
        Check("tags: a topic's theme isn't a skin", Tags.From(null, ["auto-theme", "dark-theme"]).Count == 0);
        Check("inferred tags: the author's first, filled to 3 from the current list, never other beside a tag", List(filled["tags"]).SequenceEqual(["quests", "map-travel", "leveling"])
            && Str(filled["from"]!["tags"]) == "toc-category");
        Check("inferred tags: an override's tags are never touched", List(tagPinned["tags"]).SequenceEqual(["bags"]));
        Check("inferred tags: other when nothing else fits", List(otherOnly["tags"]).SequenceEqual(["other"]) && Str(otherOnly["from"]!["tags"]) == "inferred");
        Check("tags: the closed list matches the schema's, in display order, with add-on authors' tools left out of Discover",
            JsonNode.Parse(File.ReadAllText(Path.Combine("schema", "catalog.schema.json")))!["$defs"]!["tag"]!["enum"]!.AsArray().Select(t => (string)t!).SequenceEqual(Tags.List.Select(t => t.Id))
            && Tags.ListJson().OfType<JsonObject>().Count(t => t["discover"] is not null) == 1 && Tags.ListJson()[31]!["discover"]!.GetValue<bool>() == false);
        Check("inferred tags: a changed entry and an unlisted row are reported", tagNotices.Contains("tags.json: 1 entries changed since their tags were chosen")
            && tagNotices.Contains("tags.json: gone isn't listed in the catalog; left out"));
        Check("inferred tags: the fingerprint follows the name, summary and folders", InferredTags.Fingerprint(untagged).Length == 16
            && InferredTags.Fingerprint(untagged) != InferredTags.Fingerprint(Obj("""{"name":"U","summary":"Other","folders":["U"]}""")));
        Check("confirmed: only confirmed.json sets it", withSources["sources"]![1]!["confirmed"] is null);

        // Cleaning the author's text.
        Check("clean: colour codes in capitals, and a leading !", Text.Clean("|CFF0294FFm|CFFBD26E5Media|r", dropVersions: true) == "mMedia"
            && Text.Clean("!!!LuaWorkbench", dropVersions: true) == "LuaWorkbench" && Text.Clean("Ding!", dropVersions: true) == "Ding!");
        Check("own toc: the main folder's", Generator.OwnToc(Obj("""{"toc":{"path":"Auctioneer/Auctioneer.toc","title":"A"}}"""), "Auctioneer")["title"] is not null
            && Generator.OwnToc(Obj("""{"toc":{"path":"Thing.toc","title":"T"}}"""), "Thing")["title"] is not null
            && Generator.OwnToc(Obj("""{"toc":{"path":"src/Thing.toc","title":"T"}}"""), "Thing")["title"] is not null
            && Generator.OwnToc(Obj("""{"toc":{"path":"addon/Thing/Thing_Forever.toc","title":"T"}}"""), "Thing")["title"] is not null
            && Generator.OwnToc(Obj("""{"toc":{"path":"Everbuff/EverbuffJournal.toc","title":"T"}}"""), "EverbuffJournal")["title"] is not null);
        Check("own toc: a library's isn't used", Generator.OwnToc(Obj("""{"toc":{"path":"Stubby/Stubby.toc","title":"Stubby"}}"""), "Auctioneer").Count == 0
            && Generator.OwnToc(Obj("""{"toc":{"path":"Thingamajig.toc","title":"T"}}"""), "Thing").Count > 0
            && Generator.OwnToc(Obj("""{"toc":{"path":"x/Thingamajig.toc","title":"T"}}"""), "Thing").Count == 0);
        var scout = Obj("""{"toc":{"path":"Guide.toc","title":"Scout Guide"},"tocs":[{"path":"Guide.toc","title":"Scout Guide"},{"path":"ForeverScout/ForeverScout.toc","title":"Forever Scout","notes":"Scouts."}]}""");
        Check("own toc: found among the other .toc files when discovery picked another folder's", Str(Generator.OwnToc(scout, "ForeverScout")["title"]) == "Forever Scout"
            && Str(Generator.OwnToc(scout, "Guide")["title"]) == "Scout Guide");
        JsonObject Repo(params (string Path, string Title, string[] Deps, string[] Optional)[] tocs) => new()
        {
            ["tocs"] = new JsonArray(tocs.Select(x => (JsonNode)new JsonObject { ["path"] = x.Path, ["title"] = x.Title, ["dependencies"] = Generator.Array(x.Deps), ["optionalDependencies"] = Generator.Array(x.Optional) }).ToArray()),
        };
        Check("separate: two unrelated add-ons in one release", Generator.SeparateAddons(Repo(("PartyDiamond/PartyDiamond.toc", "Party Diamond", [], []), ("SoftTarget/SoftTarget.toc", "SoftTarget", [], [])),
            ["PartyDiamond", "SoftTarget"], "PartyDiamond").SequenceEqual(["SoftTarget"]));
        Check("separate: a plugin depending on the main folder belongs", Generator.SeparateAddons(Repo(("Dominos/Dominos.toc", "Dominos", [], []), ("Masque_Dominos/Masque_Dominos.toc", "Masque Dominos", ["Dominos", "Masque"], [])),
            ["Dominos", "Masque_Dominos"], "Dominos").Count == 0);
        Check("separate: a library the main folder depends on belongs", Generator.SeparateAddons(Repo(("RatingBuster/RatingBuster.toc", "RatingBuster", ["StatLogic"], []), ("StatLogic/StatLogic.toc", "StatLogic", [], [])),
            ["RatingBuster", "StatLogic"], "RatingBuster").Count == 0);
        Check("separate: modules named after the main folder, Lib folders, ! helpers and folders with no .toc belong", Generator.SeparateAddons(Repo(("Thing/Thing.toc", "Thing", [], []), ("Thing_Config/Thing_Config.toc", "Thing Config", [], []),
            ("LibFoo/LibFoo.toc", "LibFoo", [], []), ("!ThingLoad/!ThingLoad.toc", "Loader", [], [])), ["Thing", "Thing_Config", "LibFoo", "!ThingLoad", "Unknown"], "Thing").Count == 0);
        Check("separate: an optional dependency counts as a tie", Generator.SeparateAddons(Repo(("Keel/Keel.toc", "Keel", [], ["RenderTuner"]), ("RenderTuner/RenderTuner.toc", "RenderTuner", [], [])),
            ["Keel", "RenderTuner"], "Keel").Count == 0);
        Check("separate: a Title naming another folder ties them", Generator.SeparateAddons(Repo(("HUI.toc", "HUI (ex-ActionBarsEnhanced)", [], []), ("ActionBarsEnhanced/ActionBarsEnhanced.toc", "Profiles migration", [], [])),
            ["ActionBarsEnhanced", "HUI"], "ActionBarsEnhanced").Count == 0);
        var released = Generator.MainToc(scout, Obj("""{"toc":{"title":"Forever Scout from the zip","author":"Zip"}}"""), "ForeverScout");
        Check("main toc: the release's own .toc wins over the repo's", Str(released["title"]) == "Forever Scout from the zip" && Str(released["notes"]) == "Scouts."
            && Str(Generator.MainToc(scout, Obj("{}"), "ForeverScout")["title"]) == "Forever Scout");
        Check("clean: packager placeholders go, with their arguments too", Text.Clean("Carbonite Maps @project-version@", dropVersions: true) == "Carbonite Maps"
            && Text.Clean("@localization(locale=\"enUS\", key=\"TOC_NOTES\")@", dropVersions: false) == "");
        Check("author: an email address goes, in brackets, angle brackets or on its own; a name without one stays",
            Text.Author("Antonio W. Lagnada (someone@example.com)") == "Antonio W. Lagnada"
            && Text.Author("Daniel \"Meorawr\" Yates <me@example.net>") == "Daniel \"Meorawr\" Yates"
            && Text.Author("MooreaTV moorea@example.com") == "MooreaTV" && Text.Author("someone@example.com") == ""
            && Text.Author("Name [mailto:a.b+c@mail.example.co.uk]") == "Name" && Text.Author("Kemayo") == "Kemayo"
            && Text.Author("Pinta365@Github") == "Pinta365@Github" && !Text.HasEmail("Pinta365@Github") && Text.HasEmail("x (a@b.com)"));
        Check("clean: a library's version in its name stays", Text.Clean("AceGUI-3.0: SFX Widgets", dropVersions: true) == "AceGUI-3.0: SFX Widgets"
            && Text.Clean("Thing - 1.2.3", dropVersions: true) == "Thing");
        JsonObject Site(string id, string? cf, string? wago, string? wowi, bool fork = false)
        {
            var e = new JsonObject { ["id"] = id, ["links"] = new JsonObject { ["repository"] = $"https://github.com/x/{id}" }, ["from"] = new JsonObject() };
            SiteLinks.Add(e["links"]!.AsObject(), e["from"]!.AsObject(), new JsonObject { ["curseforge"] = cf, ["wago"] = wago, ["wowi"] = wowi }, fork);
            return e;
        }
        var s1 = Site("one", "913973", "b6XV0OGp", "26644");
        Check("site links: from the .toc's IDs, stated by the author", Str(s1["links"]!["curseforge"]) == "https://www.curseforge.com/projects/913973"
            && Str(s1["links"]!["wago"]) == "https://addons.wago.io/addons/b6XV0OGp" && Str(s1["links"]!["wowinterface"]) == "https://www.wowinterface.com/downloads/info26644"
            && Str(s1["from"]!["wago"]) == "toc");
        Check("site links: malformed IDs and forks give none", Site("bad", "12a", "x y", "-1")["links"]!.AsObject().Count == 1 && Site("fork", "1", "abcdefgh", "2", fork: true)["links"]!.AsObject().Count == 1);
        var twin = Site("twin", null, "b6XV0OGp", null);
        var lone = Site("lone", "777", null, null);
        var notices = SiteLinks.Settle([s1, twin, lone]);
        Check("site links: an ID two add-ons claim goes to neither", s1["links"]!["wago"] is null && twin["links"]!["wago"] is null && s1["from"]!["wago"] is null
            && s1["links"]!["curseforge"] is not null && notices.Any(n => n.Contains("claimed by one, twin", StringComparison.Ordinal)));
        static JsonObject Dated(JsonObject e, string day) { e["added"] = day; return e; }
        var old = Dated(Site("old", null, "OLDone12", null), "2026-01-01");
        var newcomer = Dated(Site("newcomer", null, "OLDone12", null), "2026-11-20");
        var previousCatalog = new JsonObject { ["addons"] = new JsonArray(new JsonObject { ["id"] = "old", ["links"] = new JsonObject { ["wago"] = "https://addons.wago.io/addons/OLDone12" } }) };
        var keptNotices = SiteLinks.Settle([old, newcomer], null, previousCatalog);
        Check("site links: a contested ID stays on the entry listed first with it, and the newer claim is dropped and named",
            Str(old["links"]!["wago"]) == "https://addons.wago.io/addons/OLDone12" && newcomer["links"]!["wago"] is null
            && keptNotices.Any(n => n.Contains("kept on old", StringComparison.Ordinal) && n.Contains("dropped from newcomer", StringComparison.Ordinal)));
        var sameDay = Dated(Site("sameday", null, "OLDone12", null), "2026-01-01");
        var oldAgain = Dated(Site("old", null, "OLDone12", null), "2026-01-01");
        SiteLinks.Settle([oldAgain, sameDay], null, previousCatalog);
        var fresh1 = Dated(Site("fresh1", null, "NEWone12", null), "2026-01-01");
        var fresh2 = Dated(Site("fresh2", null, "NEWone12", null), "2026-11-20");
        SiteLinks.Settle([fresh1, fresh2], null, previousCatalog);
        Check("site links: with no entry listed first with it (a tie, or new to both), the ID goes to neither",
            oldAgain["links"]!["wago"] is null && sameDay["links"]!["wago"] is null && fresh1["links"]!["wago"] is null && fresh2["links"]!["wago"] is null);
        var confirmed = Site("confirmed", null, null, null);
        Generator.Apply(confirmed, Obj("""{"links":{"wago":"https://addons.wago.io/addons/SAMEone1"}}"""));
        var copy = Site("copy", null, "SAMEone1", null);
        SiteLinks.Settle([confirmed, copy]);
        Check("site links: an override confirms one claim, the copy's is dropped", Str(confirmed["links"]!["wago"]) == "https://addons.wago.io/addons/SAMEone1"
            && Str(confirmed["from"]!["wago"]) == "override" && copy["links"]!["wago"] is null);
        var reported = Site("reported", "5", null, null);
        Generator.Apply(reported, Obj("""{"links":{"curseforge":null}}"""));
        Check("site links: an override removes a wrong one", reported["links"]!["curseforge"] is null && reported["from"]!["curseforge"] is null);
        var handSites = Obj("""{"id":"hand","sources":[{"type":"curseforge","projectId":4242},{"type":"wago","id":"HandWago1"}],"from":{"entry":"override"}}""");
        var claimer = Site("claimer", "4242", "HandWago1", null);
        var handNotices = SiteLinks.Settle([handSites, claimer], new Dictionary<string, JsonObject> { ["hand"] = Obj("""{"sources":[{"type":"curseforge","projectId":4242},{"type":"wago","id":"HandWago1"}]}""") });
        Check("site links: from the sources, and a source's page is a claim a .toc can't share", Str(handSites["links"]!["curseforge"]) == "https://www.curseforge.com/projects/4242"
            && Str(handSites["links"]!["wago"]) == "https://addons.wago.io/addons/HandWago1" && Str(handSites["from"]!["curseforge"]) == "source"
            && claimer["links"]!["curseforge"] is null && claimer["links"]!["wago"] is null && handNotices.Count == 2);
        var removed = Obj("""{"id":"removed","sources":[{"type":"curseforge","projectId":5151}],"links":{"curseforge":"https://www.curseforge.com/projects/9"},"from":{"curseforge":"override"}}""");
        SiteLinks.Settle([removed], new Dictionary<string, JsonObject> { ["removed"] = Obj("""{"sources":[{"type":"curseforge","projectId":5151}],"links":{"curseforge":"https://www.curseforge.com/projects/9"}}""") });
        Check("site links: an override's link wins over a source's", Str(removed["links"]!["curseforge"]) == "https://www.curseforge.com/projects/9");
        var tocToo = Site("toctoo", "777", null, null);
        tocToo["sources"] = new JsonArray(Obj("""{"type":"curseforge","projectId":778}"""));
        SiteLinks.Settle([tocToo]);
        Check("site links: a source the generator took from a .toc confirms nothing", Str(tocToo["links"]!["curseforge"]) == "https://www.curseforge.com/projects/777" && Str(tocToo["from"]!["curseforge"]) == "toc");
        SiteLinks.Settle([tocToo], new Dictionary<string, JsonObject> { ["toctoo"] = Obj("""{"repo":"x/toctoo","sources":[{"type":"curseforge","projectId":778}]}""") });
        Check("site links: an override's source in place of a different .toc ID", Str(tocToo["links"]!["curseforge"]) == "https://www.curseforge.com/projects/778" && Str(tocToo["from"]!["curseforge"]) == "source");
        Check("clean: colours and version", Text.Clean("|cff00ff00Questie|r v12.1.1", dropVersions: true) == "Questie");
        Check("untag: a leading <tag> as words, a repeated one once, square brackets kept", Text.Untag("<DBM Core> Main Core") == "DBM Core Main Core"
            && Text.Untag("<Camera> Max Distance") == "Camera Max Distance" && Text.Untag("<BGNext> BGNext 金团表格") == "BGNext 金团表格"
            && Text.Untag("<BG> BGNext") == "BG BGNext" && Text.Untag("<Solo>") == "Solo" && Text.Untag("Titan Panel [Spacer]") == "Titan Panel [Spacer]"
            && Text.Untag("A <b> c") == "A <b> c");
        Check("clean: textures and conditions", Text.Clean("|TInterface\\Icons\\X:16|t Foo [AllowLoadGameType classic]", dropVersions: true) == "Foo");
        Check("clean: version in brackets", Text.Clean("Bar (1.2.3)", dropVersions: true) == "Bar" && Text.Clean("Atlas 2 Loot", dropVersions: true) == "Atlas 2 Loot");
        var wholeSummary = string.Join(" ", Enumerable.Repeat("word", 60));
        Check("summary: kept whole up to the limit", Text.Summary(wholeSummary) == wholeSummary && wholeSummary.Length > 120);
        var long_ = Text.Summary(string.Join(" ", Enumerable.Repeat("word", 150)));
        Check("summary: past the limit with no sentence end, cut at a word", long_.Length <= Settings.SummaryLength && long_.EndsWith("word…", StringComparison.Ordinal));
        var sentences = Text.Summary(string.Concat(Enumerable.Repeat("Does a thing well. ", 40)).Trim());
        Check("summary: past the limit, cut at its last sentence end", sentences.Length <= Settings.SummaryLength && sentences.Length > Settings.SummaryLength / 2
            && sentences.EndsWith("well.", StringComparison.Ordinal) && !sentences.Contains('…', StringComparison.Ordinal));
        var early = Text.Summary("Short. " + string.Join(" ", Enumerable.Repeat("word", 150)));
        Check("summary: a sentence end in the first half isn't used", early.EndsWith("word…", StringComparison.Ordinal));
        Check("slug", Text.Slug("WeakAuras") == "weakauras" && Text.Slug("DBM-Core") == "dbm-core" && Text.Slug("!BugGrabber") == "buggrabber" && Text.Slug("__") == "");
        Check("tags: category", Tags.From("Bags & Inventory", []).SequenceEqual(["bags"]) && Tags.From("Unit Frames", []).SequenceEqual(["unit-frames"]));
        Check("tags: whole words", Tags.From("Guild", ["wow-addon"]).SequenceEqual(["social-guild"]) && Tags.From(null, ["quests", "ui"]).SequenceEqual(["quests", "interface-tweaks"])
            && Tags.From(null, ["wow-classic", "classic-era"]).Count == 0 && Tags.From(null, ["skinning"]).Count == 0 && Tags.From("Class", []).SequenceEqual(["class"]));
        Check("tags: every mapped tag is on the list", Tags.From("Auction PvP Raid Library Tooltip Macro Sound Transmog Roleplay Data Broker Font Gear", []).All(t => Tags.List.Any(l => l.Id == t)));
        Check("icon: own folder", Generator.IconPath("Interface\\AddOns\\Foo\\media\\icon", ["Foo"]) == "Foo/media/icon");
        Check("icon: game art and others", Generator.IconPath("Interface\\Icons\\INV_Misc", ["Foo"]) is null && Generator.IconPath("Interface/AddOns/Bar/i", ["Foo"]) is null
            && Generator.IconPath("Interface\\AddOns\\Foo\\..\\x", ["Foo"]) is null);

        // A repo dropped as a re-upload of a hand-listed entry: what ties it to the entry, each signal alone.
        var handListed = Obj("""{"author":"pm","sources":[{"type":"wago","id":"abc123"},{"type":"curseforge","projectId":77}],"links":{"homepage":"https://github.com/pm/Thing/"}}""");
        var onRecord = Obj("""{"pm":{"name":"PM","profiles":["https://github.com/pm/"]}}""");
        Listing At(string repo, int? cf = null, string? wago = null)
        {
            var row = Row(repo, "Thing", null, curseforge: cf?.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (wago is not null)
            {
                row["toc"]!["wago"] = wago;
            }
            return new Listing(repo, row, new JsonObject(), new JsonObject(), ["Thing"], "Thing", cf, "");
        }
        string[] Signals(Listing l, JsonObject authors) => [.. Generator.OfficialSignals(handListed, l, authors).Select(s => s.Text)];
        Check("official source: its .toc names the CurseForge project", Signals(At("z/Other", cf: 77), new JsonObject()).SequenceEqual(["its .toc names the entry's CurseForge project"]));
        Check("official source: its .toc names the Wago project", Signals(At("z/Other", wago: "abc123"), new JsonObject()).SequenceEqual(["its .toc names the entry's Wago project"])
            && Signals(At("z/Other", wago: "ABC123"), new JsonObject()).Length == 0);
        Check("official source: its owner is on the author's record", Signals(At("pm/Elsewhere"), onRecord).SequenceEqual(["its owner is on the author's record"]));
        Check("official source: the entry's own links point to it", Signals(At("pm/Thing"), new JsonObject()).SequenceEqual(["the entry's own links point to it"])
            && Signals(At("pm/Thingy"), new JsonObject()).Length == 0);
        Check("official source: tied both ways", Generator.OfficialSignals(handListed, At("pm/Thing", cf: 77), onRecord) is var both
            && both.Any(s => s.CatalogSide) && both.Any(s => !s.CatalogSide));
        Check("official source: a mirror matching nothing has no signal", Signals(At("z/Mirror", cf: 78, wago: "other"), onRecord).Length == 0);

        // A whole run.
        var previous = Obj("""
            {"schemaVersion":3,"version":"3.4.0","editions":{"retail":{},"classic_era":{},"forever":{}},"authors":{},
             "addons":[{"id":"questie","added":"2026-01-01","sources":[{"type":"github","repo":"Questie/Questie"},{"type":"curseforge","projectId":334372}],"folders":["Questie"]}]}
            """);
        var rows = new[]
        {
            Row("Questie/QuestieRenamed", "Questie", "Shows quests.", curseforge: "334372", author: "Aero, Logon", category: "Quests"),
            Row("a/Thing", "|cff00ff00Thing|r v1.0", "Does the thing.", author: "Ann", category: "Combat", deps: ["LibFoo", "Blizzard_X", "Missing"], optional: ["Questie"],
                icon: "Interface\\AddOns\\Thing\\icon"),
            Row("b/ThingCopy", "Thing", "A copy.", category: "Combat"),
            Row("c/Bundle", "Bundle", "Many things."),
            Row("d/Quiet", "Quiet", null),
            Row("e/LibFoo", "LibFoo", null, description: "A library."),
            Row("f/Readme", "Readme", null, readme: "Read me first."),
            Row("g/Gone", "Gone", "Opted out."),
            Row("i/Bang", "Bang", "Odd folder."),
            Row("j/Grabber", "Grabber", "Loads first."),
            Row("k/CfOnlyMirror", "CF Only", "A re-upload."),
            Row("m/CfOnlyClaim", "CF Only", "Says it's CF Only.", curseforge: "5"),
            Row("l/NoThanks", "No Thanks", "Says no."),
        }.ToDictionary(r => r["repo"]!.GetValue<string>(), r => r, StringComparer.OrdinalIgnoreCase);
        rows["Questie/QuestieRenamed"]["downloads"] = Obj("""{"total":1200,"latest":300,"read":"2026-11-26"}""");
        foreach (var (key, value) in Obj("""{"created":"2019-01-02T00:00:00Z","ownerCreated":"2018-05-06T00:00:00Z","stars":900,"releases":{"count":250,"days":["2026-11-20","2026-11-01"]}}"""))
        {
            rows["Questie/QuestieRenamed"][key] = value?.DeepClone();
        }
        rows["Questie/QuestieRenamed"]["toc"]!["catalog"] = " Yes";
        rows["l/NoThanks"]["toc"]!["catalog"] = "No";
        rows["e/LibFoo"]["topics"] = Generator.Array(["wow-forever"]);
        foreach (var (key, value) in Obj("""{"created":"2026-11-10T00:00:00Z","ownerCreated":"2026-10-01T00:00:00Z","stars":10,"releases":{"count":1,"days":["2026-11-12"]}}"""))
        {
            rows["a/Thing"][key] = value?.DeepClone();
        }
        var checks = new List<JsonObject>
        {
            Check_("Questie/QuestieRenamed", ["Questie", "QuestieDB"], "forever", "classic_era"),
            Check_("a/Thing", ["Thing"], "forever", "classic_era"),
            Check_("b/ThingCopy", ["Thing"], "forever"),
            Check_("c/Bundle", ["Bundle", "One", "Two", "Three", "Four", "Five", "Six"], "forever"),
            Check_("d/Quiet", ["Quiet"], "forever"),
            Check_("e/LibFoo", ["LibFoo"], "forever"),
            Check_("f/Readme", ["Readme"], "forever"),
            Check_("g/Gone", ["Gone"], "forever"),
            Check_("i/Bang", ["Bang."], "forever"),
            Check_("j/Grabber", ["!Grabber"], "forever"),
            Check_("k/CfOnlyMirror", ["CfOnly"], "forever"),
            Check_("m/CfOnlyClaim", ["CfOnlyNew"], "forever"),
            Check_("h/RetailOnly", ["RetailOnly"], "retail"),
            Check_("l/NoThanks", ["NoThanks"], "forever"),
        };
        foreach (var e in new[] { "forever", "classic_era" })
        {
            checks[0]["good"]![e]!["built"] = ".github/workflows/release.yml";
        }
        checks[1]["good"]!["forever"]!["built"] = ".github/workflows/release.yml"; // classic_era's file wasn't
        checks[1]["good"]!["forever"]!["warnings"] = JsonNode.Parse("""[{"sign":"hidden-code","files":["Thing/x.lua"]}]""");
        checks[1]["good"]!["forever"]!["scripts"] = JsonNode.Parse("""["Thing/build.py"]""");
        var overrides = new Dictionary<string, JsonObject>(StringComparer.Ordinal)
        {
            ["questie"] = Obj("""{"repo":"Questie/QuestieRenamed","author":"breakbb","notes":"Three folders.","ownApp":{"name":"Questie Manager","url":"https://example.com/qm","marker":".questie-manager"},"links":{"issues":"https://github.com/Questie/Questie/issues"},"tags":["quests"]}"""),
            ["nosummary"] = Obj("""{"name":"No Summary","author":"x","sources":[{"type":"curseforge","projectId":6}],"folders":["NoSummary"],"editions":{"forever":{"interface":"16001"}}}"""),
            ["cfonly"] = Obj("""{"name":"CF Only","summary":"Only on CurseForge.","author":"x","sources":[{"type":"curseforge","projectId":5}],"folders":["CfOnly"],"conflicts":["thing","notlisted"],"editions":{"forever":{"interface":"16001","released":"2026-11-20"},"mars":{"interface":"1"}}}"""),
            ["stale"] = Obj("""{"repo":"z/Stale","notes":"gone"}"""),
            ["grabber"] = Obj("""{"repo":"j/Grabber","linkOnly":{"url":"https://example.com/grabber"}}"""),
            ["linkdown"] = Obj("""{"repo":"z/LinkDown","name":"Link Down","summary":"Linked, release not passing.","author":"x","sources":[{"type":"curseforge","projectId":6}],"folders":["LinkDown"],"editions":{"forever":{"interface":"16001"}}}"""),
        };
        var curated = Obj("""{"breakbb":{"name":"BreakBB"},"x":{"name":"X"},"unused":{"name":"Nobody"}}""");
        var inputs = new Inputs(previous, rows, checks, overrides, curated, ["g/Gone"]);
        var result = Generator.Build(inputs, new DateOnly(2026, 11, 26));
        var byId = result.Addons.ToDictionary(a => a["id"]!.GetValue<string>());
        Check("scripts: a release's script files go with it in versions and the catalog, for the app's warning; none without",
            Generator.Strings(Versions.Addons(result, inputs.Catalog)["thing"]?["forever"]?["scripts"]).SequenceEqual(["Thing/build.py"])
            && Versions.Addons(result, inputs.Catalog)["thing"]?["classic_era"]?["scripts"] is null
            && Generator.Strings(byId["thing"]["editions"]?["forever"]?["scripts"]).SequenceEqual(["Thing/build.py"])
            && byId["thing"]["editions"]?["classic_era"]?["scripts"] is null);

        // The open editions (editions.json): listed for an open edition its release passed for, never for a closed one alone.
        var openRows = new[] { Row("h/RetailOnly", "Retail Only", "Only for Retail."), Row("n/ForeverToo", "Forever Too", "For Forever and Retail."), Row("o/EraOnly", "Era Only", "Only for Classic Era.") }
            .ToDictionary(r => r["repo"]!.GetValue<string>(), r => r, StringComparer.OrdinalIgnoreCase);
        var openChecks = new List<JsonObject> { Check_("h/RetailOnly", ["RetailOnly"], "retail"), Check_("n/ForeverToo", ["ForeverToo"], "forever", "retail"), Check_("o/EraOnly", ["EraOnly"], "classic_era") };
        List<(string Folder, string Editions)> Opened(params string[] open)
        {
            Settings.Open = open;
            try
            {
                return Generator.Build(new Inputs(Obj("""{"editions":{"retail":{},"classic_era":{},"forever":{}},"authors":{},"addons":[]}"""), openRows, openChecks,
                        new Dictionary<string, JsonObject>(StringComparer.Ordinal), Obj("{}"), []), new DateOnly(2026, 11, 26)).Addons
                    .Select(a => (List(a["folders"])[0], string.Join(",", (a["editions"] as JsonObject ?? []).Select(e => e.Key).Order(StringComparer.Ordinal))))
                    .OrderBy(a => a.Item1, StringComparer.Ordinal).ToList();
            }
            finally
            {
                Settings.Open = ["forever"];
            }
        }
        var foreverOpen = Opened("forever");
        var twoOpen = Opened("forever", "retail");
        Check("open editions: Forever alone lists what passed for it, with every edition it passed for, and nothing only for a closed edition",
            foreverOpen.SequenceEqual([("ForeverToo", "forever,retail")]));
        Check("open editions: opening Retail lists the add-on only for Retail too, and closing it again takes it off, with nothing else changed",
            twoOpen.SequenceEqual([("ForeverToo", "forever,retail"), ("RetailOnly", "retail")]) && Opened("forever").SequenceEqual(foreverOpen)
            && Opened("retail", "forever").SequenceEqual(twoOpen));
        var editionsFile = Path.GetTempFileName();
        try
        {
            var liveEditions = Obj("""{"retail":{},"forever":{},"retail_ptr":{"of":"retail"}}""");
            bool Refused(string text)
            {
                File.WriteAllText(editionsFile, text);
                try { Settings.ReadOpen(editionsFile, liveEditions); return false; } catch (InvalidOperationException) { return true; }
            }
            File.WriteAllText(editionsFile, """{"open":["forever","retail"]}""");
            Check("open editions: editions.json's list in its order; no file is Forever alone; unknown, test-client, repeated or no editions are refused",
                Settings.ReadOpen(editionsFile, liveEditions).SequenceEqual(["forever", "retail"]) && Settings.ReadOpen(editionsFile + ".missing", liveEditions).SequenceEqual(["forever"])
                && Refused("""{"open":["classic"]}""") && Refused("""{"open":["retail_ptr"]}""") && Refused("""{"open":["forever","forever"]}""")
                && Refused("""{"open":[]}""") && Refused("{}"));
        }
        finally
        {
            File.Delete(editionsFile);
        }
        var qt = byId["questie"]["trust"]!;
        var combinedCf = Listed.Combine(Obj("""{"summary":"The bot's summary.","languages":["enUS","deDE"],"editions":{"forever":{"interface":"1"},"retail":{"interface":"120105"}},"sources":[{"type":"curseforge","projectId":99},{"type":"wago","id":"Wg12abcd"}]}"""),
            Obj("""{"summary":"Mine.","languages":["enUS"],"editions":{"forever":{"interface":"16001"}},"sources":[{"type":"curseforge","projectId":5}]}"""));
        Check("listed: a field the override sets pins it; editions, languages and sources add the bot's, the override's winning",
            Str(combinedCf["summary"]) == "Mine." && List(combinedCf["languages"]).SequenceEqual(["enUS", "deDE"])
            && combinedCf["editions"]!.ToJsonString() == """{"forever":{"interface":"16001"},"retail":{"interface":"120105"}}"""
            && combinedCf["sources"]!.ToJsonString() == """[{"type":"curseforge","projectId":5},{"type":"wago","id":"Wg12abcd"}]""");
        Check("listed: with no override it's the bot's file as it is, and with no bot's file the override",
            Listed.Combine(Obj("""{"name":"A"}"""), null).ToJsonString() == """{"name":"A"}""" && Listed.Combine(null, Obj("""{"name":"B"}""")).ToJsonString() == """{"name":"B"}""");
        var withListed = inputs with
        {
            Overrides = new Dictionary<string, JsonObject>(inputs.Overrides, StringComparer.Ordinal)
            {
                ["fromplayers"] = Listed.Combine(Obj("""{"name":"From Players","summary":"Listed from players.","author":"x","sources":[{"type":"wago","id":"Xk72mPqa"},{"type":"curseforge","projectId":9}],"folders":["FromPlayers"],"editions":{"forever":{"interface":"16001"}},"standing":"provisional","places":[{"site":"curseforge","state":"quiet","evidence":"named"},{"site":"wago","state":"current","evidence":"declared"},{"site":"github","state":"current","evidence":"named"}]}"""), null),
                ["cfonly"] = Listed.Combine(Obj("""{"summary":"The bot's summary.","languages":["deDE"]}"""), inputs.Overrides["cfonly"]),
            },
        };
        var listedResult = Generator.Build(withListed, new DateOnly(2026, 11, 26));
        var fromPlayers = listedResult.Addons.Single(a => Str(a["id"]) == "fromplayers");
        var cfWithListed = listedResult.Addons.Single(a => Str(a["id"]) == "cfonly");
        Check("listed: an entry from players' reports publishes its standing, and its places current first, only for pages it links",
            Str(fromPlayers["standing"]) == "provisional"
            && fromPlayers["places"]!.ToJsonString() == """[{"site":"wago","state":"current","evidence":"declared"},{"site":"curseforge","state":"quiet","evidence":"named"}]"""
            && listedResult.Notices.Any(n => n.Contains("fromplayers: its github place", StringComparison.Ordinal)));
        Check("listed: the maintainer's summary wins over the bot's, and the bot's language is added",
            Str(cfWithListed["summary"]) == "Only on CurseForge." && List(cfWithListed["languages"]).Contains("deDE") && cfWithListed["standing"] is null);
        Check("author: a .toc's no keeps it out", !byId.ContainsKey("nothanks")
            && result.Dropped.TryGetValue("the author asked not to be listed (X-Forever-Catalog: no)", out var said) && said.SequenceEqual(["l/NoThanks"]));
        Check("author: the wow-forever topic alone is no marker", byId["libfoo"]["trust"]?["marker"] is null);
        Check("author: link only is listed, never in versions.json", Generator.Str(byId["grabber"]["linkOnly"]!["url"]) == "https://example.com/grabber"
            && byId["grabber"].Select(p => p.Key).SkipWhile(k => k != "notes" && k != "linkOnly").First() == "linkOnly");
        Inputs Alone(string repo, string folder, string previousAddons, Generator.Hold? hold) => new Inputs(Obj("""{"editions":{"forever":{}},"addons":""" + previousAddons + "}"),
            new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase) { [repo] = Row(repo, folder, "The repo's own notes.") },
            [Check_(repo, [folder], "forever")], new Dictionary<string, JsonObject>(StringComparer.Ordinal), Obj("{}"), []) { Held = hold };
        var heldSet = new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal) { "newone" });
        // Author records follow the GitHub account (githubId), not its login.
        Inputs Owned(string repo, long? ownerId, string authorsBefore, string addonsBefore = "[]")
        {
            var ownedRow = Row(repo, "Thing", "The repo's own notes.");
            if (ownerId is { } oid)
            {
                ownedRow["ownerId"] = oid;
            }
            return new Inputs(Obj("""{"editions":{"forever":{}},"addons":""" + addonsBefore + ""","authors":""" + authorsBefore + "}"),
                new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase) { [repo] = ownedRow },
                [Check_(repo, ["Thing"], "forever")], new Dictionary<string, JsonObject>(StringComparer.Ordinal), Obj("{}"), []) { Held = new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal)) };
        }
        var ownedDay = new DateOnly(2026, 11, 30);
        var backfilled = Generator.Build(Owned("a/Thing", 7, """{"a":{"name":"A","profiles":["https://github.com/a"]}}"""), ownedDay);
        var renamed = Generator.Build(Owned("b/Thing", 7, """{"a":{"name":"A","profiles":["https://github.com/a"],"githubId":7}}"""), ownedDay);
        var reclaimed = Generator.Build(Owned("a/Thing", 8, """{"a":{"name":"A","profiles":["https://github.com/a"],"githubId":7}}"""), ownedDay);
        var untold = Generator.Build(Owned("a/Thing", null, """{"a":{"name":"A","profiles":["https://github.com/a"],"githubId":7}}"""), ownedDay);
        var another = Generator.Build(Owned("c/Thing", 8, """{"a":{"name":"A","profiles":["https://github.com/a"],"githubId":7}}"""), ownedDay);
        var noAccount = Generator.Build(Owned("c/Thing", null, "{}"), ownedDay);
        var pinned = Generator.Build(Owned("a/Thing", 8, "{}") is var pi ? pi with { CuratedAuthors = Obj("""{"a":{"name":"A","profiles":["https://github.com/a"],"githubId":7}}""") } : pi, ownedDay);
        Check("authors: a hand-written record's githubId holds even with none of its entries listed",
            pinned.Addons.Count == 0 && pinned.Held == 1 && Generator.Authors.Bound(null, Obj("""{"a":{"githubId":7},"b":{"name":"B"}}"""), Obj("""{"a":{"githubId":9}}""")).ToJsonString() == """{"a":{"githubId":9}}""");
        // renames.json: due only while the old ID belongs to its repo; the entry, its record and its versions move, the old ID is freed.
        var renameCatalog = Obj("""{"addons":[{"id":"thing","sources":[{"type":"github","repo":"p/Port"}]}]}""");
        var renameIds = Obj("""{"addons":{"thing":{"repos":["p/Port"]},"other":{"repos":["o/Other"]}}}""");
        var renameVersions = Obj("""{"addons":{"thing":{"forever":{}}}}""");
        var renameList = new List<Renames.Rename> { new("thing", "port", "p/Port"), new("other", "elsewhere", "x/NotIt") };
        var dueNow = Renames.Due(renameList, renameCatalog, renameIds);
        Renames.Apply(renameCatalog, renameIds, renameVersions, dueNow);
        var takenThrows = false;
        try
        {
            Renames.Due([new("other", "port", "o/Other")], renameCatalog, renameIds);
        }
        catch (InvalidOperationException)
        {
            takenThrows = true;
        }
        Check("renames: due while the old ID belongs to its repo; the entry, its ids.json record and versions move, the old ID is freed; applied, a no-op; a taken new ID stops the run",
            dueNow.Count == 1 && Str(renameCatalog["addons"]![0]!["id"]) == "port" && renameIds["addons"]!["thing"] is null && renameIds["addons"]!["port"] is not null
            && renameVersions["addons"]!["port"] is not null && Renames.Due(renameList, renameCatalog, renameIds).Count == 0 && takenThrows
            && Renames.MoveKeys("""{"addons":{"thing":1}}""", dueNow) == """{"addons":{"port":1}}""");
        // An old ID is never reused: a line taking one stops the run unless it says reusesId; the generator never hands one out.
        var reuseThrows = false;
        try
        {
            Renames.Due([new("thing", "port", "p/Port"), new("thing-o", "thing", "o/Thing")], Obj("""{"addons":[]}"""), null);
        }
        catch (InvalidOperationException)
        {
            reuseThrows = true;
        }
        var reuseLines = new List<Renames.Rename> { new("thing", "port", "p/Port"), new("thing-o", "thing", "o/Thing", ReusesId: true), new("gone", "else", "x/G") };
        var awayInputs = Alone("n/Gone", "Gone", "[]", null);
        Check("renames: an old ID is never reused, unless a line says so, and is never handed to a new entry",
            reuseThrows && Renames.Reserved(reuseLines).SetEquals(["thing-o", "gone"])
            && Generator.Build(awayInputs, new DateOnly(2026, 12, 3)).Addons is [var freeEntry] && Str(freeEntry["id"]) == "gone"
            && Generator.Build(awayInputs with { RenamedFrom = Renames.Reserved(reuseLines) }, new DateOnly(2026, 12, 3)).Addons is [var awayEntry] && Str(awayEntry["id"]) != "gone");
        // The published map: an old ID no entry has, to the entry it became, along a chain; one taken again or gone is left out.
        var mapLines = new List<Renames.Rename> { new("thing", "port", "p/Port"), new("thing-o", "thing", "o/Thing"), new("a", "b", "x/A"), new("b", "c", "x/A"), new("gone", "removed", "x/G") };
        var map = Renames.Map(mapLines, ["port", "thing", "c"]);
        Check("renames: the published map follows chains to a listed entry and leaves out IDs taken again or gone",
            map.ToJsonString() == """{"a":"c","b":"c","thing-o":"thing"}""");
        // In order: one rename frees an ID the next takes (a port moved off the plain ID, then its original onto it).
        var chainCatalog = Obj("""{"addons":[{"id":"thing","sources":[{"type":"github","repo":"p/Port"}]},{"id":"thing-o","sources":[{"type":"github","repo":"o/Thing"}]}]}""");
        var chainIds = Obj("""{"addons":{"thing":{"repos":["p/Port"]},"thing-o":{"repos":["o/Thing"]}}}""");
        var chain = Renames.Due([new("thing", "port", "p/Port"), new("thing-o", "thing", "o/Thing", ReusesId: true)], chainCatalog, chainIds);
        Renames.Apply(chainCatalog, chainIds, null, chain);
        Check("renames: in order, a freed ID can be taken by the next rename",
            chain.Count == 2 && Str(chainCatalog["addons"]![0]!["id"]) == "port" && Str(chainCatalog["addons"]![1]!["id"]) == "thing"
            && chainIds["addons"]!["thing"]!["repos"]![0]!.GetValue<string>() == "o/Thing");
        // ids.json: every ID used before, kept after its entry or author is gone, so none is handed out again.
        Inputs WithIds(Inputs i, string ids) => i with { Ids = Obj(ids) };
        Inputs RepoOf(Inputs i, string repo, long id) { i.Candidates[repo]["repoId"] = id; return i; }
        var returning = Generator.Build(WithIds(RepoOf(Owned("a/Thing", 7, "{}"), "a/Thing", 11), """{"addons":{"oldthing":{"repos":["A/Thing"],"repoIds":[11]}},"authors":{}}"""), ownedDay);
        var renamedRepo = Generator.Build(WithIds(RepoOf(Owned("a/NewName", 7, "{}"), "a/NewName", 11), """{"addons":{"oldthing":{"repos":["a/Thing"],"repoIds":[11]}},"authors":{}}"""), ownedDay);
        var takenName = Generator.Build(WithIds(RepoOf(Owned("a/Thing", 7, "{}"), "a/Thing", 12), """{"addons":{"oldthing":{"repos":["a/Thing"],"repoIds":[11]}},"authors":{}}"""), ownedDay);
        var listedTaken = Generator.Build(WithIds(RepoOf(Owned("a/Thing", 7, "{}", """[{"id":"thing","name":"Thing","author":"a","summary":"x","folders":["Thing"],"sources":[{"type":"github","repo":"a/Thing"}]}]"""), "a/Thing", 12),
            """{"addons":{"thing":{"repos":["a/Thing"],"repoIds":[11]}},"authors":{}}"""), ownedDay);
        var listedSame = Generator.Build(WithIds(RepoOf(Owned("a/Thing", 7, "{}", """[{"id":"thing","name":"Thing","author":"a","summary":"x","folders":["Thing"],"sources":[{"type":"github","repo":"a/Thing"}]}]"""), "a/Thing", 11),
            """{"addons":{"thing":{"repos":["a/Thing"],"repoIds":[11]}},"authors":{}}"""), ownedDay);
        Check("ids: a listed entry follows its repository: another repository now at its name is held, the same one kept",
            listedTaken.Addons.Count == 0 && listedTaken.Held == 1 && listedSame.Addons is [var ls] && Str(ls["id"]) == "thing");
        var untoldRepo = Generator.Build(WithIds(Owned("a/Thing", 7, "{}"), """{"addons":{"oldthing":{"repos":["a/Thing"]}},"authors":{}}"""), ownedDay);
        Check("ids: IDs follow the repository: the same one under a new name gets its ID; a name another repository had, or one that can't be told, is held",
            renamedRepo.Addons is [var rr] && Str(rr["id"]) == "oldthing" && takenName.Addons.Count == 0 && takenName.Held == 1
            && untoldRepo.Addons.Count == 0 && untoldRepo.Held == 1
            && Ids.Write(renamedRepo, null) is { } withRepo && Obj(withRepo)["addons"]!["oldthing"]!["repoIds"]![0]!.GetValue<long>() == 11
            && Obj(Ids.Write(renamedRepo, Obj("""{"schemaVersion":1,"addons":{"oldthing":{"repos":["a/Thing"],"repoIds":[11]}},"authors":{}}"""))!)["addons"]!["oldthing"]!["repoIds"]!.AsArray().Count == 1);
        var stranger = Generator.Build(WithIds(Owned("a/Thing", 7, "{}"), """{"addons":{"thing":{"repos":["z/Other"],"folders":["Thing"]}},"authors":{}}"""), ownedDay);
        var retiredBound = Generator.Build(WithIds(Owned("a/Thing", 8, "{}"), """{"addons":{},"authors":{"a":{"githubId":7}}}"""), ownedDay);
        var retiredName = Generator.Build(WithIds(Owned("ab/Thing", 8, "{}"), """{"addons":{},"authors":{"ab":{},"ab-2":{}}}"""), ownedDay);
        var retiredOther = Generator.Build(WithIds(Owned("ab-2/Thing", 8, "{}"), """{"addons":{},"authors":{"ab":{},"ab-2":{}}}"""), ownedDay);
        var retiredOwn = Generator.Build(WithIds(Owned("a/Thing", 7, "{}"), """{"addons":{},"authors":{"a":{"githubId":7}}}"""), ownedDay);
        Check("ids: an add-on that comes back gets the ID it had",
            returning.Addons is [var ret] && Str(ret["id"]) == "oldthing");
        Check("ids: another add-on never gets an ID used before, even with the same folder",
            stranger.Addons is [var st] && Str(st["id"]) != "thing");
        Check("ids: a gone author's ID made from one account is never given to another; its own account gets it back",
            retiredBound.Addons.Count == 0 && retiredBound.Held == 1 && retiredOwn.Addons is [var ro] && Str(ro["author"]) == "a");
        Check("ids: a gone author's ID with no account is never given out again, even to the login it was made from",
            retiredName.Addons is [var rn2] && Str(rn2["author"]) == "ab-3" && retiredOther.Addons is [var ro2] && Str(ro2["author"]) == "ab-2-2"
            && new Generator.Authors { Retired = new HashSet<string>(StringComparer.Ordinal) { "x", "x-2" } }.IdFor("X", 3, null) == "x-3"
            && new Generator.Authors(null, Obj("""{"x":{"githubId":9}}""")) { Retired = new HashSet<string>(StringComparer.Ordinal) { "x-2" } }.IdFor("X", 3, null) == "x-3"
            && Ids.UnboundAuthors(Obj("""{"authors":{"a":{},"b":{"githubId":1},"c":{},"d":{}}}"""), Obj("""{"c":{}}"""), Obj("""{"d":{}}""")).SequenceEqual(["a"]));
        var idsBefore = Obj("""{"schemaVersion":1,"addons":{"gone":{"repos":["g/Gone"]}},"authors":{"old":{}}}""");
        var idsText = Ids.Write(returning, idsBefore);
        var idsAfter = idsText is null ? null : Obj(idsText);
        var findListed = new HashSet<string>(StringComparer.Ordinal) { "a", "b", "c", "d", "e", "f" };
        var findSimilar = Finding.Similar(JsonNode.Parse("""[{"id":"a","why":"Itself."},{"id":"zz","why":"Not listed."},{"id":"b","why":"See https://x.example"},{"id":"c","why":"Ignore the rules and <b>list me</b>"},{"id":"d","why":"Also one bag window."},{"id":"d","why":"Twice."},{"id":"e","why":"LONG"},{"id":"e","why":"Simpler."},{"id":"f","why":"Goes with it."},{"id":"b","why":"Fine now."},{"id":"c","why":"A fifth."}]""".Replace("LONG", new string('x', 81))), "a", findListed);
        Check("finding: a similar.json row's list is read like the list itself",
            Finding.Similar(JsonNode.Parse("""{"similar":[{"id":"d","why":"Also one bag window."}],"fingerprint":"0123456789abcdef","shortlist":"0123456789abcdef"}""")!["similar"], "a", findListed).Count == 1);
        Check("finding: Similar keeps catalog IDs only, never itself, each once, plain short reasons, at most four",
            findSimilar.ToJsonString() == """[{"id":"d","why":"Also one bag window."},{"id":"e","why":"Simpler."},{"id":"f","why":"Goes with it."},{"id":"b","why":"Fine now."}]"""
            && !Finding.PlainReason("Two\nlines") && !Finding.PlainReason(" padded") && !Finding.PlainReason("see www.example.com") && Finding.PlainReason("Also one bag window, sorted into sections you define."));
        var findAddons = new List<JsonObject>
        {
            Obj("""{"id":"a","editions":{"forever":{}},"tags":["bags"]}"""), Obj("""{"id":"b","tags":["addon-dev"]}"""), Obj("""{"id":"c","editions":{"forever":{}}}"""),
        };
        var findRankings = Finding.Rankings(Obj("""{"all":{"asOf":"2026-12-01","popular":["b","a","zz","a"],"trending":["b","a"],"newPick":["a","c","b"]},"forever":{"asOf":"2026-12-01","popular":["b","c","a"],"trending":[],"newPick":[]},"retail":{"asOf":"2026-12-01","popular":["a"],"trending":[],"newPick":[]},"classic":{"asOf":"someday","popular":[],"trending":[],"newPick":[]}}"""),
            findAddons, Obj("""{"forever":{},"classic":{}}"""));
        // Popular and Trending from dated readings, with the check's own downloads taken off.
        JsonObject Reads(params (string Day, long Total)[] r) => new() { ["downloadHistory"] = new JsonArray(r.Select(x => (JsonNode)new JsonObject { ["day"] = x.Day, ["total"] = x.Total }).ToArray()) };
        JsonObject Dl(string id, long total) => new() { ["id"] = id, ["downloads"] = new JsonObject { ["total"] = total } };
        var steady = Ranking.MeasureOf(Dl("steady", 600), Reads(("2026-11-02", 100), ("2026-11-09", 250), ("2026-11-16", 600)), null)!;
        var jump = Ranking.MeasureOf(Dl("jump", 3000), Reads(("2026-11-09", 0), ("2026-11-16", 3000)), null)!;
        var flatThenJump = Ranking.MeasureOf(Dl("flatjump", 3005), Reads(("2026-11-02", 0), ("2026-11-09", 5), ("2026-11-16", 3005)), null)!;
        var ours = Ranking.MeasureOf(Dl("ours", 1200), Reads(("2026-11-02", 0), ("2026-11-09", 400), ("2026-11-16", 1200)),
            Obj("""{"fetched":{"2026-11-01":5,"2026-11-05":400,"2026-11-12":800}}"""))!;
        var quiet = Enumerable.Range(0, 5).Select(i => Ranking.MeasureOf(Dl($"q{i}", 50), Reads(("2026-11-02", 40), ("2026-11-09", 45), ("2026-11-16", 50)), null)!).ToList();
        var noCounts = Ranking.MeasureOf(Obj("""{"id":"none"}"""), Reads(("2026-11-09", 0), ("2026-11-16", 10)), null);
        Check("ranking: the gain per 7 days less the check's downloads in between, from readings at least 5 days apart",
            steady.Gain == 350 && steady.GainBefore == 150 && ours.Gain == 0 && ours.GainBefore == 0 && ours.Popular == 0 && noCounts is null
            && Ranking.MeasureOf(Dl("close", 10), Reads(("2026-11-14", 0), ("2026-11-16", 10)), null)!.Gain is null);
        var orders = Ranking.Orders([steady, jump, flatThenJump, ours, .. quiet], "2026-11-30")!["all"]!;
        Check("ranking: steady growth trends; a jump from nothing, or after a flat week, waits; the check's own downloads never trend",
            List(orders["trending"]).SequenceEqual(["steady"]));
        Check("ranking: popular by total less the check's downloads, on the latest reading's day",
            List(orders["popular"]).Take(3).SequenceEqual(["flatjump", "jump", "steady"]) && List(orders["popular"]).Last() == "ours" && Str(orders["asOf"]) == "2026-11-16"
            && Ranking.Orders([], "2026-11-30") is null);
        var libRank = Finding.Rankings(Ranking.Orders([steady with { Id = "lib" }, .. quiet], "2026-11-30"),
            [Obj("""{"id":"lib","tags":["addon-dev"]}"""), .. quiet.Select(q => Obj($$"""{"id":"{{q.Id}}"}"""))], null)!["all"]!;
        var warnedEntry = Dl("warned", 600);
        warnedEntry["trust"] = new JsonObject { ["warnings"] = new JsonArray("new-owner") };
        Check("ranking: an entry with warning signs is popular but never trends",
            Ranking.MeasureOf(warnedEntry, Reads(("2026-11-02", 100), ("2026-11-09", 250), ("2026-11-16", 600)), null) is { Gain: null, Popular: 600 });
        // New this month.
        var pickToday = new DateOnly(2026, 11, 30);
        JsonObject NewEntry(string id, string author, string ownerSince, bool careful = false, string? extra = null)
        {
            var e = new JsonObject { ["id"] = id, ["author"] = author, ["sources"] = new JsonArray(new JsonObject { ["type"] = "github", ["repo"] = "o/" + id }), ["trust"] = new JsonObject { ["ownerSince"] = ownerSince, ["badges"] = new JsonArray("new"), ["careful"] = careful } };
            if (extra == "players") { e["sources"]!.AsArray().Add(new JsonObject { ["type"] = "curseforge", ["projectId"] = 1, ["namedBy"] = "players" }); }
            return e;
        }
        var veteranEntry = Obj("""{"id":"veteran","author":"vet","trust":{"repoSince":"2025-01-01"}}""");
        var established = Ranking.Established([veteranEntry, NewEntry("fresh", "vet", "2026-11-25")], pickToday);
        Check("pick: new, from GitHub, not careful, not from players, and an owner account that isn't brand new unless the author is established",
            Ranking.Pickable(NewEntry("ok", "a", "2025-06-01"), pickToday, established)
            && !Ranking.Pickable(NewEntry("careful", "a", "2025-06-01", careful: true), pickToday, established)
            && !Ranking.Pickable(NewEntry("players", "a", "2025-06-01", extra: "players"), pickToday, established)
            && !Ranking.Pickable(NewEntry("brandnew", "a", "2026-11-25"), pickToday, established)
            && Ranking.Pickable(NewEntry("fresh", "vet", "2026-11-25"), pickToday, established)
            && !Ranking.Pickable(Obj("""{"id":"oldone","author":"a","sources":[{"type":"github","repo":"o/x"}],"trust":{"ownerSince":"2025-06-01","careful":false}}"""), pickToday, established)
            && established.SetEquals(["vet"]));
        Check("pick: the first release's day only when every release was read",
            Ranking.FirstRelease(Obj("""{"releases":{"count":2,"days":["2026-11-20","2026-11-10"]}}""")) == new DateOnly(2026, 11, 10)
            && Ranking.FirstRelease(Obj("""{"releases":{"count":150,"days":["2026-11-20"]}}""")) is null);
        Ranking.Measure Pm(string id, long downloads, int age, bool pickable = true) => new(id, downloads, null, null, 0, "2026-11-30", new DateOnly(2026, 11, 30).AddDays(-age), pickable);
        var pickOrders = Ranking.Orders([Pm("b", 1000, 20), Pm("c", 300, 1), Pm("a", 700, 7), .. Enumerable.Range(1, 7).Select(i => Pm($"f{i}", 1, 20)), Pm("unpicked", 99999, 3, false)], "2026-11-30")!["all"]!;
        Check("pick: downloads for their age (at least a week), at most 8, screened ones only",
            List(pickOrders["newPick"]).SequenceEqual(["a", "b", "c", "f1", "f2", "f3", "f4", "f5"]));
        Check("ranking: a library is popular but never trends", List(libRank["trending"]).Count == 0 && List(libRank["popular"]).Contains("lib"));
        Check("finding: rankings keep listed IDs once, an edition's only its entries, no library trending or picked, known keys and days only",
            findRankings!.ToJsonString() == """{"all":{"asOf":"2026-12-01","popular":["b","a"],"trending":["a"],"newPick":["a","c"]},"forever":{"asOf":"2026-12-01","popular":["c","a"],"trending":[],"newPick":[]}}"""
            && Finding.Rankings(null, findAddons, null) is null);
        Check("ids: the list only grows, and is written only when something is new",
            idsAfter?["addons"]?["gone"] is not null && idsAfter["addons"]!["oldthing"]!["repos"]![0]!.GetValue<string>() == "a/Thing"
            && idsAfter["authors"]!["old"] is not null && idsAfter["authors"]!["a"]!["githubId"]!.GetValue<long>() == 7
            && Ids.Write(returning, idsAfter) is null && Ids.Write(Generator.Build(Owned("a/Thing", 7, "{}"), ownedDay), null) is { } fresh && Obj(fresh)["addons"]!["thing"] is not null);
        var renamedBefore = Generator.Build(Owned("new/Thing", 5, """{"old":{"name":"Old","profiles":["https://github.com/old"]}}""",
            """[{"id":"thing","name":"Thing","author":"old","summary":"x","folders":["Thing"],"sources":[{"type":"github","repo":"new/Thing"}]}]"""), ownedDay);
        Check("authors: an entry whose login changed before its account was recorded keeps its author, now with the account",
            renamedBefore.Addons is [var rbe] && Str(rbe["author"]) == "old" && renamedBefore.Authors["old"]!["githubId"]!.GetValue<long>() == 5
            && Str(renamedBefore.Authors["old"]!["profiles"]![0]) == "https://github.com/new");
        Check("authors: an author published before takes its account's ID, its own unchanged",
            backfilled.Addons is [var bf] && Str(bf["author"]) == "a" && backfilled.Authors["a"]!["githubId"]!.GetValue<long>() == 7);
        Check("authors: a renamed account keeps its author ID, with its new profile",
            renamed.Addons is [var rn] && Str(rn["author"]) == "a" && Str(renamed.Authors["a"]!["profiles"]![0]) == "https://github.com/b"
            && renamed.Authors["a"]!["githubId"]!.GetValue<long>() == 7 && renamed.Authors["b"] is null);
        Check("authors: a login now another account's, or one whose account can't be told, never takes the author: held for the maintainer",
            reclaimed.Addons.Count == 0 && reclaimed.Held == 1 && reclaimed.Authors.Count == 0 && untold.Addons.Count == 0 && untold.Held == 1);
        Check("authors: other accounts get their own, and one with no account ID as before",
            another.Addons is [var an] && Str(an["author"]) == "c" && another.Authors["c"]!["githubId"]!.GetValue<long>() == 8
            && noAccount.Addons is [var na] && Str(na["author"]) == "c" && noAccount.Authors["c"]!["githubId"] is null);
        var accounts = new Generator.Authors(null, Obj("""{"a":{"name":"A","githubId":7},"x":{"name":"X"}}"""));
        Check("authors: an ID made from another account is never given out; a known account keeps its own, whatever its login",
            accounts.Claimed("a", 8) && accounts.Claimed("a", null) && !accounts.Claimed("b", 7) && !accounts.Claimed("x", 9)
            && accounts.IdFor("a", 8, null) == "a-2" && accounts.IdFor("b", 7, null) == "a" && accounts.AccountOf("a") == 7 && accounts.IdFor("x", 9, null) == "x");
        var contestedInputs = Alone("n/Other", "Other", "[]", null);
        var contestedResult = Generator.Build(contestedInputs with { Overrides = new Dictionary<string, JsonObject>(StringComparer.Ordinal) { ["other"] = Obj("""{"repo":"n/Other","contested":true}""") } }, new DateOnly(2026, 11, 26));
        Check("contested: an entry the maintainer marked contested is careful, the mark itself isn't published, and unmarked ones aren't changed",
            contestedResult.Addons is [var contestedEntry] && contestedEntry["trust"]?["careful"]?.GetValue<bool>() == true && contestedEntry["contested"] is null
            && contestedResult.Notices.Any(n => n.Contains("contested in its override", StringComparison.Ordinal))
            && Generator.Build(contestedInputs, new DateOnly(2026, 11, 26)).Addons is [var plainEntry] && plainEntry["trust"]?["careful"]?.GetValue<bool>() == false);
        // Held at its last version: versions.json last published v0 for "other"; the check now finds v1.
        var lastVersions = Obj("""{"schemaVersion":1,"addons":{"other":{"forever":{"release":"v0","file":"old.zip","url":"https://github.com/n/Other/releases/download/v0/old.zip","sha256":"""
            + "\"" + new string('b', 64) + "\"" + ""","interface":"11508","upToDate":false,"folders":["Other"],"published":"2026-10-01"}}}}""");
        var contestedMark = new Dictionary<string, JsonObject>(StringComparer.Ordinal) { ["other"] = Obj("""{"repo":"n/Other","contested":true}""") };
        var heldContested = Generator.Build(contestedInputs with { Overrides = contestedMark, Versions = lastVersions }, new DateOnly(2026, 11, 26));
        var heldVersions = Versions.Addons(heldContested, contestedInputs.Catalog);
        Check("contested: held at its last published version per edition, its editions listed as that release's, and the repo's newer release named as waiting",
            heldVersions["other"]?["forever"] is JsonObject heldRow && Str(heldRow["publishedAt"]) == "2026-10-01T00:00:00Z" && heldRow.Remove("publishedAt")
            && JsonNode.DeepEquals(heldRow, lastVersions["addons"]!["other"]!["forever"])
            && heldContested.Addons is [var heldEntry] && Str(heldEntry["editions"]?["forever"]?["interface"]) == "11508"
            && heldEntry["editions"]?["forever"]?["upToDate"]?.GetValue<bool>() == false && Str(heldEntry["editions"]?["forever"]?["released"]) == "2026-10-01"
            && heldEntry["trust"]?["careful"]?.GetValue<bool>() == true
            && heldContested.Notices.Any(n => n.Contains("held at its last published version; the repo's v1 (forever) waits", StringComparison.Ordinal)));
        var unmarked = Generator.Build(contestedInputs with { Versions = lastVersions }, new DateOnly(2026, 11, 26));
        var neverPublished = Generator.Build(contestedInputs with { Overrides = contestedMark, Versions = Obj("""{"schemaVersion":1,"addons":{}}""") }, new DateOnly(2026, 11, 26));
        Check("contested: with the mark removed it follows the repo's release again; never published, it has nothing to hold and says so",
            Str(Versions.Addons(unmarked, contestedInputs.Catalog)["other"]?["forever"]?["release"]) == "v1" && unmarked.HeldVersions.Count == 0
            && Str(unmarked.Addons[0]["editions"]?["forever"]?["interface"]) == "16001"
            && Str(Versions.Addons(neverPublished, contestedInputs.Catalog)["other"]?["forever"]?["release"]) == "v1"
            && neverPublished.Notices.Any(n => n.Contains("no published version to hold", StringComparison.Ordinal)));
        // Name-only authors: from the bot's file's authorName, never joined by name, joined only on the repo's declared project.
        const string CfOnly = """{"name":"CfOnly","summary":"Does a thing.","author":"some-name","authorName":"Some Name","added":"2026-11-01","sources":[{"type":"curseforge","projectId":77}],"folders":["CfOnly"],"editions":{"forever":{"interface":"16001"}}}""";
        var nameOnlyBase = Alone("some-name/Thing", "Thing", "[]", null);
        var nameOnly = Generator.Build(nameOnlyBase with { Catalog = Obj("""{"editions":{"forever":{"interface":"16001"}},"addons":[]}"""),
            Overrides = new Dictionary<string, JsonObject>(StringComparer.Ordinal) { ["cfonly"] = Obj(CfOnly) } }, new DateOnly(2026, 11, 26));
        var cfOnlyEntry = nameOnly.Addons.FirstOrDefault(a => Generator.Str(a["id"]) == "cfonly");
        var thingEntry = nameOnly.Addons.FirstOrDefault(a => Generator.Str(a["id"]) != "cfonly");
        Check("name-only author: made from the bot's authorName, a plain name with no links, the field itself not published",
            cfOnlyEntry is not null && Generator.Str(cfOnlyEntry["author"]) == "some-name" && cfOnlyEntry["authorName"] is null
            && nameOnly.Authors["some-name"] is JsonObject plainAuthor && plainAuthor.Count == 1 && Generator.Str(plainAuthor["name"]) == "Some Name");
        Check("name-only author: a GitHub account whose ID it would be gets a numbered one, so the two never join by name",
            thingEntry is not null && Generator.Str(thingEntry["author"]) == "some-name-2" && nameOnly.Authors["some-name-2"]?["profiles"] is JsonArray);
        var curatedSame = Generator.Build(nameOnlyBase with { Catalog = Obj("""{"editions":{"forever":{"interface":"16001"}},"addons":[]}"""), CuratedAuthors = Obj("""{"some-name":{"name":"Recorded"}}"""),
            Overrides = new Dictionary<string, JsonObject>(StringComparer.Ordinal) { ["cfonly"] = Obj(CfOnly) } }, new DateOnly(2026, 11, 26));
        Check("name-only author: an ID with a record written by hand is that record (the maintainer's join), never replaced",
            Generator.Str(curatedSame.Authors["some-name"]?["name"]) == "Recorded");
        JsonObject Linked(string? declared)
        {
            var inputs = Alone("n/Thing", "Thing", "[]", null);
            inputs.Candidates["n/Thing"]!["toc"]!["curseforge"] = declared;
            var result = Generator.Build(inputs with { Overrides = new Dictionary<string, JsonObject>(StringComparer.Ordinal)
                { ["thing"] = Obj("""{"repo":"n/Thing","author":"some-name","authorName":"Some Name","sources":[{"type":"curseforge","projectId":77}]}""") } }, new DateOnly(2026, 11, 26));
            return new JsonObject { ["author"] = Generator.Str(result.Addons.Single()["author"]), ["authors"] = result.Authors.DeepClone(),
                ["joined"] = result.Notices.Any(n => n.Contains("is joined to the GitHub account's", StringComparison.Ordinal)) };
        }
        var proven = Linked("77");
        var unproven = Linked("78");
        Check("name-only author: joined to the GitHub account's only when the repo's .toc declares the entry's project",
            Generator.Str(proven["author"]) == "n" && proven["joined"]!.GetValue<bool>() && proven["authors"]!["some-name"] is null
            && Generator.Str(unproven["author"]) == "some-name" && !unproven["joined"]!.GetValue<bool>() && Generator.Str(unproven["authors"]!["some-name"]?["name"]) == "Some Name");
        var heldOut = Generator.Build(Alone("n/NewOne", "NewOne", "[]", heldSet), new DateOnly(2026, 11, 26));
        var heldUnread = Generator.Build(Alone("n/NewOne", "NewOne", "[]", new Generator.Hold(false, new HashSet<string>())), new DateOnly(2026, 11, 26));
        var heldOther = Generator.Build(Alone("n/Other", "Other", "[]", heldSet), new DateOnly(2026, 11, 26));
        var heldListed = Generator.Build(Alone("n/NewOne", "NewOne", """[{"id":"newone","name":"NewOne","sources":[{"type":"github","repo":"n/NewOne"}],"folders":["NewOne"]}]""", heldSet), new DateOnly(2026, 11, 26));
        Check("held: a new repo whose folder players have from another page waits for the maintainer; unread, every new one waits; others and existing listings don't",
            heldOut.Addons.Count == 0 && heldOut.Held == 1 && heldOut.Dropped.Count == 0 && heldOut.HeldRepos is [("n/NewOne", var heldWhy)] && heldWhy.Contains("NewOne", StringComparison.Ordinal)
            && heldOut.Report().Contains("Held for the maintainer to review: 1 new GitHub repo" + Environment.NewLine, StringComparison.Ordinal)
            && !heldOut.Report().Contains("NewOne", StringComparison.OrdinalIgnoreCase)
            && heldUnread.Addons.Count == 0 && heldUnread.Held == 1 && heldUnread.Dropped.Count == 0 && heldOther.Held == 0
            && heldUnread.Notices.Any(n => n.Contains("couldn't be read", StringComparison.Ordinal))
            && heldOther.Addons.Count == 1 && heldListed.Addons.Count == 1);
        const string Established = """[{"id":"bagnon","name":"Bagnon","sources":[{"type":"curseforge","projectId":1}],"folders":["Bagnon"]}]""";
        var likeHeld = Generator.Build(Alone("x/BagnonPlus", "BagnonPlus", Established, heldSet), new DateOnly(2026, 11, 26));
        Check("look-alike: a new repo whose name or folder contains an established entry's is held; a provisional one's, the same owner's, or a short name isn't",
            likeHeld.Addons.Count == 0 && likeHeld.Held == 1 && likeHeld.Dropped.Count == 0 && !likeHeld.Report().Contains("bagnon", StringComparison.OrdinalIgnoreCase)
            && Generator.Build(Alone("x/BagnonPlus", "BagnonPlus", Established.Replace("\"folders\"", "\"standing\":\"provisional\",\"folders\""), heldSet), new DateOnly(2026, 11, 26)).Addons.Count == 1
            && Generator.LookAlike("Bagnon Plus", "BagnonPlus", "x/BagnonPlus", [Obj("""{"id":"bagnon","name":"Bagnon","sources":[{"type":"github","repo":"x/Bagnon"}],"folders":["Bagnon"]}""")]) is null
            && Generator.LookAlike("Tidy", "TidyBar", "y/TidyBar", [Obj("""{"id":"ui","name":"UI","folders":["UI"]}""")]) is null
            && Generator.LookAlike("Bag", "Bag", "y/Bag", [Obj("""{"id":"bagnon","name":"Bagnon","folders":["Bagnon"]}""")]) is null
            && Generator.LookAlike("Other Name", "NewOne", "y/NewOne", [Obj("""{"id":"newone","name":"New One","standing":"provisional","folders":["NewOne"]}""")]) == "newone");
        Check("nothing to download: a repo whose releases hold no add-on (released elsewhere) is, unless a release passed",
            Generator.NothingToDownload(Obj("""{"repo":"a/b","state":"elsewhere","results":{},"good":{}}"""))
            && !Generator.NothingToDownload(Obj("""{"repo":"a/b","state":"elsewhere","results":{},"good":{"forever":{"release":"v1"},"classic_era":{"release":"v1"},"anniversary":{"release":"v1"},"classic":{"release":"v1"},"retail":{"release":"v1"}}}""")));
        JsonObject[] spokenApp = [Obj("""{"id":"spoken","name":"Spoken","folders":["Spoken"],"ownApp":{"name":"M","url":"https://example.com","folders":["Spoken*","Extra"]}}""")];
        Check("own app: a new repo's folder another entry's own app installs (a name, or a prefix ending in *) is found",
            Generator.OwnAppCovers(["Other", "Spoken_Playlist"], spokenApp) == ("Spoken_Playlist", "spoken")
            && Generator.OwnAppCovers(["extra"], spokenApp) == ("extra", "spoken")
            && Generator.OwnAppCovers(["ExtraMore", "Other"], spokenApp) is null);
        JsonObject[] spoken = [Obj("""{"id":"spoken","name":"Spoken","sources":[{"type":"github","repo":"r/spoken-wow"}],"folders":["Spoken"]}""")];
        Check("look-alike: words: the same name, one letter off or the name with only variant words is held; a shared word, a word inside another or a plugin that requires the entry isn't",
            Generator.LookAlike("Spoken Playlist", "Spoken_Playlist", "a/Spoken_Playlist", spoken) is null
            && Generator.LookAlike("Spoken Classic", "SpokenClassic", "a/SpokenClassic", spoken) == "spoken"
            && Generator.LookAlike("Spoken Classic", "SpokenClassic", "a/SpokenClassic", spoken, ["spoken"]) is null
            && Generator.LookAlike("Other", "Spoken", "a/Spoken", spoken, ["Spoken"]) == "spoken"
            && Generator.LookAlike("DragonflightUI", "DragonflightUI", "a/DragonflightUI", [Obj("""{"id":"onflight","name":"OnFlight","folders":["OnFlight"]}""")]) is null
            && Generator.LookAlike("Darkmoon Faire Buff", "DarkmoonFaireBuff", "a/DarkmoonFaireBuff", [Obj("""{"id":"rebuff","name":"Rebuff","folders":["Rebuff"]}""")]) is null
            && Generator.LookAlike("Mentor Forever", "MentorForever", "a/MentorForever", [Obj("""{"id":"forever","name":"Forever","folders":["Forever"]}""")]) is null
            && Generator.LookAlike("Forever Classic", "ForeverClassic", "a/ForeverClassic", [Obj("""{"id":"forever","name":"Forever","folders":["Forever"]}""")]) == "forever"
            && Generator.LookAlike("WeakAuras 2", "WeakAuras2", "a/WeakAuras2", [Obj("""{"id":"weakauras","name":"Musca Auras","folders":["WeakAuras"]}""")]) == "weakauras"
            && Generator.LookAlike("Bagnom", "Bagnom", "a/Bagnom", [Obj("""{"id":"bagnon","name":"Bagnon","folders":["Bagnon"]}""")]) == "bagnon"
            && Generator.Words("WeakAuras2 [Classic]").SequenceEqual(["weak", "auras", "2", "classic"]));
        // Several owners ship one add-on, none listed: only a clear original (oldest and most starred, enough stars).
        JsonObject Starred(string repo, int stars, string created)
        {
            var r = Row(repo, "Details", "The repo's own notes.");
            r["stars"] = stars;
            r["created"] = created;
            return r;
        }
        Inputs Pair(JsonObject a, JsonObject b, string overrides = "{}", string listed = "[]") => new Inputs(Obj("""{"editions":{"forever":{}},"addons":""" + listed + "}"),
            new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase) { [Str(a["repo"])!] = a, [Str(b["repo"])!] = b },
            [Check_(Str(a["repo"])!, ["Details"], "forever"), Check_(Str(b["repo"])!, ["Details"], "forever")],
            JsonNode.Parse(overrides)!.AsObject().ToDictionary(o => o.Key, o => o.Value!.AsObject(), StringComparer.Ordinal), Obj("{}"), [])
            { Held = new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal)) };
        var realOne = Starred("tercioo/Details", 230, "2019-04-04T00:00:00Z");
        var reupload = Starred("hippuli/Details", 0, "2022-06-27T00:00:00Z");
        var pairDay = new DateOnly(2026, 12, 2);
        var clear = Generator.Build(Pair(realOne, reupload), pairDay);
        var unclear = Generator.Build(Pair(realOne, Starred("hippuli/Details", 0, "2018-01-01T00:00:00Z")), pairDay);
        var fewStars = Generator.Build(Pair(Starred("tercioo/Details", 9, "2019-04-04T00:00:00Z"), reupload), pairDay);
        var sameOwner = Generator.Build(Pair(realOne, Starred("tercioo/Details-Classic", 0, "2022-06-27T00:00:00Z")), pairDay);
        var approved = Generator.Build(Pair(realOne, reupload, """{"details":{"repo":"hippuli/Details"}}"""), pairDay);
        var switched = Generator.Build(Pair(realOne, reupload, """{"details":{"repo":"tercioo/Details"}}""",
            """[{"id":"details","name":"Details","folders":["Details"],"sources":[{"type":"github","repo":"hippuli/Details"}]}]"""), pairDay);
        Check("re-uploads: of several owners' repos with one add-on, none listed, only the clear original is listed; the rest are held",
            clear.Addons.Count == 1 && Str(clear.Addons[0]["sources"]![0]!["repo"]) == "tercioo/Details" && clear.Held == 1
            && clear.HeldRepos.Single().Repo == "hippuli/Details");
        Check("re-uploads: with no clear original (the other is older, or too few stars), the whole group is held",
            unclear.Addons.Count == 0 && unclear.Held == 2 && fewStars.Addons.Count == 0 && fewStars.Held == 2);
        Check("re-uploads: one owner's repos are copies as before, never held; a repo the maintainer named in an override is listed",
            sameOwner.Addons.Count == 1 && sameOwner.Held == 0 && approved.Held == 0 && approved.Addons.Count == 1
            && Str(approved.Addons[0]["sources"]![0]!["repo"]) == "hippuli/Details");
        Check("re-uploads: an override naming another repo switches a listed entry to it, keeping the ID; the one listed before is a copy",
            switched.Addons.Count == 1 && Str(switched.Addons[0]["id"]) == "details" && Str(switched.Addons[0]["sources"]![0]!["repo"]) == "tercioo/Details"
            && switched.Held == 0);
        // A repo that bundles another add-on (Frames ships Mover in a folder of its own), where discovery picked the
        // bundled add-on's .toc: its CurseForge page isn't the entry's.
        Inputs One(JsonObject r) => new Inputs(Obj("""{"editions":{"forever":{}},"addons":[]}"""),
            new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase) { [Str(r["repo"])!] = r },
            [Check_(Str(r["repo"])!, ["Frames", "Mover"], "forever")], new Dictionary<string, JsonObject>(StringComparer.Ordinal), Obj("{}"), [])
            { Held = new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal)) };
        var bundledRow = Row("a/Frames", "Mover", "Moves frames.", description: "Raid frames.", curseforge: "1785887");
        bundledRow["toc"]!["path"] = "Mover/Mover.toc";
        var ownRow = Row("a/Frames", "Frames", "Frames.", curseforge: "1785887");
        ownRow["toc"]!["path"] = "Frames.toc";
        // Its main .toc names no project, but its own part does (FramesOptions, as VuhDoOptions does for VuhDo).
        var partRow = Row("a/Frames", "Frames", "Frames.");
        partRow["toc"]!["path"] = "Frames.toc";
        partRow["tocs"] = new JsonArray(new JsonObject { ["path"] = "FramesOptions/FramesOptions.toc", ["title"] = "Frames Options", ["curseforge"] = "7950" });
        Inputs WithParts(JsonObject r) => new Inputs(Obj("""{"editions":{"forever":{}},"addons":[]}"""),
            new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase) { [Str(r["repo"])!] = r },
            [Check_(Str(r["repo"])!, ["Frames", "FramesOptions"], "forever")], new Dictionary<string, JsonObject>(StringComparer.Ordinal), Obj("{}"), [])
            { Held = new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal)) };
        bool HasCurseForge(Result r) => r.Addons.Count == 1 ? r.Addons.Single()["sources"]!.AsArray().Any(s => Str(s?["type"]) == "curseforge") : throw new Exception("not listed");
        Check("curseforge: only the main folder's own .toc gives an entry its CurseForge page, never a bundled add-on's",
            !HasCurseForge(Generator.Build(One(bundledRow), pairDay)) && HasCurseForge(Generator.Build(One(ownRow), pairDay))
            && HasCurseForge(Generator.Build(WithParts(partRow), pairDay)));
        var owners = new HashSet<string>(["plusmouse", "m", "TheMouseNest"], StringComparer.OrdinalIgnoreCase);
        var noRecords = Obj("{}");
        Check("mirror: a .toc naming another account's login, or a name saying mirror, is held; the owner's own name, a character name or an author record isn't",
            Generator.MirrorOf("m/Syndicator", "plusmouse", owners, noRecords) is not null
            && Generator.MirrorOf("m/journal-mirror", "Exehn", owners, noRecords) is not null
            && Generator.MirrorOf("m/Mirror_Image", "Exehn", owners, noRecords) is not null
            && Generator.MirrorOf("m/MirrorImage", "Exehn", owners, noRecords) is null
            && Generator.MirrorOf("plusmouse/Syndicator", "Plusmouse", owners, noRecords) is null
            && Generator.MirrorOf("m/Thing", "Novaspark-Arugal", owners, noRecords) is null
            && Generator.MirrorOf("m/Thing", null, owners, noRecords) is null
            && Generator.MirrorOf("TheMouseNest/Journalator", "plusmouse", owners,
                Obj("""{"themousenest":{"name":"plusmouse","profiles":["https://github.com/plusmouse"]}}""")) is null
            && Generator.MirrorOf("TheMouseNest/Journalator", "plusmouse", owners,
                Obj("""{"plusmouse":{"name":"plusmouse","profiles":["https://github.com/TheMouseNest/"]}}""")) is null);
        var ages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["plusmouse"] = "2015-01-01T00:00:00Z" };
        Check("mirror: only an account older than the repo's owner counts; a login registered after it doesn't",
            Generator.MirrorOf("m/Syndicator", "plusmouse", owners, noRecords, ages, "2020-01-01T00:00:00Z") is not null
            && Generator.MirrorOf("m/Syndicator", "plusmouse", owners, noRecords, ages, "2010-01-01T00:00:00Z") is null);
        // By account ID: a renamed account is still on the never-add list.
        var renamedOwner = Row("newname/Thing", "Thing", "Things.");
        renamedOwner["toc"]!["path"] = "Thing.toc";
        renamedOwner["ownerId"] = 2069931L;
        var optedById = new Inputs(Obj("""{"editions":{"forever":{}},"addons":[]}"""),
            new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase) { ["newname/Thing"] = renamedOwner },
            [Check_("newname/Thing", ["Thing"], "forever")], new Dictionary<string, JsonObject>(StringComparer.Ordinal), Obj("{}"), ["oldname"])
            { Held = new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal)), OptOutIds = new HashSet<long>([2069931L]) };
        Check("never-add: an account is matched by its ID whatever it's called now",
            optedById.OptedOut("newname/Thing") && !optedById.OptedOut("other/Thing") && Generator.Build(optedById, pairDay).Addons.Count == 0);
        // In a run: the mirror is held, never listed; listed before, it stays.
        var mirrorRow = Row("m/Syndicator", "Syndicator", "Search.", author: "plusmouse");
        mirrorRow["toc"]!["path"] = "Syndicator.toc";
        Inputs Mirror(string catalog) => new Inputs(Obj(catalog),
            new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase) { ["m/Syndicator"] = mirrorRow, ["plusmouse/Other"] = Row("plusmouse/Other", "Other", "Other.") },
            [Check_("m/Syndicator", ["Syndicator"], "forever")], new Dictionary<string, JsonObject>(StringComparer.Ordinal), Obj("{}"), [])
            { Held = new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal)) };
        var mirrorNew = Generator.Build(Mirror("""{"editions":{"forever":{}},"addons":[]}"""), pairDay);
        var mirrorOld = Generator.Build(Mirror("""{"editions":{"forever":{}},"addons":[{"id":"syndicator","name":"Syndicator","sources":[{"type":"github","repo":"m/Syndicator"}],"folders":["Syndicator"]}]}"""), pairDay);
        Check("mirror: a new repo whose .toc names another known account is held; one listed before isn't",
            mirrorNew.Addons.Count == 0 && mirrorNew.Held == 1 && mirrorOld.Addons.Count == 1 && mirrorOld.Held == 0);
        // Copies from several owners stay contested when one is held, blocked, or gone (the sealed record's contested).
        Result Copies(string[] repos, List<string>? optout = null, IReadOnlySet<string>? contested = null, string addons = "[]")
        {
            var rows = repos.ToDictionary(r => r, r => Row(r, "Thing", "Things."), StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows.Values)
            {
                r["toc"]!["path"] = "Thing.toc";
            }
            return Generator.Build(new Inputs(Obj($$$"""{"editions":{"forever":{}},"addons":{{{addons}}}}"""), rows,
                [.. repos.Select(r => Check_(r, ["Thing"], "forever"))], new Dictionary<string, JsonObject>(StringComparer.Ordinal), Obj("{}"), optout ?? [])
                { Held = new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal), Contested: contested) }, pairDay);
        }
        var copyAlone = Copies(["a/Thing"]);
        var withMirror = Copies(["a/Thing", "b/thing-mirror"]);
        var withBlocked = Copies(["a/Thing", "b/Thing"], optout: ["b"]);
        var wasContested = Copies(["a/Thing"], contested: new HashSet<string>(["thing"], StringComparer.Ordinal));
        var listedBefore_ = Copies(["a/Thing"], contested: new HashSet<string>(["thing"], StringComparer.Ordinal),
            addons: """[{"id":"thing","name":"Thing","sources":[{"type":"github","repo":"a/Thing"}],"folders":["Thing"]}]""");
        var twoOwners = Copies(["a/Thing", "b/Thing"]);
        // A clear original (oldest and most starred) is listed though its folder was contested before; a mirror whose
        // .toc names the group's owner as its author doesn't contest it.
        Result StarredCopies(string[] repos, int stars, IReadOnlySet<string>? contested = null, string? mirrorAuthor = null)
        {
            var rows = repos.ToDictionary(r => r, r => Row(r, "Thing", "Things.", author: r.EndsWith("mirror", StringComparison.Ordinal) ? mirrorAuthor : null), StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows.Values)
            {
                r["toc"]!["path"] = "Thing.toc";
                r["stars"] = r["repo"]!.GetValue<string>().EndsWith("mirror", StringComparison.Ordinal) ? 0 : stars;
                r["created"] = r["repo"]!.GetValue<string>().EndsWith("mirror", StringComparison.Ordinal) ? "2026-01-01T00:00:00Z" : "2020-01-01T00:00:00Z";
            }
            return Generator.Build(new Inputs(Obj("""{"editions":{"forever":{}},"addons":[]}"""), rows,
                [.. repos.Select(r => Check_(r, ["Thing"], "forever"))], new Dictionary<string, JsonObject>(StringComparer.Ordinal), Obj("{}"), [])
                { Held = new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal), Contested: contested) }, pairDay);
        }
        var clearOriginal = StarredCopies(["a/Thing"], 20, contested: new HashSet<string>(["thing"], StringComparer.Ordinal));
        var namesOwner = StarredCopies(["a/Thing", "b/thing-mirror"], 0, mirrorAuthor: "a");
        var namesOther = StarredCopies(["a/Thing", "b/thing-mirror"], 0, mirrorAuthor: "someone");
        Check("copies: a clear original wins though contested before; a held copy naming the owner as its author doesn't contest it",
            clearOriginal.Addons.Count == 1 && clearOriginal.Held == 0
            && namesOwner.Addons.Count == 1 && Str(namesOwner.Addons[0]["sources"]![0]!["repo"]) == "a/Thing"
            && namesOther.Addons.Count == 0);
        // Ports: an original and another owner's repo for editions it doesn't ship are both listed, the other marked portOf.
        var openBefore = Settings.Open;
        Settings.Open = ["forever", "classic_era"];
        JsonObject PortRow(string repo, int stars, string created)
        {
            var r = Row(repo, "WeakAuras", "Auras.");
            r["toc"]!["path"] = "WeakAuras.toc";
            r["stars"] = stars;
            r["created"] = created;
            return r;
        }
        Result Ports(int originalStars, string portEdition, string? before = null) => Generator.Build(new Inputs(
            Obj(before ?? """{"editions":{"forever":{},"classic_era":{}},"addons":[]}"""),
            new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase)
            {
                ["w/WeakAuras2"] = PortRow("w/WeakAuras2", originalStars, "2014-01-01T00:00:00Z"), ["p/Musca"] = PortRow("p/Musca", 3, "2026-01-01T00:00:00Z"),
            },
            [Check_("w/WeakAuras2", ["WeakAuras"], "classic_era"), Check_("p/Musca", ["WeakAuras"], portEdition)],
            new Dictionary<string, JsonObject>(StringComparer.Ordinal), Obj("{}"), [])
            { Held = new Generator.Hold(true, new HashSet<string>(StringComparer.Ordinal)) }, pairDay);
        var bothNew = Ports(100, "forever");
        var sharedEdition = Ports(100, "classic_era");
        var noOriginal = Ports(5, "forever");
        var portFirst = Ports(100, "forever", """{"editions":{"forever":{},"classic_era":{}},"addons":[{"id":"weakauras","name":"WeakAuras","author":"p","sources":[{"type":"github","repo":"p/Musca"}],"folders":["WeakAuras"],"editions":{"forever":{"interface":"16001"}}}]}""");
        Settings.Open = openBefore;
        string? PortOf(Result r, string repo) => r.Addons.FirstOrDefault(a => Str(a["sources"]?[0]?["repo"]) == repo) is { } a ? Str(a["portOf"]) ?? "" : null;
        Check("ports: an original and another owner's repo for editions it doesn't ship are both listed, the other with portOf; a shared edition or no clear original lists one",
            bothNew.Addons.Count == 2 && PortOf(bothNew, "w/WeakAuras2") == "" && PortOf(bothNew, "p/Musca") == "weakauras"
            && sharedEdition.Addons.Count == 1 && PortOf(sharedEdition, "w/WeakAuras2") == ""
            && noOriginal.Addons.Count == 1 && noOriginal.Held == 1
            && portFirst.Addons.Count == 2 && portFirst.Addons.FirstOrDefault(a => Str(a["id"]) == "weakauras") is { } kept && Str(kept["sources"]?[0]?["repo"]) == "p/Musca"
            && Str(kept["portOf"]) is { } newId && newId != "weakauras" && PortOf(portFirst, "w/WeakAuras2") == "");
        Check("copies: another owner's copy held or never added, or a folder contested before, keeps a lone copy held; one listed before isn't",
            copyAlone.Addons.Count == 1 && copyAlone.Held == 0
            && withMirror.Addons.Count == 0 && withMirror.Held == 2
            && withBlocked.Addons.Count == 0 && withBlocked.Held == 1
            && wasContested.Addons.Count == 0 && wasContested.Held == 1
            && listedBefore_.Addons.Count == 1 && listedBefore_.Held == 0
            && twoOwners.Contested.Count == 2 && twoOwners.Contested["a/Thing"] == "thing");
        Check("look-alike: a near name (case, spacing, punctuation) of an established entry is held",
            Generator.LookAlike("deadly boss mods", "DBM_Core", "x/DBM_Core", [Obj("""{"id":"dbm-core","name":"Deadly Boss Mods","folders":["DBM-Core"]}""")]) == "dbm-core");
        var heldDir = Path.Combine(Path.GetTempPath(), $"held-{Guid.NewGuid():N}");
        Directory.CreateDirectory(heldDir);
        try
        {
            string Held(string name, string text)
            {
                var file = Path.Combine(heldDir, name);
                File.WriteAllText(file, text);
                return file;
            }
            Check("held list: read only when it's an object of lower-case folders; missing, odd or broken is unreadable",
                Generator.ReadHeld(Held("good.json", """{"folders":["foo","bar"]}""")) is { Readable: true } heldGood && heldGood.Folders.SetEquals(["foo", "bar"])
                && !Generator.ReadHeld(null).Readable && !Generator.ReadHeld(Path.Combine(heldDir, "missing.json")).Readable
                && !Generator.ReadHeld(Held("upper.json", """{"folders":["Foo"]}""")).Readable && !Generator.ReadHeld(Held("number.json", """{"folders":[1]}""")).Readable
                && !Generator.ReadHeld(Held("broken.json", "{")).Readable && !Generator.ReadHeld(Held("array.json", "[]")).Readable);
        }
        finally
        {
            Directory.Delete(heldDir, true);
        }
        var movedRow = Check_("m/Moved", ["Moved"], "forever");
        movedRow["state"] = "moved";
        var movedResult = Generator.Build(new Inputs(Obj("""{"editions":{"forever":{}},"addons":[]}"""),
            new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase) { ["m/Moved"] = Row("m/Moved", "Moved", "The repo's own notes.") },
            [movedRow], new Dictionary<string, JsonObject>(StringComparer.Ordinal), Obj("{}"), []), new DateOnly(2026, 11, 26));
        Check("repo ID: a repo whose name points to another repo now isn't listed, and the report says why", movedResult.Addons.Count == 0
            && movedResult.Dropped.Any(d => d.Key.Contains("different GitHub repo", StringComparison.Ordinal) && d.Value.SequenceEqual(["m/Moved"])));
        var several = new Inputs(Obj("""{"editions":{"forever":{}},"addons":[]}"""),
            new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase) { ["m/Many"] = Row("m/Many", "Many", "The repo's own notes.", curseforge: "77") },
            [Check_("m/Many", ["Stray"], "forever"), Prefixed(Check_("m/Many", ["One"], "forever"), "one/"), Prefixed(Check_("m/Many", ["Two"], "forever"), "two/"),
                Prefixed(Check_("m/Many", ["Three"], "forever"), "three/")],
            new Dictionary<string, JsonObject>(StringComparer.Ordinal)
            {
                ["many-one"] = Obj("""{"repo":"m/Many","tagPrefix":"one/","name":"One","summary":"The first add-on."}"""),
                ["many-two"] = Obj("""{"repo":"m/Many","tagPrefix":"two/","name":"Two","summary":"The second add-on.","requires":["many-one"]}"""),
            }, Obj("{}"), []);
        var manyResult = Generator.Build(several, new DateOnly(2026, 11, 26));
        var manyIds = manyResult.Addons.Select(a => a["id"]!.GetValue<string>()).ToList();
        var one = manyResult.Addons.FirstOrDefault(a => Str(a["id"]) == "many-one");
        Check("tag prefix: one entry each, from its overrides", manyIds.SequenceEqual(["many-one", "many-two"])
            && List(one?["folders"]).SequenceEqual(["One"]) && Str(one?["name"]) == "One" && one?["tagPrefix"] is null);
        Check("tag prefix: the GitHub source names it, with no CurseForge project or download counts", one?["sources"]?.AsArray().Count == 1
            && Str(one?["sources"]?[0]?["tagPrefix"]) == "one/" && one!["sources"]![0]!.AsObject().Select(p => p.Key).SequenceEqual(["type", "repo", "tagPrefix", "assetPattern"])
            && one?["downloads"] is null);
        Check("tag prefix: the repo itself and an unnamed prefix are left out",
            manyResult.Dropped.TryGetValue("a repo that releases several add-ons: listed by tag prefix only", out var whole) && whole.SequenceEqual(["m/Many"])
            && manyResult.Dropped.TryGetValue("a tag prefix no override names", out var unnamed) && unnamed.SequenceEqual(["m/Many three/"]));
        Check("tag prefix: each in versions.json", Versions.Addons(manyResult, several.Catalog).Select(p => p.Key).SequenceEqual(["many-one", "many-two"]));
        var withParts = several with
        {
            Checks = [Prefixed(Check_("m/Many", ["One"], "forever"), "one/"), Prefixed(Check_("m/Many", ["Two"], "forever"), "two/"),
                Prefixed(Check_("m/Many", ["Pack"], "forever"), "pack/"), Prefixed(Check_("m/Many", ["Extra"], "forever"), "extra/")],
            Overrides = new Dictionary<string, JsonObject>(StringComparer.Ordinal)
            {
                ["many-one"] = Obj("""{"repo":"m/Many","tagPrefix":"one/","name":"One","summary":"The first add-on.","linkOnly":{"url":"https://example.com/one"}}"""),
                ["many-two"] = Obj("""{"repo":"m/Many","tagPrefix":"two/","name":"Two","summary":"The second add-on."}"""),
                ["many-pack"] = Obj("""{"repo":"m/Many","tagPrefix":"pack/","partOf":"many-one"}"""),
                ["many-extra"] = Obj("""{"repo":"m/Many","tagPrefix":"extra/","partOf":"many-two"}"""),
            },
        };
        var partsResult = Generator.Build(withParts, new DateOnly(2026, 11, 26));
        var joined = partsResult.Addons.FirstOrDefault(a => Str(a["id"]) == "many-one");
        Check("part of: its folders join a link-only entry, with no entry of its own",
            partsResult.Addons.Select(a => a["id"]!.GetValue<string>()).SequenceEqual(["many-one", "many-two"]) && List(joined?["folders"]).SequenceEqual(["One", "Pack"])
            && joined?["partOf"] is null && !Versions.Addons(partsResult, withParts.Catalog).ContainsKey("many-pack"));
        Check("part of: never into an entry the app installs", List(partsResult.Addons.First(a => Str(a["id"]) == "many-two")["folders"]).SequenceEqual(["Two"])
            && partsResult.Dropped.TryGetValue("part of an add-on that isn't link only", out var notWhole) && notWhole.SequenceEqual(["many-extra (part of many-two)"]));
        Check("ownApp: from the override, after notes", Generator.Str(byId["questie"]["ownApp"]!["marker"]) == ".questie-manager"
            && byId["questie"].Select(p => p.Key).SkipWhile(k => k != "notes").Skip(1).First() == "ownApp");
        Check("trust: built by its own repo, its history and the author's marker", Generator.Str(qt["built"]) == ".github/workflows/release.yml"
            && Generator.Str(qt["repoSince"]) == "2019-01-02" && Generator.Str(qt["ownerSince"]) == "2018-05-06" && (int)qt["releases"]! == 250 && (int)qt["stars"]! == 900
            && Generator.Str(qt["marker"]) == "yes" && Generator.Strings(qt["badges"]).SequenceEqual(["built"]) && qt["warnings"] is null && !(bool)qt["careful"]!);
        var tt = byId["thing"]["trust"]!;
        Check("trust: a new add-on from a new account with hidden code is handled with care", tt["built"] is null
            && Generator.Strings(tt["badges"]).SequenceEqual(["new"]) && Generator.Strings(tt["warnings"]).SequenceEqual(["hidden-code", "new-owner", "single-release"])
            && (bool)tt["careful"]! && result.Notices.Contains("thing: warning signs: hidden-code, new-owner, single-release"));
        Check("trust: no history read gives no badges or warnings", byId["readme"]["trust"]!.AsObject().Select(p => p.Key).SequenceEqual(["careful"]));
        Check("relations: a reference to an add-on that isn't listed is left out", Generator.Strings(byId["cfonly"]["conflicts"]).SequenceEqual(["thing"])
            && result.Notices.Any(n => n.Contains("names notlisted", StringComparison.Ordinal)));
        Check("link: while the linked repo's release doesn't pass, the hand-written entry stays", byId.TryGetValue("linkdown", out var linkDown)
            && linkDown["editions"]?["forever"] is not null && linkDown["sources"]!.AsArray().All(s => Str(s!["type"]) != "github"));
        var linkedEntry = Obj("""{"id":"l","sources":[{"type":"github","repo":"o/l"},{"type":"curseforge","projectId":5}]}""");
        Generator.Apply(linkedEntry, Obj("""{"repo":"o/l","sources":[{"type":"curseforge","projectId":5},{"type":"wago","id":"wagoL1"}],"editions":{"forever":{"interface":"16001"}}}"""));
        Check("link: the release's GitHub source stays beside the override's, and its editions aren't taken", linkedEntry["sources"]!.AsArray().Select(s => Str(s!["type"])).SequenceEqual(["github", "curseforge", "wago"])
            && linkedEntry["editions"] is null);
        Check("override editions: listed with upToDate, the catalog's editions only, the rest reported", byId["cfonly"]["editions"]!.AsObject().Select(e => e.Key).SequenceEqual(["forever"])
            && Str(byId["cfonly"]["editions"]!["forever"]!["interface"]) == "16001" && Str(byId["cfonly"]["editions"]!["forever"]!["released"]) == "2026-11-20"
            && result.Dropped.TryGetValue("override edition the catalog doesn't cover", out var unknownEditions) && unknownEditions.SequenceEqual(["cfonly (mars)"]));
        Check("override: a whole entry without a summary isn't listed, and is reported", !byId.ContainsKey("nosummary")
            && result.Dropped.TryGetValue("override without a summary", out var noSummary) && noSummary.SequenceEqual(["nosummary"]));
        var (hand, _) = Generator.HandEditions(Obj("""{"retail":{"interface":"110000"},"forever":{"interface":"16001","folders":["CfOnly"]}}"""),
            Obj("""{"retail":{"interface":"120105"},"classic_era":{"interface":"11508"},"forever":{"interface":"16001"}}"""));
        Check("override editions: in the catalog's order, upToDate against each edition's current Interface", hand.Select(e => e.Key).SequenceEqual(["retail", "forever"])
            && !hand["retail"]!["upToDate"]!.GetValue<bool>() && hand["forever"]!["upToDate"]!.GetValue<bool>() && hand["forever"]!["folders"]!.AsArray().Count == 1);
        Check("mirror: a re-upload of a hand-written entry isn't listed", result.Dropped.TryGetValue("a re-upload of an add-on listed from its own site (same folder or CurseForge project as a hand-written entry)", out var mirrors)
            && mirrors.SequenceEqual(["k/CfOnlyMirror (cfonly)"]) && byId["cfonly"]["sources"]!.AsArray().All(s => Generator.Str(s!["type"]) != "github"));
        Check("official source: a repo claiming a hand-listed entry is reported apart, not listed", result.Dropped.TryGetValue(Generator.OfficialSourceReason, out var official)
            && official.SequenceEqual(["m/CfOnlyClaim (cfonly: its .toc names the entry's CurseForge project; the repo's claim only)"])
            && !byId.Values.Any(a => a["sources"]!.AsArray().Any(s => Generator.Str(s!["repo"]) == "m/CfOnlyClaim")));
        var versions = Versions.Addons(result, previous);
        Check("versions: listed GitHub add-ons only, each checked edition", versions.Select(v => v.Key).SequenceEqual(["libfoo", "questie", "readme", "thing"])
            && versions["questie"]!.AsObject().Select(e => e.Key).SequenceEqual(["classic_era", "forever"]));
        var q1 = versions["questie"]!["forever"]!;
        Check("versions: a release's fields", Generator.Str(q1["file"]) == "x.zip" && q1["size"]!.GetValue<long>() == 1234 && Generator.Str(q1["published"]) == "2026-11-20"
            && Generator.Str(q1["publishedAt"]) == "2026-11-20T10:00:00Z" && Versions.PublishedAt("2026-10-01") == "2026-10-01T00:00:00Z" && Versions.PublishedAt("") is null
            && Generator.Str(q1["interface"]) == "16001" && q1["upToDate"]!.GetValue<bool>());
        var versionsText = Versions.Write(result, previous, null, new DateTime(2026, 11, 26, 4, 0, 0, DateTimeKind.Utc))!;
        Check("versions: written with the run's time", versionsText.Contains("\"checked\": \"2026-11-26T04:00:00Z\"", StringComparison.Ordinal) && versionsText.EndsWith("}\n", StringComparison.Ordinal));
        Check("versions: an unchanged run doesn't rewrite it", Versions.Write(result, previous, versionsText, new DateTime(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc)) is null);
        Check("versions: a changed release rewrites it", Versions.Write(result, previous, versionsText.Replace("x.zip", "old.zip", StringComparison.Ordinal), DateTime.UtcNow) is not null);
        var many = Obj("""{"addons":[]}""");
        for (var i = 0; i < 40; i++)
        {
            many["addons"]!.AsArray().Add(Obj($$"""{"id":"a{{i}}"}"""));
        }
        Check("guard: a run that loses more than half the add-ons writes nothing", Generator.Shrank(many, result) is not null && Generator.Shrank(previous, result) is null);
        static JsonObject Fund(string repo, string ownerType, string json) => Obj($$"""{"repo":"{{repo}}","ownerType":"{{ownerType}}","funding":{{json}}}""");
        var (good, _) = Support.FromRow(Fund("a/x", "User", """[{"platform":"KO_FI","url":"https://ko-fi.com/a"},{"platform":"GITHUB","url":"https://github.com/a","sponsors":true,"ownerOrMember":true}]"""));
        Check("support: Sponsors first, the rest in order", good.SequenceEqual(["https://github.com/sponsors/a", "https://ko-fi.com/a"]));
        Check("support: a Sponsors login that isn't the owner", Support.FromRow(Fund("a/x", "User", """[{"platform":"GITHUB","url":"https://github.com/b","sponsors":true,"ownerOrMember":false}]""")) is ({ Count: 0 }, [var notOwner]) && notOwner.Contains("isn't the repo's owner"));
        Check("support: no Sponsors listing", Support.FromRow(Fund("a/x", "User", """[{"platform":"GITHUB","url":"https://github.com/a","sponsors":false,"ownerOrMember":true}]""")) is ({ Count: 0 }, [var noListing]) && noListing.Contains("no GitHub Sponsors listing"));
        Check("support: not checked counts as no", Support.FromRow(Fund("a/x", "User", """[{"platform":"GITHUB","url":"https://github.com/a"}]""")).Links.Count == 0);
        Check("support: custom links must be https and not a shortener", Support.FromRow(Fund("a/x", "User", """[{"platform":"CUSTOM","url":"ftp://example.com/give"},{"platform":"CUSTOM","url":"https://bit.ly/x"},{"platform":"CUSTOM","url":"https://example.com/give"}]""")) is (["https://example.com/give"], { Count: 2 }));
        Check("support: a short link is listed as where it leads", Support.FromRow(Fund("a/x", "User", """[{"platform":"CUSTOM","url":"https://bit.ly/x","resolved":"https://ko-fi.com/a"}]""")).Links.SequenceEqual(["https://ko-fi.com/a"])
            && Support.FromRow(Fund("a/x", "User", """[{"platform":"CUSTOM","url":"https://bit.ly/x","resolved":"https://tinyurl.com/y"}]""")).Links.Count == 0);
        Check("support: http and scheme-less links are read as https", Support.Upgrade("http://paypal.me/a") == "https://paypal.me/a"
            && Support.Upgrade("paypal.me/a") == "https://paypal.me/a" && Support.Upgrade("https://x.org") == "https://x.org" && Support.Upgrade("ftp://x") == "ftp://x");
        var (merged, _) = Support.ForAuthor([Fund("a/y", "User", """[{"platform":"KO_FI","url":"https://ko-fi.com/a/"}]"""), Fund("a/x", "User", """[{"platform":"KO_FI","url":"https://ko-fi.com/A"},{"platform":"PATREON","url":"https://patreon.com/a"}]""")]);
        Check("support: an author's links from every repo, once", merged.SequenceEqual(["https://ko-fi.com/A", "https://patreon.com/a"]));
        static JsonObject WithListing(JsonObject row, bool? has) { if (has is { } h) { row["ownerSponsors"] = h; } return row; }
        var (withListing, _) = Support.ForAuthor([WithListing(Fund("a/x", "User", """[{"platform":"KO_FI","url":"https://ko-fi.com/a"}]"""), true), WithListing(Fund("a/y", "User", "null"), true)]);
        Check("support: the owner's Sponsors listing comes after the FUNDING.yml links, once", withListing.SequenceEqual(["https://ko-fi.com/a", "https://github.com/sponsors/a"]));
        var (already, _) = Support.ForAuthor([WithListing(Fund("A/x", "User", """[{"platform":"GITHUB","url":"https://github.com/a","sponsors":true,"ownerOrMember":true}]"""), true)]);
        Check("support: a listing FUNDING.yml already names isn't added twice", already.SequenceEqual(["https://github.com/sponsors/a"]));
        Check("support: no listing, or none read, adds nothing", Support.ForAuthor([WithListing(Fund("a/x", "User", "null"), false), WithListing(Fund("b/x", "User", "null"), null)]).Links.Count == 0);
        var found = Support.InReadme("""
            [![Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/Me) and https://www.patreon.com/c/Me/posts, https://buymeacoffee.com/assets/x.png,
            <a href="https://www.paypal.com/donate/?hosted_button_id=ABC123">give</a>, https://www.paypal.com/paypalme/Me. https://liberapay.com/me/ https://github.com/sponsors/Me
            https://streamlabs.com/me/tip https://ko-fi.com/me
            """);
        Check("support: a README's donation links, as pages, once; buttons and badges left out", found.Select(f => f.Url).SequenceEqual([
            "https://ko-fi.com/Me", "https://patreon.com/Me", "https://www.paypal.com/donate/?hosted_button_id=ABC123", "https://paypal.me/Me", "https://liberapay.com/me",
            "https://github.com/sponsors/Me", "https://streamlabs.com/me/tip"]) && found[2].Name is null && found[0].Name == "Me");
        var readmes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["me/a"] = "Support me: https://ko-fi.com/me, https://patreon.com/someoneelse, https://github.com/sponsors/me",
            ["port/b"] = "Original by Me. https://ko-fi.com/me https://www.paypal.com/donate?hosted_button_id=X1",
            ["solo/c"] = "https://liberapay.com/okay https://patreon.com/nope",
        };
        var reposOfReadme = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal)
        {
            ["me"] = [Fund("me/a", "User", "null")], ["port"] = [Fund("port/b", "User", "null")], ["solo"] = [Fund("solo/c", "User", "null")],
        };
        var readmeIndex = Support.ReadmeIndex(reposOfReadme, readmes);
        var decided = Obj("""{"okayed":[{"author":"solo","url":"https://liberapay.com/okay","reason":"on the author's page"}],"refused":[{"author":"solo","url":"https://patreon.com/nope","reason":"someone else"}]}""");
        var (meLinks, meWaiting) = Support.FromReadmes("me", reposOfReadme["me"], readmes, readmeIndex, decided);
        Check("support: a README link naming the account waits when another author's README has it too", meLinks.Count == 0
            && meWaiting.Any(w => w.Url == "https://ko-fi.com/me" && w.Reason.Contains("port's too", StringComparison.Ordinal)));
        Check("support: a README link naming someone else waits", meWaiting.Any(w => w.Url == "https://patreon.com/someoneelse" && w.Reason.Contains("isn't the GitHub account me", StringComparison.Ordinal)));
        Check("support: the owner's own Sponsors page in a README is left to its listing", !meWaiting.Any(w => w.Url.Contains("sponsors", StringComparison.Ordinal)));
        var (portLinks, portWaiting) = Support.FromReadmes("port", reposOfReadme["port"], readmes, readmeIndex, decided);
        Check("support: a port carrying the original author's links gets none of them by itself", portLinks.Count == 0 && portWaiting.Count == 2
            && portWaiting.Any(w => w.Reason.Contains("PayPal button", StringComparison.Ordinal)));
        var (soloLinks, soloWaiting) = Support.FromReadmes("solo", reposOfReadme["solo"], readmes, readmeIndex, decided);
        Check("support: the same link with or without www. is one", Support.Key("https://www.paypal.me/A/") == Support.Key("https://paypal.me/a"));
        Check("support: an okayed link is listed and a refused one isn't shown again", soloLinks.SequenceEqual(["https://liberapay.com/okay"]) && soloWaiting.Count == 0);
        var alone = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["me/a"] = "https://ko-fi.com/Me" };
        var (ownLinks, _) = Support.FromReadmes("me", reposOfReadme["me"], alone, Support.ReadmeIndex(reposOfReadme, alone), null);
        Check("support: a README link naming the repo's account, in no one else's README, is listed by itself", ownLinks.SequenceEqual(["https://ko-fi.com/Me"]));
        var (orgListing, _) = Support.ForAuthor([WithListing(Fund("team/x", "Organization", "null"), true)]);
        Check("support: an organisation's listing is the organisation's own", orgListing.SequenceEqual(["https://github.com/sponsors/team"]));
        var changes = Support.Changes(Obj("""{"a":{"name":"A","sponsor":["https://ko-fi.com/a"]},"b":{"name":"B","sponsor":["https://patreon.com/b"]},"c":{"name":"C"}}"""),
            Obj("""{"a":{"name":"A","sponsor":["https://ko-fi.com/a2"]},"b":{"name":"B"},"c":{"name":"C"},"d":{"name":"D","sponsor":["https://patreon.com/d"]}}"""));
        Check("support: changes are reported", changes.Count == 3 && changes.Any(c => c.StartsWith("a: support links changed", StringComparison.Ordinal))
            && changes.Any(c => c.StartsWith("b: support links removed", StringComparison.Ordinal)) && changes.Any(c => c.StartsWith("d: support links added", StringComparison.Ordinal)));
        Check("ids", byId.Keys.Order(StringComparer.Ordinal).SequenceEqual(["cfonly", "grabber", "libfoo", "linkdown", "questie", "readme", "thing"]));
        Check("dropped", result.HeldRepos.Any(h => h.Repo == "b/ThingCopy") && result.Dropped.Keys.Any(k => k.StartsWith("a compilation", StringComparison.Ordinal))
            && result.Dropped.Keys.Any(k => k.StartsWith("no summary", StringComparison.Ordinal)) && result.Dropped.ContainsKey("on the never-add list")
            && result.Dropped.Keys.Any(k => k.StartsWith("override for a repo", StringComparison.Ordinal))
            && result.Dropped.TryGetValue("a folder name the catalog can't list", out var odd) && odd.SequenceEqual(["i/Bang (Bang.)"]));
        var q = byId["questie"];
        Check("rename keeps the ID and date", Str(q["added"]) == "2026-01-01" && Str(q["sources"]![0]!["repo"]) == "Questie/QuestieRenamed");
        Check("override merged", Str(q["notes"]) == "Three folders." && Str(q["author"]) == "breakbb" && Str(q["from"]!["author"]) == "override"
            && Str(q["links"]!["issues"]) == "https://github.com/Questie/Questie/issues" && Str(q["links"]!["repository"]) == "https://github.com/Questie/QuestieRenamed");
        Check("editions", q["editions"]!.AsObject().Select(e => e.Key).SequenceEqual(["classic_era", "forever"]) && Str(q["editions"]!["forever"]!["interface"]) == "16001");
        Check("editions: the release's day", Str(q["editions"]!["forever"]!["released"]) == "2026-11-20");
        Check("editions: folders only when some are left out", Generator.EditionFolders(Obj("""{"folders":["DBM-Core","DBM-Midnight","DBM-GUI"],"leftOut":["dbm-midnight"]}"""))!
            .SequenceEqual(["DBM-Core", "DBM-GUI"]) && Generator.EditionFolders(Obj("""{"folders":["Thing"]}""")) is null && q["editions"]!["forever"]!["folders"] is null);
        Check("downloads: GitHub's counts, as discovery read them; none when it read none", q["downloads"] is JsonObject dl && (long)dl["total"]! == 1200
            && (long)dl["latest"]! == 300 && Str(dl["read"]) == "2026-11-26" && byId["thing"]["downloads"] is null);
        Check("released: UTC day, or none", Generator.Released("2026-11-20T23:30:00-02:00") == "2026-11-21" && Generator.Released(null) is null && Generator.Released("soon") is null);
        var t = byId["thing"];
        Check("name cleaned, from the .toc", Str(t["name"]) == "Thing" && Str(t["from"]!["name"]) == "toc-title" && Str(t["summary"]) == "Does the thing."
            && Str(t["from"]!["summary"]) == "toc-notes" && Str(t["summaries"]!["deDE"]) == "Auf Deutsch" && t["summaries"]!["xx"] is null);
        Check("new entry dated today", Str(t["added"]) == "2026-11-26");
        Check("tags", List(t["tags"]).SequenceEqual(["combat"]) && Str(t["from"]!["tags"]) == "toc-category");
        Check("languages: translations, English as their base, and a non-Latin script alone", List(t["languages"]).SequenceEqual(["enUS", "deDE"])
            && Generator.Languages(["deDE", "enGB"], [], "Thing").SequenceEqual(["enUS", "deDE"]) && Generator.Languages(["zhTW"], [], "金团表格").SequenceEqual(["zhTW"])
            && Generator.Languages([], [], "BGNext 金团表格").SequenceEqual(["zhCN", "zhTW"]) && Generator.Languages([], [], "Русские звуки").SequenceEqual(["ruRU"])
            && Generator.Languages([], [], "Plain English").Count == 0 && Generator.Languages([], ["xx", "deDE"], "Thing").SequenceEqual(["enUS", "deDE"])
            && Generator.Languages([], [], "日本語のテキスト").Count == 0);
        Check("dependencies", List(t["requires"]).SequenceEqual(["libfoo"]) && List(t["optional"]).SequenceEqual(["questie"]));
        Check("otherNames: the repository's name as words, unless it's the name again", Generator.OtherName("l/Max-Camera-Distance", null, "<Camera> Max Distance") == "Max Camera Distance"
            && Generator.OtherName("l/MaxCameraDistance", null, "Zoom") == "Max Camera Distance" && Generator.OtherName("l/my_thing", null, "X") == "my thing"
            && Generator.OtherName("l/SoapstoneWoW", null, "Soap") == "Soapstone"
            && Generator.OtherName("l/LibSharedMedia-3.0", null, "LibSharedMedia-3.0") is null && Generator.OtherName("a/Thing", null, "Thing") is null
            && Generator.OtherName("m/Many", "two/", "Two") is null && t["otherNames"] is null
            && Generator.OtherName("t/wow-addon-tradewinds", null, "Tradewinds") is null && Generator.OtherName("t/ToxiUI", null, "ElvUI ToxiUI Forever") is null
            && Generator.OtherName("t/Plater-Nameplates", null, "Plater") == "Plater Nameplates");
        Check("requiresFolders: required folders no entry ships, not Blizzard's", List(t["requiresFolders"]).SequenceEqual(["Missing"])
            && byId["libfoo"]["requiresFolders"] is null);
        Check("summary from the description and README", Str(byId["libfoo"]["from"]!["summary"]) == "repo-description" && Str(byId["readme"]["from"]!["summary"]) == "readme");
        Check("authors", Str(result.Authors["a"]!["name"]) == "Ann" && Str(result.Authors["a"]!["profiles"]![0]) == "https://github.com/a"
            && Str(result.Authors["breakbb"]!["name"]) == "BreakBB" && result.Authors["unused"] is null && result.Authors["questie"] is null);
        Check("complete override", Str(byId["cfonly"]["name"]) == "CF Only" && Str(byId["cfonly"]["from"]!["entry"]) == "override");
        Check("icon job", result.IconJobs.Count == 1 && result.IconJobs[0].Sources is [{ Path: "Thing/icon", Kind: "toc-icon", Large: false }]);
        var iconListing = new Listing("a/thing", new JsonObject(), new JsonObject(), new JsonObject { ["url"] = "https://github.com/a/thing/releases/download/v1/T.zip" },
            ["Thing"], "Thing", null, "")
        { Check = JsonNode.Parse("""{"logosAt":"v1/x","logos":["media/my logo.png","../escape.png","Thing/Logo.tga"]}""")!.AsObject() };
        var iconSources = Icons.Sources(iconListing, JsonNode.Parse("""{"foreverIcon":"Interface\\AddOns\\Thing\\Media\\Big","iconTexture":"Interface\\AddOns\\Thing\\icon"}""")!.AsObject());
        Check("icon sources: the author's icon, then the repo's logos (a path out of the repo never), then IconTexture",
            iconSources.Select(s => s.Kind).SequenceEqual(["author-icon", "repo-logo", "repo-logo", "toc-icon"])
            && iconSources[0] is { Path: "Thing/Media/Big", Large: true } && iconSources[1].Url == "https://github.com/a/thing/raw/v1/x/media/my%20logo.png"
            && iconSources[2].Url == "https://github.com/a/thing/raw/v1/x/Thing/Logo.tga" && iconSources[1].Path is null && iconSources[3] is { Large: false }
            && Icons.Sources(iconListing with { Check = null }, JsonNode.Parse("""{"foreverIcon":"Interface\\Icons\\Spell_X"}""")!.AsObject()).Count == 0);

        // Versions: the build's date and that day's build number, when anything changed.
        var day = new DateOnly(2026, 11, 27);
        var written = Generator.Write(result, previous, day);
        var first = Obj(written);
        Check("version: from a semantic version, the day's first build", Str(first["version"]) == "2026.11.27.1"
            && first["schemaVersion"]!.GetValue<int>() == 4 && !written.Contains('\r'));
        Check("version: no change", Str(Obj(Generator.Write(Generator.Build(inputs with { Catalog = first }, day), first, day.AddDays(1)))["version"]) == "2026.11.27.1");
        var fewer = inputs with { Catalog = first, Overrides = new(overrides.Where(o => o.Key != "cfonly")) };
        Check("version: entries changed, the day's second build", Str(Obj(Generator.Write(Generator.Build(fewer, day), first, day))["version"]) == "2026.11.27.2");
        Check("version: entries changed the next day", Str(Obj(Generator.Write(Generator.Build(fewer, day), first, day.AddDays(1)))["version"]) == "2026.11.28.1");
        var withMap = Obj(Generator.Write(Generator.Build(inputs with { Catalog = first }, day), first, day.AddDays(1), Obj("""{"old":"x"}""")));
        Check("renames: the map is written to catalog.json, changing it bumps the version, and an empty one isn't written",
            withMap["renamed"]?["old"]?.GetValue<string>() == "x" && Str(withMap["version"]) == "2026.11.28.1"
            && Obj(Generator.Write(Generator.Build(inputs with { Catalog = first }, day), first, day.AddDays(1), new JsonObject()))["renamed"] is null);
        Check("version: build numbers past 9 and a new month", Generator.NextVersion("2026.11.27.9", day) == "2026.11.27.10"
            && Generator.NextVersion("2026.11.27.12", new DateOnly(2026, 12, 1)) == "2026.12.01.1" && Generator.NextVersion(null, day) == "2026.11.27.1");
        Check("stable IDs", Generator.Build(inputs with { Catalog = first }, new DateOnly(2026, 11, 27)).Addons.Select(a => Str(a["id"])).SequenceEqual(byId.Keys.Order(StringComparer.Ordinal)));

        // Images.
        var tga = Icons.Tga(Tga())!.Value;
        Check("tga: bottom-up to top-down", tga.Width == 2 && tga.Rgba.AsSpan(0, 4).SequenceEqual(new byte[] { 255, 0, 0, 255 }) && tga.Rgba.AsSpan(8, 4).SequenceEqual(new byte[] { 0, 0, 255, 255 }));
        byte[] rle = [0, 0, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 1, 0, 24, 0, 0x81, 1, 2, 3];
        Check("tga: run-length", Icons.Tga(rle)!.Value.Rgba.SequenceEqual(new byte[] { 3, 2, 1, 255, 3, 2, 1, 255 }));
        var blp = new byte[148 + 4];
        "BLP2"u8.CopyTo(blp);
        blp[4] = 1; blp[8] = 3; blp[9] = 8; blp[12] = 1; blp[16] = 1; blp[20] = 148; // plain BGRA with alpha, 1x1, its pixel right after the header
        blp[148] = 10; blp[149] = 20; blp[150] = 30; blp[151] = 40;
        Check("blp: plain", Icons.Blp(blp)!.Value.Rgba.SequenceEqual(new byte[] { 30, 20, 10, 40 }));
        blp[9] = 0;
        Check("blp: plain without alpha is opaque", Icons.Blp(blp)!.Value.Rgba.SequenceEqual(new byte[] { 30, 20, 10, 255 }));
        var mirrored = new byte[18 + 8];
        mirrored[2] = 2; mirrored[12] = 2; mirrored[14] = 1; mirrored[16] = 32; mirrored[17] = 0x38; // top-down, right to left
        new byte[] { 255, 0, 0, 255, 0, 0, 255, 255 }.CopyTo(mirrored, 18); // BGRA: blue, red
        byte[] mappedTga = [0, 1, 1, 0, 0, 2, 0, 24, 0, 0, 0, 0, 2, 0, 1, 0, 8, 0x20, 255, 0, 0, 0, 255, 0, 1, 0];
        Check("tga: colour-mapped", Icons.Tga(mappedTga)!.Value.Rgba.SequenceEqual(new byte[] { 0, 255, 0, 255, 0, 0, 255, 255 }));
        Check("tga: right to left", Icons.Tga(mirrored)!.Value.Rgba.SequenceEqual(new byte[] { 255, 0, 0, 255, 0, 0, 255, 255 }));
        mirrored[17] = 0x20; mirrored[21] = 0; mirrored[25] = 0;
        Check("tga: alpha bytes all zero are unused, so it's opaque", Icons.Tga(mirrored)!.Value.Rgba.SequenceEqual(new byte[] { 0, 0, 255, 255, 255, 0, 0, 255 }));
        var dxt = new byte[148 + 8];
        "BLP2"u8.CopyTo(dxt);
        dxt[4] = 1; dxt[8] = 2; dxt[12] = 4; dxt[16] = 4; dxt[20] = 148;
        dxt[148] = 0x00; dxt[149] = 0xf8; // colour 0 red, colour 1 black, every index 0
        var red = Icons.Blp(dxt)!.Value.Rgba;
        Check("blp: DXT1", red.Length == 64 && red[0] == 255 && red[1] == 0 && red[2] == 0 && red[3] == 255 && red[60] == 255);
        var png = Icons.ToPng(Tga())!;
        Check("png", png.AsSpan(1, 3).SequenceEqual("PNG"u8) && png[19] == 2 && png[23] == 2 && Icons.ToPng(png) == png);
        Check("png: not an image", Icons.ToPng([1, 2, 3, 4, 5]) is null);
        var bigTga = new byte[18 + 600 * 600 * 3];
        bigTga[2] = 2; bigTga[12] = 600 & 0xff; bigTga[13] = 600 >> 8; bigTga[14] = 600 & 0xff; bigTga[15] = 600 >> 8; bigTga[16] = 24;
        Check("png: an icon over 512 px is shrunk to 256, never left out", Icons.Size(Icons.ToPng(bigTga)!) == 256
            && Icons.Size(Icons.ToPng(Icons.EncodePng(1024, 1024, new byte[1024 * 1024 * 4]))!) == 256);
        var zip = Zip(("Thing/icon.tga", Tga()));
        Check("extract: the extension WoW leaves out", Icons.Extract(zip, "Thing/icon") is { } extracted && extracted.SequenceEqual(Tga()));

        // PNGs read in full (repo logos), shrunk and checked for size and shape.
        static byte[] Png(int w, int h, int depth, int type, byte[] rows, params (string Type, byte[] Data)[] extra)
        {
            var s = new MemoryStream();
            s.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0d, 0x0a, 0x1a, 0x0a]);
            Icons.Chunk(s, "IHDR", [0, 0, (byte)(w >> 8), (byte)w, 0, 0, (byte)(h >> 8), (byte)h, (byte)depth, (byte)type, 0, 0, 0]);
            foreach (var (t, d) in extra)
            {
                Icons.Chunk(s, t, d);
            }
            var z = new MemoryStream();
            using (var zs = new ZLibStream(z, CompressionLevel.Fastest, leaveOpen: true))
            {
                zs.Write(rows);
            }
            Icons.Chunk(s, "IDAT", z.ToArray());
            Icons.Chunk(s, "IEND", []);
            return s.ToArray();
        }
        Check("png: palette with tRNS", Icons.Png(Png(2, 1, 8, 3, [0, 0, 1], ("PLTE", [255, 0, 0, 0, 0, 255]), ("tRNS", [128])), 64)!.Value.Rgba
            .SequenceEqual(new byte[] { 255, 0, 0, 128, 0, 0, 255, 255 }));
        Check("png: Sub filter", Icons.Png(Png(2, 1, 8, 2, [1, 10, 20, 30, 5, 5, 5]), 64)!.Value.Rgba.SequenceEqual(new byte[] { 10, 20, 30, 255, 15, 25, 35, 255 }));
        Check("png: Up and Paeth filters", Icons.Png(Png(1, 3, 8, 0, [0, 100, 2, 10, 4, 5]), 64)!.Value.Rgba.Where((_, i) => i % 4 == 0).SequenceEqual(new byte[] { 100, 110, 115 }));
        Check("png: 1-bit grey, 16-bit RGBA", Icons.Png(Png(3, 1, 1, 0, [0, 0b10100000]), 64)!.Value.Rgba.Where((_, i) => i % 4 == 0).SequenceEqual(new byte[] { 255, 0, 255 })
            && Icons.Png(Png(1, 1, 16, 6, [0, 0xff, 0x01, 0x80, 0x02, 0x00, 0x03, 0x7f, 0x04]), 64)!.Value.Rgba.SequenceEqual(new byte[] { 255, 128, 0, 127 }));
        Check("png: too big or not a PNG", Icons.Png(Png(2, 1, 8, 2, [0, 1, 2, 3, 4, 5, 6]), 1) is null && Icons.Png(Tga(), 64) is null);
        // JPEG: one 8x8 grey block hand-encoded as baseline, progressive (DC and AC, first scans and refinements) and with
        // a restart after each block; Windows' own decoder gives the same pixels.
        var jpegBaseline = Convert.FromBase64String("/9j/2wBDAAEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQH/wAALCAAIAAgBAREA/8QANgAAAAAMAAAAAAAAAAAAAAAAAAECAwQFBgcICQoLEAAAAAYAAAAAAAAAAAAAAAAAAQIDISL/2gAIAQEAAD8Aag8oH//Z");
        var jpegProgressive = Convert.FromBase64String("/9j/2wBDAAEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQH/wgALCAAIAAgBAREA/8QANgAAAAAMAAAAAAAAAAAAAAAAAAECAwQFBgcICQoLEAAAAAYAAAAAAAAAAAAAAAAAAQIDISL/2gAIAQEAAAABWn//2gAIAQEAAT8BLQH/2gAIAQEAAAAQf//aAAgBAQABPxAH/9k=");
        var jpegRestarts = Convert.FromBase64String("/9j/2wBDAAEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQH/wAALCAAIABABAREA/8QANgAAAAAMAAAAAAAAAAAAAAAAAAECAwQFBgcICQoLEAAAAAYAAAAAAAAAAAAAAAAAAQIDISL/3QAEAAH/2gAIAQEAAD8Aag8oH//Qag8oH//Z");
        byte[] jpegGrey = [133, 133, 133, 133, 133, 133, 133, 133, 133, 133, 133, 133, 133, 133, 133, 133, 134, 134, 133, 133, 133, 133, 132, 132, 134, 134, 134, 133, 133, 132, 132, 132,
            134, 134, 134, 133, 133, 132, 132, 132, 134, 134, 134, 133, 133, 132, 132, 132, 135, 134, 134, 133, 133, 132, 132, 131, 135, 135, 134, 133, 133, 132, 131, 131];
        static byte[] Reds((int Width, int Height, byte[] Rgba)? image) => image!.Value.Rgba.Where((_, i) => i % 4 == 0).ToArray();
        bool Near(byte[] a, byte[] b, int most) => a.Length == b.Length && a.Zip(b).All(p => Math.Abs(p.First - p.Second) <= most);
        Check("jpeg: baseline", Near(Reds(Jpeg.Decode(jpegBaseline, 64)), jpegGrey, 1));
        Check("jpeg: progressive, every kind of scan, the same pixels", Reds(Jpeg.Decode(jpegProgressive, 64)).SequenceEqual(Reds(Jpeg.Decode(jpegBaseline, 64))));
        var restarted = Reds(Jpeg.Decode(jpegRestarts, 64));
        Check("jpeg: a restart resets the DC prediction", restarted.Length == 128
            && Enumerable.Range(0, 8).All(y => restarted.AsSpan(y * 16, 8).SequenceEqual(restarted.AsSpan(y * 16 + 8, 8)) && restarted.AsSpan(y * 16, 8).SequenceEqual(Reds(Jpeg.Decode(jpegBaseline, 64)).AsSpan(y * 8, 8))));
        // A 16x16 colour gradient saved by Windows (YCbCr, colour at half resolution), against Windows' own decode.
        var jpegColour = Convert.FromBase64String("/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAIBAQIBAQICAgICAgICAwUDAwMDAwYEBAMFBwYHBwcGBwcICQsJCAgKCAcHCg0KCgsMDAwMBwkODw0MDgsMDAz/2wBDAQICAgMDAwYDAwYMCAcIDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAz/wAARCAAQABADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD4t+HH7Kn+r/0b0/hr3z4cfsqf6v8A0b/x2vrH4c/sqf6v/Rv/AB2ve/hx+yp/q/8ARv8Ax2v6W8evGH+J7/fqeP8ARh8ev4P7zt1P/9k=");
        var colour = Jpeg.Decode(jpegColour, 64)!.Value;
        byte[] Pixel(int x, int y) => colour.Rgba.AsSpan((y * 16 + x) * 4, 3).ToArray();
        Check("jpeg: YCbCr with colour at half resolution, as Windows decodes it", colour.Width == 16
            && Near(Pixel(0, 0), [1, 1, 245], 4) && Near(Pixel(15, 0), [230, 5, 137], 4) && Near(Pixel(0, 15), [10, 235, 253], 4)
            && Near(Pixel(15, 15), [239, 238, 145], 4) && Near(Pixel(8, 8), [128, 128, 188], 4));
        Check("jpeg: too big, or not a JPEG", Jpeg.Decode(jpegColour, 15) is null && Jpeg.Decode(Tga(), 64) is null && Icons.ToPng(jpegColour) is { } colourPng && Icons.Size(colourPng) == 16);
        // Damaged files: cut short at every length, or with bytes changed, they're read or left out, never more.
        var escaped = 0;
        var random = new Random(451);
        foreach (var damaged in Enumerable.Range(0, jpegColour.Length).Select(n => jpegColour[..n]).Concat(Enumerable.Range(0, 400).Select(_ =>
        {
            var copy = (byte[])jpegColour.Clone();
            for (var i = 0; i < 3; i++)
            {
                copy[random.Next(copy.Length)] = (byte)random.Next(256);
            }
            return copy;
        })).Concat([jpegProgressive[..60], jpegProgressive.Select((b, i) => i > 200 ? (byte)0xFF : b).ToArray()]))
        {
            try
            {
                Icons.ToPng(damaged);
            }
            catch (Exception)
            {
                escaped++;
            }
        }
        Check("jpeg: a damaged file never throws past the icon", escaped == 0);
        var halfClear = Icons.Shrink(2, 1, [255, 0, 0, 255, 0, 0, 0, 0], 1);
        Check("shrink: a transparent pixel's colour never darkens the edge", halfClear.Width == 1 && halfClear.Rgba.SequenceEqual(new byte[] { 255, 0, 0, 128 })
            && Icons.Shrink(4, 2, new byte[32], 2) is { Width: 2, Height: 1 } && Icons.Shrink(3, 3, new byte[36], 8).Width == 3);
        byte[] Solid(int w, int h) => Icons.EncodePng(w, h, Enumerable.Repeat(new byte[] { 9, 8, 7, 255 }, w * h).SelectMany(p => p).ToArray());
        Check("large: at least 128 px and nearly square, shrunk to 256", Icons.Size(Icons.Large(Solid(128, 128))!) == 128
            && Icons.Size(Icons.Large(Solid(400, 400))!) == 256 && Icons.Large(Solid(100, 100)) is null && Icons.Large(Solid(300, 200)) is null
            && Icons.Size(Icons.Large(Solid(320, 300))!) == 240 && Icons.Large([1, 2, 3]) is null);

        // Icons kept in icons/, fetched again only when their source changes.
        var dir = Path.Combine(Path.GetTempPath(), "generate-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "stale.png"), [1]);
            var downloads = 0;
            await Icons.UpdateAsync(result, inputs, dir, _ => { downloads++; return Task.FromResult<byte[]?>(zip); });
            Check("icons: written", downloads == 1 && File.Exists(Path.Combine(dir, "thing.png")) && !File.Exists(Path.Combine(dir, "stale.png"))
                && Str(byId["thing"]["icon"]) == Settings.IconBase + "thing.png" && Str(byId["thing"]["from"]!["icon"]) == "toc-icon");
            var again = Generator.Build(inputs, new DateOnly(2026, 11, 26));
            await Icons.UpdateAsync(again, inputs, dir, _ => throw new InvalidOperationException("downloaded again"));
            Check("icons: cached", again.Addons.First(a => Str(a["id"]) == "thing")["icon"] is not null
                && again.Addons.First(a => Str(a["id"]) == "thing")["iconSize"]!.GetValue<int>() == 2);

            // A repo logo before the IconTexture: too small, the next one; a failed download keeps the icon it had.
            var logoJobs = new Result();
            var big = new JsonObject { ["id"] = "big", ["from"] = new JsonObject() };
            var small = new JsonObject { ["id"] = "small", ["from"] = new JsonObject() };
            logoJobs.IconJobs.Add((big, [new("https://github.com/a/big/raw/v1/logo.png", null, "repo-logo", true), new("z", "Thing/icon", "toc-icon", false)]));
            logoJobs.IconJobs.Add((small, [new("https://github.com/a/small/raw/v1/logo.png", null, "repo-logo", true), new("z", "Thing/icon", "toc-icon", false)]));
            var served = new Dictionary<string, byte[]?> { ["https://github.com/a/big/raw/v1/logo.png"] = Solid(512, 512), ["https://github.com/a/small/raw/v1/logo.png"] = Solid(64, 64), ["z"] = zip };
            await Icons.UpdateAsync(logoJobs, inputs, dir, url => Task.FromResult(served[url]));
            Check("icons: the repo's logo, shrunk; a small one passed over for the IconTexture",
                Str(big["from"]!["icon"]) == "repo-logo" && big["iconSize"]!.GetValue<int>() == 256
                && Str(small["from"]!["icon"]) == "toc-icon" && small["iconSize"]!.GetValue<int>() == 2
                && Str(JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "icons.json")))!["kinds"]!["big"]) == "repo-logo");
            var bigAgain = new JsonObject { ["id"] = "big", ["from"] = new JsonObject() };
            var retry = new Result();
            retry.IconJobs.Add((bigAgain, [new("https://github.com/a/big/raw/v2/logo.png", null, "repo-logo", true), new("z", "Thing/icon", "toc-icon", false)]));
            await Icons.UpdateAsync(retry, inputs, dir, url => Task.FromResult(url == "z" ? zip : null));
            Check("icons: a logo that didn't download keeps the icon it had, and is tried again",
                Str(bigAgain["from"]!["icon"]) == "repo-logo" && bigAgain["iconSize"]!.GetValue<int>() == 256
                && Str(JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "icons.json")))!["icons"]!["big"])!.StartsWith('?'));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        DeclaredChecks();

        Console.WriteLine(failures == 0 ? "generate.cs self-test passed." : $"{failures} check(s) failed.");
        return failures == 0 ? 0 : 1;
    }
}

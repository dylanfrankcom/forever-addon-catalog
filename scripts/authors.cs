#:property PublishAot=false
// SPDX-License-Identifier: GPL-3.0-or-later

// Prints the catalog's authors that look alike, for the maintainer to audit and join by hand. Read-only: it writes
// nothing, and joins nothing. Authors are grouped when their names are the same or nearly the same (ignoring case,
// spaces and punctuation; one letter apart, two for long names), across the three kinds the catalog has: written by
// hand (overrides/_authors.json), made from a GitHub account, and name-only (an add-on listed from players' reports,
// named by its .toc's Author). For each group it lists each author's add-ons and, for each pair, the proof that joins
// them or that none exists. A name alone is never proof: anyone can type any Author into a .toc. Proof is
//   - a record written by hand that names the other author's GitHub account among its profiles, or
//   - a GitHub account's own .toc (in its repos discovery read) declaring a CurseForge or Wago project one of the other
//     author's add-ons is listed from.
// The maintainer joins two authors by setting "author" in an add-on's override.
//
//   ... dotnet run scripts/authors.cs                       # catalog.json, overrides/_authors.json
//   ... dotnet run scripts/authors.cs -- --candidates data/candidates.json   # also the .toc files discovery read
//   ... dotnet run scripts/authors.cs -- --self-test        # offline tests
// Options: --catalog f (catalog.json), --authors f (overrides/_authors.json), --candidates f (none).
// Exit code 0 on success, 1 when a file can't be read, 2 for bad arguments.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

if (args is ["--self-test"])
{
    return Tests.Run();
}

string catalogArg = "catalog.json", authorsArg = "overrides/_authors.json";
string? candidatesArg = null;
for (var i = 0; i < args.Length; i++)
{
    var value = i + 1 < args.Length ? args[i + 1] : null;
    switch (args[i])
    {
        case "--catalog" when value is not null: catalogArg = value; i++; break;
        case "--authors" when value is not null: authorsArg = value; i++; break;
        case "--candidates" when value is not null: candidatesArg = value; i++; break;
        default:
            Console.Error.WriteLine("Usage: dotnet run scripts/authors.cs [--catalog <file>] [--authors <file>] [--candidates <file>] | --self-test");
            return 2;
    }
}

try
{
    var catalog = JsonNode.Parse(File.ReadAllText(catalogArg))!.AsObject();
    var curated = File.Exists(authorsArg) ? JsonNode.Parse(File.ReadAllText(authorsArg))?["authors"] as JsonObject : null;
    var candidates = candidatesArg is null ? null : JsonNode.Parse(File.ReadAllText(candidatesArg))?["candidates"] as JsonArray;
    Console.Write(Audit.Report(Audit.Groups(catalog, curated, candidates)));
    return 0;
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
{
    Console.Error.WriteLine($"Can't read the inputs: {e.Message}");
    return 1;
}

static class Audit
{
    public sealed record Author(string Id, string Name, string Kind, List<string> Addons, List<string> Logins, HashSet<string> Projects);

    public sealed record Pair(string A, string B, string? Proof);

    public sealed record Group(List<Author> Authors, List<Pair> Pairs);

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    /// <summary>A name as compared: letters and digits only, lower case.</summary>
    public static string Bare(string name) => new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Same, or nearly: one edit apart for names of 5 or more, two for 10 or more. Short names only when equal.</summary>
    public static bool Alike(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0)
        {
            return false;
        }
        if (a == b)
        {
            return true;
        }
        var shorter = Math.Min(a.Length, b.Length);
        var allowed = shorter >= 10 ? 2 : shorter >= 5 ? 1 : 0;
        return allowed > 0 && Math.Abs(a.Length - b.Length) <= allowed && Distance(a, b, allowed) <= allowed;
    }

    static int Distance(string a, string b, int cap)
    {
        var prev = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var row = new int[b.Length + 1];
            row[0] = i;
            var best = row[0];
            for (var j = 1; j <= b.Length; j++)
            {
                row[j] = Math.Min(Math.Min(row[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                best = Math.Min(best, row[j]);
            }
            if (best > cap)
            {
                return best;
            }
            prev = row;
        }
        return prev[b.Length];
    }

    static string? Login(string profile) =>
        Regex.Match(profile, @"^https://github\.com/([A-Za-z0-9-]+)/?$") is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;

    /// <summary>The CurseForge and Wago projects an add-on is listed from, as "curseforge:<id>" and "wago:<id>".</summary>
    static IEnumerable<string> ProjectsOf(JsonObject addon)
    {
        foreach (var s in addon["sources"]?.AsArray().OfType<JsonObject>() ?? [])
        {
            if (Str(s["type"]) == "curseforge" && s["projectId"] is JsonValue p && p.TryGetValue<long>(out var cf))
            {
                yield return $"curseforge:{cf}";
            }
            else if (Str(s["type"]) == "wago" && Str(s["id"]) is { } wago)
            {
                yield return $"wago:{wago}";
            }
        }
    }

    /// <summary>What each GitHub account's own .toc files declare (discovery's rows), by lower-case login.</summary>
    static Dictionary<string, HashSet<string>> Declared(JsonArray? candidates)
    {
        var declared = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var row in candidates?.OfType<JsonObject>() ?? [])
        {
            if (Str(row["repo"])?.Split('/')[0].ToLowerInvariant() is not { } login)
            {
                continue;
            }
            var set = declared.TryGetValue(login, out var s) ? s : declared[login] = [];
            if (Str(row["toc"]?["curseforge"])?.Trim() is { } cf && long.TryParse(cf, out var id))
            {
                set.Add($"curseforge:{id}");
            }
            if (Str(row["toc"]?["wago"])?.Trim() is { } wago)
            {
                set.Add($"wago:{wago}");
            }
        }
        return declared;
    }

    public static List<Group> Groups(JsonObject catalog, JsonObject? curated, JsonArray? candidates)
    {
        var addons = catalog["addons"]?.AsArray().OfType<JsonObject>().ToList() ?? [];
        var authors = new List<Author>();
        foreach (var (id, node) in catalog["authors"] as JsonObject ?? [])
        {
            if (node is not JsonObject record || Str(record["name"]) is not { } name)
            {
                continue;
            }
            var logins = (record["profiles"]?.AsArray() ?? []).Select(p => Str(p) is { } u ? Login(u) : null).OfType<string>().Distinct().ToList();
            var kind = curated?[id] is not null ? "written by hand" : logins.Count > 0 ? "GitHub account" : "name-only";
            var mine = addons.Where(a => Str(a["author"]) == id).ToList();
            authors.Add(new(id, name, kind, mine.Select(a => Str(a["id"])!).Order(StringComparer.Ordinal).ToList(), logins,
                mine.SelectMany(ProjectsOf).ToHashSet(StringComparer.Ordinal)));
        }
        var declared = Declared(candidates);
        // Joined into groups by look-alike names (union-find), then each pair's proof.
        var parent = Enumerable.Range(0, authors.Count).ToArray();
        int Root(int i) => parent[i] == i ? i : parent[i] = Root(parent[i]);
        var bare = authors.Select(a => Bare(a.Name)).ToList();
        for (var i = 0; i < authors.Count; i++)
        {
            for (var j = i + 1; j < authors.Count; j++)
            {
                if (Alike(bare[i], bare[j]))
                {
                    parent[Root(i)] = Root(j);
                }
            }
        }
        var groups = new List<Group>();
        foreach (var members in Enumerable.Range(0, authors.Count).GroupBy(Root).Where(g => g.Count() > 1))
        {
            var list = members.Select(i => authors[i]).OrderBy(a => a.Id, StringComparer.Ordinal).ToList();
            var pairs = new List<Pair>();
            for (var i = 0; i < list.Count; i++)
            {
                for (var j = i + 1; j < list.Count; j++)
                {
                    pairs.Add(new(list[i].Id, list[j].Id, Proof(list[i], list[j], curated, declared) ?? Proof(list[j], list[i], curated, declared)));
                }
            }
            groups.Add(new(list, pairs));
        }
        return groups.OrderBy(g => Bare(g.Authors[0].Name), StringComparer.Ordinal).ThenBy(g => g.Authors[0].Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>What ties <paramref name="a"/> to <paramref name="b"/>'s GitHub account, or null for nothing.</summary>
    static string? Proof(Author a, Author b, JsonObject? curated, Dictionary<string, HashSet<string>> declared)
    {
        foreach (var login in b.Logins)
        {
            if (curated?[a.Id]?["profiles"]?.AsArray().Any(p => Str(p) is { } u && Login(u) == login) == true)
            {
                return $"{a.Id}'s record written by hand names {b.Id}'s GitHub account ({login})";
            }
            if (declared.TryGetValue(login, out var projects) && a.Projects.FirstOrDefault(projects.Contains) is { } project)
            {
                return $"{b.Id}'s own .toc ({login}) declares {project.Replace(":", " ", StringComparison.Ordinal)}, which {a.Id}'s add-on is listed from";
            }
        }
        return null;
    }

    public static string Report(List<Group> groups)
    {
        var text = new StringBuilder();
        if (groups.Count == 0)
        {
            text.AppendLine("No authors look alike.");
            return text.ToString();
        }
        text.AppendLine($"{groups.Count} group(s) of authors that look alike. A name alone proves nothing; join only what the proof supports, with \"author\" in the add-on's override.");
        foreach (var g in groups)
        {
            text.AppendLine();
            text.AppendLine($"\"{g.Authors[0].Name}\"");
            foreach (var a in g.Authors)
            {
                var account = a.Logins.Count > 0 ? $", github.com/{string.Join(", github.com/", a.Logins)}" : "";
                text.AppendLine($"  {a.Id} \"{a.Name}\" ({a.Kind}{account}): {(a.Addons.Count > 0 ? string.Join(", ", a.Addons) : "no add-ons")}");
            }
            foreach (var p in g.Pairs)
            {
                text.AppendLine(p.Proof is { } proof ? $"  proof {p.A} = {p.B}: {proof}" : $"  missing {p.A} / {p.B}: no proof, the names only");
            }
        }
        return text.ToString();
    }
}

static class Tests
{
    public static int Run()
    {
        var failed = 0;
        void Check(string name, bool ok)
        {
            if (!ok)
            {
                failed++;
                Console.WriteLine($"FAIL {name}");
            }
        }
        JsonObject Obj(string json) => JsonNode.Parse(json)!.AsObject();

        Check("alike: case, spaces and punctuation are ignored", Audit.Alike(Audit.Bare("Some One!"), Audit.Bare("someone")));
        Check("alike: one letter apart from 5 letters, two from 10; short names only when equal",
            Audit.Alike("plusmouse", "pIusmouse") && !Audit.Alike("plusmouse", "plusmice") && Audit.Alike("averylongname", "averylonggname".Replace("gg", "xg"))
            && Audit.Alike("abcdefghij", "abcdefghxy") && !Audit.Alike("abcd", "abce") && Audit.Alike("abcd", "abcd") && !Audit.Alike("", ""));

        var catalog = Obj("""
            {"authors":{
               "some-name":{"name":"Some Name"},
               "somename":{"name":"SomeName","profiles":["https://github.com/SomeName"]},
               "some-name-2":{"name":"Some  Name"},
               "curated":{"name":"Curated Person","profiles":["https://github.com/cp-gh"]},
               "cp-gh":{"name":"Curated Persen","profiles":["https://github.com/cp-gh"]},
               "alone":{"name":"Nobody Else"}},
             "addons":[
               {"id":"cfonly","author":"some-name","sources":[{"type":"curseforge","projectId":77}]},
               {"id":"thing","author":"somename","sources":[{"type":"github","repo":"SomeName/Thing"}]},
               {"id":"other","author":"some-name-2","sources":[{"type":"wago","id":"W1"}]},
               {"id":"c1","author":"curated","sources":[]},
               {"id":"c2","author":"cp-gh","sources":[]},
               {"id":"a1","author":"alone","sources":[]}]}
            """);
        var curated = Obj("""{"curated":{"name":"Curated Person","profiles":["https://github.com/cp-gh"]}}""");
        var candidates = JsonNode.Parse("""[{"repo":"SomeName/Thing","toc":{"curseforge":"77","wago":null}},{"repo":"Else/X","toc":{"wago":"W1"}}]""")!.AsArray();
        var groups = Audit.Groups(catalog, curated, candidates);
        var some = groups.FirstOrDefault(g => g.Authors.Any(a => a.Id == "some-name"));
        var cp = groups.FirstOrDefault(g => g.Authors.Any(a => a.Id == "curated"));
        Check("groups: look-alike names across kinds, each author once, one without a look-alike left out",
            groups.Count == 2 && some is not null && some.Authors.Select(a => a.Id).SequenceEqual(["some-name", "some-name-2", "somename"])
            && !groups.Any(g => g.Authors.Any(a => a.Id == "alone")));
        Check("groups: the kinds and add-ons",
            some!.Authors.Single(a => a.Id == "some-name") is { Kind: "name-only", Addons: ["cfonly"] }
            && some.Authors.Single(a => a.Id == "somename") is { Kind: "GitHub account", Logins: ["somename"] }
            && cp!.Authors.Single(a => a.Id == "curated").Kind == "written by hand");
        Check("proof: the account's own .toc declares the name-only author's project",
            some.Pairs.Single(p => p.A == "some-name" && p.B == "somename").Proof is { } declaredProof && declaredProof.Contains("declares curseforge 77", StringComparison.Ordinal));
        Check("proof: none between two name-only authors, nor from a project another account declares",
            some.Pairs.Single(p => p.A == "some-name" && p.B == "some-name-2").Proof is null && some.Pairs.Single(p => p.A == "some-name-2" && p.B == "somename").Proof is null);
        Check("proof: a record written by hand naming the account",
            cp!.Pairs.Single().Proof is { } recordProof && recordProof.Contains("names cp-gh's GitHub account", StringComparison.Ordinal));
        Check("proof: without discovery's rows, no .toc proof", Audit.Groups(catalog, curated, null).First(g => g.Authors.Any(a => a.Id == "some-name"))
            .Pairs.All(p => p.Proof is null));
        var report = Audit.Report(groups);
        Check("report: the groups, the add-ons, proof and missing proof", report.StartsWith("2 group(s)", StringComparison.Ordinal)
            && report.Contains("  some-name \"Some Name\" (name-only): cfonly", StringComparison.Ordinal)
            && report.Contains("(GitHub account, github.com/somename): thing", StringComparison.Ordinal)
            && report.Contains("  proof some-name = somename:", StringComparison.Ordinal) && report.Contains("  missing some-name / some-name-2: no proof", StringComparison.Ordinal));
        Check("report: nothing alike", Audit.Report([]) == "No authors look alike." + Environment.NewLine);

        Console.WriteLine(failed == 0 ? "authors.cs self-test passed." : $"authors.cs self-test: {failed} failed.");
        return failed == 0 ? 0 : 1;
    }
}

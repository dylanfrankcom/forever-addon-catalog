#:property PublishAot=false
// SPDX-License-Identifier: GPL-3.0-or-later

// End-to-end test of version reports on made-up data, with no network and no secrets. It runs the real scripts in the
// order the workflows do, in a throwaway folder:
//   1. generate.cs builds a catalog from a made-up hand-listed add-on (an override with a CurseForge source and the
//      Forever edition) and nothing else;
//   2. reports.cs collect reads a recorded relay answer (--answer) with one report for it, and keeps it in the store; one
//      extra network sent another .toc with it (naming a repo, another language), which adds nothing;
//   3. reports.cs propose proposes the version in confirmed.json, the .toc details' additions to the override, and the
//      pull request's text, each with the rules' verdict;
//   4. reports.cs decide, with a recorded review answer and automatic merging on, merges both; propose --only writes
//      just that, and guard lets it through (and refuses a path it mustn't change);
//   5. generate.cs again copies the confirmed version onto the add-on's source.
// A suggestion in the same answer becomes a proposed entry (and its author's record) in step 3, which passes validation,
// and step 5 lists it, as the maintainer's merge would.
// The pieces have their own self-tests; this catches what sits between them, like an override's editions that never
// reach catalog.json, so nothing is ever proposed.
//
//   ... dotnet run scripts/reports-e2e.cs        # from the repository root
// Exit code 0 when it passed, 1 when a step or a check failed.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

// The store is encrypted (reports.cs StoreFile); the test brings a throwaway key.
var storeKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

var root = Directory.GetCurrentDirectory();
if (!File.Exists(Path.Combine(root, "scripts", "generate.cs")) || !File.Exists(Path.Combine(root, "catalog.json")))
{
    Console.Error.WriteLine("Run it from the repository root.");
    return 1;
}
var work = Directory.CreateTempSubdirectory("reports-e2e-").FullName;
var failures = 0;
try
{
    // The made-up inputs. The previous catalog keeps the real editions and nothing else.
    var real = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "catalog.json")))!.AsObject();
    var previous = new JsonObject
    {
        ["$schema"] = real["$schema"]?.DeepClone(), ["schemaVersion"] = real["schemaVersion"]?.DeepClone(), ["version"] = "1.0.0",
        ["editions"] = real["editions"]!.DeepClone(), ["authors"] = new JsonObject(), ["addons"] = new JsonArray(),
    };
    var forever = real["editions"]!["forever"]!["interface"]!.GetValue<string>();
    var retail = real["editions"]!["retail"]!["interface"]!.GetValue<string>();
    Write("catalog.json", previous);
    Write("candidates.json", new JsonObject { ["candidates"] = new JsonArray() });
    Write("checks.json", new JsonObject { ["repos"] = new JsonArray() });
    Write("confirmed.json", new JsonObject { ["addons"] = new JsonObject() });
    Directory.CreateDirectory(Path.Combine(work, "overrides"));
    Write("overrides/_authors.json", JsonNode.Parse("""{"authors":{"madeup-author":{"name":"Made-up Author"}}}""")!);
    Write("overrides/madeup-addon.json", JsonNode.Parse("""
        {"name":"Made-up Add-on","summary":"An add-on that exists only in this test.","author":"madeup-author","added":"2026-11-01",
         "sources":[{"type":"curseforge","projectId":999999901}],"folders":["MadeUpAddon"],"editions":{"forever":{"interface":"FOREVER"}}}
        """.Replace("FOREVER", forever))!);
    var sha = new string('c', 64);
    Write("answer.json", JsonNode.Parse($$$"""
        {"asOf":"2026-11-28T10:00:00.000Z","reports":[
          {"id":1,"addon":"madeup-addon","source":"curseforge","edition":"forever","version":"1.2.3","sha256":"{{{sha}}}","count":11,"networks":10,"providers":3,
           "firstSeen":"2026-11-27T08:00:00Z","lastSeen":"2026-11-28T09:00:00Z","tocs":[
            {"toc":{"author":"Made-up Author, Second Person","interface":["{{{retail}}}","{{{forever}}}"],"localizations":["enUS","deDE"],"optionalDeps":["NotInCatalog"]},
             "count":10,"networks":9,"providers":2,"firstSeen":"2026-11-27T08:00:00Z","lastSeen":"2026-11-28T09:00:00Z"},
            {"toc":{"author":"Made-up Author","interface":["{{{forever}}}"],"localizations":["enUS","frFR"],"github":"someone/madeup-addon"},
             "count":1,"networks":1,"providers":1,"firstSeen":"2026-11-28T08:00:00Z","lastSeen":"2026-11-28T08:00:00Z"}]}],
         "suggestions":[
          {"id":2,"source":"curseforge","project":"999999902","edition":"forever","name":"Made-up New","folders":["MadeUpNew"],"count":1,"networks":1,"providers":1,
           "firstSeen":"2026-11-27T08:00:00Z","lastSeen":"2026-11-28T09:00:00Z","details":[
            {"name":"Made-up New","folders":["MadeUpNew"],"count":1,"networks":1,"providers":1,"firstSeen":"2026-11-27T08:00:00Z","lastSeen":"2026-11-28T09:00:00Z",
             "toc":{"title":"Made-up New","author":"New Author","notes":"A suggested add-on that exists only in this test.","interface":["{{{forever}}}"],"curseforge":"999999902","wago":"madeupnew"}}]},
          {"id":3,"source":"wago","project":"Xk72mPqa","claimed":true,"target":"claimedaddon","edition":"forever","name":"Claimed Addon","folders":["ClaimedAddon"],"count":9,"networks":9,"providers":5,
           "firstSeen":"2026-11-20T08:00:00Z","lastSeen":"2026-11-28T09:00:00Z","details":[
            {"name":"Claimed Addon","folders":["ClaimedAddon"],"count":9,"networks":9,"providers":5,"firstSeen":"2026-11-20T08:00:00Z","lastSeen":"2026-11-28T09:00:00Z",
             "fromDownload":true,"fileName":"ClaimedAddon-1.4.zip","size":53248,"sha256":"{{{new string('d', 64)}}}",
             "toc":{"title":"Claimed Addon","author":"Claim Author","notes":"An add-on players say is on Wago, only in this test.","interface":["{{{forever}}}"],"version":"1.4"}}]},
          {"id":4,"source":"curseforge","project":"","claimed":true,"target":"cfclaimed","edition":"forever","name":"CF Claimed","folders":["CfClaimed"],"count":8,"networks":8,"providers":5,
           "firstSeen":"2026-11-20T08:00:00Z","lastSeen":"2026-11-28T09:00:00Z","details":[
            {"name":"CF Claimed","folders":["CfClaimed"],"count":8,"networks":8,"providers":5,"firstSeen":"2026-11-20T08:00:00Z","lastSeen":"2026-11-28T09:00:00Z",
             "fromDownload":true,"fileId":9901234,"fileName":"CfClaimed-2.0.zip","size":40000,
             "toc":{"title":"CF Claimed","author":"Claim Author","notes":"An add-on players say is on CurseForge, only in this test.","interface":["{{{forever}}}"],"version":"2.0"}}]}]}
        """)!);

    string[] generate = ["--catalog", P("catalog.json"), "--candidates", P("candidates.json"), "--checks", P("checks.json"), "--overrides", P("overrides"), "--listed", P("listed"),
        "--optout", P("optout.json"), "--no-icons", "--icons", P("icons"), "--versions", P("versions.json"), "--confirmed", P("confirmed.json"), "--tags", P("tags.json"), "--checksums", P("checksums.json")];

    // 1. The catalog lists the hand-listed add-on for Forever.
    Run("generate.cs", generate);
    var entry = Entry();
    Expect("generate: the hand-listed add-on is listed for Forever", entry?["editions"]?["forever"] is not null);

    // 2. One report collected from the recorded answer.
    Run("reports.cs", ["collect", "--catalog", P("catalog.json"), "--store", P("relay.json"), "--collected", P("collected.json"), "--answer", P("answer.json")]);
    var sealedStore = File.ReadAllText(P("relay.json"));
    Expect("collect: the store is kept encrypted, with no count readable", sealedStore.Contains("\"aes-256-gcm\"", StringComparison.Ordinal)
        && !sealedStore.Contains("networks", StringComparison.Ordinal) && !sealedStore.Contains("Made-up", StringComparison.Ordinal));
    var store = JsonNode.Parse(Open(sealedStore));
    var files = (store?["dossiers"]?.AsObject() ?? []).SelectMany(d => d.Value?["files"]?.AsObject() ?? []).ToList();
    Expect("collect: the report is kept on its add-on's dossier with its networks and providers, and each .toc with its own", files.Count == 1
        && files[0].Value?["networks"]?.GetValue<long>() == 10 && files[0].Value?["providers"]?.GetValue<long>() == 3
        && files[0].Value?["variants"]?.AsArray().Count == 2
        && store!["dossiers"]!.AsObject().Any(d => d.Value?["listed"]?.GetValue<string>() == "madeup-addon"));
    Expect("collect: its ID is marked collected", JsonNode.Parse(File.ReadAllText(P("collected.json")))?["reports"]?.AsArray().Count == 1);

    // 3. Proposed.
    File.Copy(P("confirmed.json"), P("confirmed.before.json"));
    File.Copy(P("overrides/madeup-addon.json"), P("madeup-addon.before.json"));
    // The real thresholds aren't in the repository; the test brings its own.
    File.WriteAllText(P("rules.json"), """{"newVersion":{"players":3,"providers":2,"days":1},"tocDetails":{"players":3,"providers":2,"days":1},"newAddon":{"players":5,"providers":3,"days":3},"checksumShare":0.9,"dailyCap":20,"burst":{"reports":20,"players":2},"linkAge":{"days":30}}""");
    string[] propose = ["propose", "--catalog", P("catalog.json"), "--confirmed", P("confirmed.json"), "--store", P("relay.json"),
        "--overrides", P("overrides"), "--listed", P("listed"), "--rules", P("rules.json"), "--body", P("body.md"), "--facts", P("facts.json")];
    var output = Run("reports.cs", propose);
    var confirmed = JsonNode.Parse(File.ReadAllText(P("confirmed.json")));
    var proposed = confirmed?["addons"]?["madeup-addon"]?["curseforge"]?["forever"];
    Expect("propose: the reported version and hash go into confirmed.json", proposed?["version"]?.GetValue<string>() == "1.2.3"
        && proposed["sha256"]?.GetValue<string>() == sha && proposed["reports"] is null);
    Expect("propose: nothing reported as not proposed", !output.Contains("not proposed", StringComparison.Ordinal));
    var body = File.ReadAllText(P("body.md"));
    Expect("propose: the pull request's text names it with its progress, never the counts", body.Contains("Made-up Add-on", StringComparison.Ordinal)
        && body.Contains("`1.2.3`", StringComparison.Ordinal) && body.Contains("| 100% |", StringComparison.Ordinal) && !body.Contains("11 reports", StringComparison.Ordinal));
    var facts = JsonNode.Parse(File.ReadAllText(P("facts.json")));
    Expect("propose: the rules merge the version and send the .toc details to review", facts?["proposals"]?[0]?["verdict"]?.GetValue<string>() == "merge"
        && facts["updates"]?.AsArray().All(u => u?["verdict"]?.GetValue<string>() == "review" && u["players"]?.GetValue<long>() == 9) == true);

    var updated = JsonNode.Parse(File.ReadAllText(P("listed/madeup-addon.json")));
    Expect("propose: the .toc details add retail and the languages in the bot's file, beside the override, which is left as it was",
        updated?["editions"]?["retail"]?["interface"]?.GetValue<string>() == retail && updated["editions"]?["forever"] is null
        && updated["languages"]?.AsArray().Count == 2 && updated["summary"] is null && updated["name"] is null
        && File.ReadAllText(P("overrides/madeup-addon.json")) == File.ReadAllText(P("madeup-addon.before.json")));
    Expect("propose: the .toc one extra network sent adds nothing", !updated!.ToJsonString().Contains("frFR", StringComparison.Ordinal)
        && !updated.ToJsonString().Contains("someone/", StringComparison.Ordinal) && !body.Contains("someone/madeup-addon", StringComparison.Ordinal));
    Expect("propose: what an entry can't hold is named in the text", body.Contains("Second Person", StringComparison.Ordinal)
        && body.Contains("NotInCatalog", StringComparison.Ordinal));

    Expect("propose: a suggested add-on isn't in the shared pull request: it's an exception of its own", !File.Exists(P("listed/madeupnew.json"))
        && !body.Contains("New add-ons players suggested", StringComparison.Ordinal));

    // 3b. Exceptions: one pull request per add-on for the maintainer, the furthest along first.
    string[] exceptions = ["exceptions", "--catalog", P("catalog.json"), "--confirmed", P("confirmed.json"), "--store", P("relay.json"), "--overrides", P("overrides"),
        "--listed", P("listed"), "--rules", P("rules.json"), "--rejected", P("rejected.json")];
    var exceptionsOut = Run("reports.cs", [.. exceptions, "--out", P("exceptions")]);
    string? Pr(string root, string id) => Directory.Exists(root)
        ? Directory.GetDirectories(root).FirstOrDefault(d => File.ReadAllText(Path.Combine(d, "branch")) == $"reports/dossier/{id}") : null;
    var newPr = Pr(P("exceptions"), "madeupnew");
    var suggested = newPr is null ? null : JsonNode.Parse(File.ReadAllText(Path.Combine(newPr, "files/listed/madeupnew.json")));
    Expect("exceptions: a suggested add-on gets its own pull request, writing its bot file, provisional, with its page as a place",
        Directory.GetDirectories(P("exceptions")).Length == 3 && suggested?["standing"]?.GetValue<string>() == "provisional" && suggested["places"]?.AsArray().Count == 1
        && !File.Exists(Path.Combine(newPr!, "files/overrides/madeupnew.json")));
    Expect("exceptions: the entry has its summary; the site its .toc only claims is noted, not added", suggested?["summary"]?.GetValue<string>() == "A suggested add-on that exists only in this test."
        && suggested["author"]?.GetValue<string>() == "new-author" && suggested["sources"]?.AsArray().Count == 1 && exceptionsOut.Contains("claims to also be on wago madeupnew", StringComparison.Ordinal)
        && suggested["editions"]?["forever"] is not null && File.ReadAllText(Path.Combine(newPr!, "body.md")).Contains("<!-- exception: entry:madeupnew -->", StringComparison.Ordinal));
    var evidence = File.ReadAllText(Path.Combine(newPr!, "evidence.md"));
    Expect("exceptions: the evidence is a comment of its own, as progress, never counts", evidence.StartsWith("<!-- exception-evidence -->", StringComparison.Ordinal)
        && evidence.Contains("How far along", StringComparison.Ordinal) && !evidence.Contains("%", StringComparison.Ordinal) && !evidence.Contains("players)", StringComparison.Ordinal));
    Expect("exceptions: a new author is name-only: the bot's file carries the name, and nothing writes _authors.json",
        suggested["authorName"]?.GetValue<string>() == "New Author" && !File.Exists(Path.Combine(newPr!, "files/overrides/_authors.json")));
    // The validator reads the schemas above the file it checks.
    Directory.CreateDirectory(P("schema"));
    foreach (var schema in Directory.GetFiles(Path.Combine(root, "schema"), "*.json"))
    {
        File.Copy(schema, Path.Combine(P("schema"), Path.GetFileName(schema)), true);
    }
    Expect("exceptions and propose: the files pass validation", Code("validate.cs", [Path.Combine(newPr!, "files/listed/madeupnew.json")]) == 0
        && Code("validate.cs", [P("listed/madeup-addon.json")]) == 0);
    // Merged by the maintainer: its files land.
    File.Copy(Path.Combine(newPr!, "files/listed/madeupnew.json"), P("listed/madeupnew.json"), true);

    // 4. Decided: with Claude's recorded answer and automatic merging on, both merge; only they are written, and the
    // guard lets them through.
    Write("answers.json", new JsonObject { ["madeup-addon/toc"] = new JsonObject { ["answer"] = "merge", ["reason"] = "The .toc details fit the add-on." } });
    Run("reports.cs", ["decide", "--facts", P("facts.json"), "--answers", P("answers.json"), "--rules", P("rules.json"),
        "--decision", P("decision.json"), "--body", P("decision.md"), "--auto", "on", "--merged-today", "0"]);
    var decision = JsonNode.Parse(File.ReadAllText(P("decision.json")));
    Expect("decide: the version and the reviewed .toc details merge automatically", decision?["merge"]?.AsArray().Select(k => k!.GetValue<string>())
        .Order(StringComparer.Ordinal).SequenceEqual(["madeup-addon/curseforge/forever", "madeup-addon/toc"]) == true);
    File.Copy(P("confirmed.before.json"), P("confirmed.json"), true);
    File.Delete(P("listed/madeup-addon.json"));
    Run("reports.cs", [.. propose, "--only", P("decision.json")]);
    Expect("propose --only: writes what the decision merged", JsonNode.Parse(File.ReadAllText(P("confirmed.json")))?["addons"]?["madeup-addon"]?["curseforge"]?["forever"]?["version"]?.GetValue<string>() == "1.2.3"
        && JsonNode.Parse(File.ReadAllText(P("listed/madeup-addon.json")))?["languages"]?.AsArray().Count == 2);
    // On main the add-on has the maintainer's override and no bot's file yet: the pull request adds listed/madeup-addon.json.
    Directory.CreateDirectory(P("base"));
    File.Copy(P("confirmed.before.json"), P("base/confirmed.json"));
    File.WriteAllLines(P("changed.txt"), ["confirmed.json", "listed/madeup-addon.json"]);
    var guardRoot = Directory.CreateDirectory(P("head")).FullName;
    Directory.CreateDirectory(Path.Combine(guardRoot, "overrides"));
    Directory.CreateDirectory(Path.Combine(guardRoot, "listed"));
    File.Copy(P("confirmed.json"), Path.Combine(guardRoot, "confirmed.json"));
    File.Copy(P("overrides/madeup-addon.json"), Path.Combine(guardRoot, "overrides/madeup-addon.json"));
    File.Copy(P("listed/madeup-addon.json"), Path.Combine(guardRoot, "listed/madeup-addon.json"));
    Expect("guard: the automatic change passes", Code("reports.cs", ["guard", "--changed", P("changed.txt"), "--base", P("base"), "--head", guardRoot, "--decision", P("decision.json")]) == 0);
    File.WriteAllLines(P("changed.txt"), ["confirmed.json", "overrides/madeup-addon.json"]);
    Expect("guard: the maintainer's override is refused", Code("reports.cs", ["guard", "--changed", P("changed.txt"), "--base", P("base"), "--head", guardRoot, "--decision", P("decision.json")]) == 1);
    File.WriteAllLines(P("changed.txt"), ["confirmed.json", "scripts/reports.cs"]);
    Expect("guard: a path outside the data is refused", Code("reports.cs", ["guard", "--changed", P("changed.txt"), "--base", P("base"), "--head", guardRoot, "--decision", P("decision.json")]) == 1);

    // 5. The next build copies it onto the source, and lists the new edition.
    Run("generate.cs", generate);
    var source = Entry()?["sources"]?.AsArray().OfType<JsonObject>().FirstOrDefault(s => s["type"]?.GetValue<string>() == "curseforge");
    Expect("generate: the confirmed version is on the add-on's source", source?["confirmed"]?["forever"]?["version"]?.GetValue<string>() == "1.2.3");
    Expect("generate: the added edition is listed", Entry()?["editions"]?["retail"] is not null);
    Expect("generate: the confirmed version's checksum is in the history", JsonNode.Parse(File.ReadAllText(P("checksums.json")))?["addons"]?["madeup-addon"]?[0]?["sha256"]?.GetValue<string>() == sha
        && Code("validate.cs", [P("checksums.json")]) == 0);
    var listedNew = JsonNode.Parse(File.ReadAllText(P("catalog.json")));
    Expect("generate: the proposed entry, once merged, is listed with its author", listedNew?["addons"]?.AsArray().Any(a => a?["id"]?.GetValue<string>() == "madeupnew") == true
        && listedNew["authors"]?["new-author"]?["name"]?.GetValue<string>() == "New Author");

    // 6. Claims: players naming where an add-on is published become exceptions for the maintainer, never entries by
    // themselves.
    Expect("propose: a claim never becomes an entry by itself", !File.Exists(P("listed/claimedaddon.json")) && !File.Exists(P("listed/cfclaimed.json")));
    var wagoPr = Pr(P("exceptions"), "claimedaddon")!;
    var cfPr = Pr(P("exceptions"), "cfclaimed")!;
    var wagoEntry = JsonNode.Parse(File.ReadAllText(Path.Combine(wagoPr, "files/listed/claimedaddon.json")));
    Expect("exceptions: the Wago page players named is on the new entry, marked as theirs", wagoEntry?["sources"]?[0]?["id"]?.GetValue<string>() == "Xk72mPqa"
        && wagoEntry["sources"]![0]!["namedBy"]?.GetValue<string>() == "players"
        && File.ReadAllText(Path.Combine(wagoPr, "body.md")).Contains("<!-- exception: claim:wago/claimedaddon/Xk72mPqa -->", StringComparison.Ordinal));
    Expect("exceptions: the claims' files pass validation", Code("validate.cs", [Path.Combine(wagoPr, "files/listed/claimedaddon.json")]) == 0
        && !File.Exists(Path.Combine(wagoPr, "files/overrides/_authors.json")) && Code("validate.cs", [Path.Combine(cfPr, "files/listed/cfclaimed.json")]) == 0);
    File.WriteAllText(P("closed.txt"), File.ReadAllText(Path.Combine(cfPr, "key")) + "\n");
    File.WriteAllText(P("open.txt"), "claimedaddon\n");
    Run("reports.cs", [.. exceptions, "--out", P("exceptions-later"), "--closed", P("closed.txt"), "--open", P("open.txt")]);
    var stillOpen = Pr(P("exceptions-later"), "claimedaddon");
    Expect("exceptions: one the maintainer closed isn't proposed again; an open one gets its evidence, and its files and text as a new one would be, for the workflow to refresh while it's untouched",
        Pr(P("exceptions-later"), "cfclaimed") is null && stillOpen is not null && File.Exists(Path.Combine(stillOpen, "open"))
        && File.Exists(Path.Combine(stillOpen, "comment.json"))
        && File.ReadAllText(Path.Combine(stillOpen, "files/listed/claimedaddon.json")) == File.ReadAllText(Path.Combine(wagoPr, "files/listed/claimedaddon.json"))
        && JsonNode.Parse(File.ReadAllText(Path.Combine(stillOpen, "update.json")))!["title"]!.GetValue<string>() == File.ReadAllText(Path.Combine(stillOpen, "title"))
        && File.ReadAllText(Path.Combine(stillOpen, "key")) == File.ReadAllText(Path.Combine(wagoPr, "key")));

    // The dossier guard: the CurseForge one merges only once the maintainer fills in the Project ID; nothing outside its add-on changes.
    File.WriteAllLines(P("claim-changed.txt"), ["listed/cfclaimed.json"]);
    var filled = Directory.CreateDirectory(P("claim-head/listed")).Parent!.FullName;
    var cfEntry = JsonNode.Parse(File.ReadAllText(Path.Combine(cfPr, "files/listed/cfclaimed.json")))!;
    string[] Guarded(string head) => ["dossier-guard", "--id", "cfclaimed", "--changed", P("claim-changed.txt"), "--base", Path.Combine(cfPr, "files"), "--head", head];
    Expect("dossier guard: refused while the Project ID is missing", cfEntry["sources"]?[0]?["projectId"] is null && Code("reports.cs", Guarded(Path.Combine(cfPr, "files"))) == 1);
    cfEntry["sources"]![0]!["projectId"] = 999999903;
    File.WriteAllText(Path.Combine(filled, "listed/cfclaimed.json"), cfEntry.ToJsonString());
    Expect("dossier guard: passes once it's filled in", Code("reports.cs", Guarded(filled)) == 0);
    File.WriteAllLines(P("claim-changed.txt"), ["listed/cfclaimed.json", "listed/madeup-addon.json"]);
    Expect("dossier guard: another add-on's file is refused", Code("reports.cs", Guarded(filled)) == 1);

    // Closed as no: the maintainer's pull request records it in rejected.json.
    File.WriteAllText(P("rejected.json"), """{"$schema":"schema/rejected.schema.json","rejected":[]}""");
    File.WriteAllText(P("declined.txt"), "entry:madeupnew\nrepo:madeup-addon/someone/madeup-addon\nclaim:wago/x/y\n");
    File.Copy(P("confirmed.before.json"), P("confirmed.json"), true);
    Run("reports.cs", [.. propose, "--rejected", P("rejected.json"), "--declined", P("declined.txt")]);
    var noes = JsonNode.Parse(File.ReadAllText(P("rejected.json")))?["rejected"]?.AsArray();
    Expect("propose --declined: a closed new add-on and repo are recorded in rejected.json, once", noes?.Count == 2
        && noes[0]?["field"]?.GetValue<string>() == "entry" && noes[1]?["value"]?.GetValue<string>() == "someone/madeup-addon"
        && Code("validate.cs", [P("rejected.json")]) == 0 && File.ReadAllText(P("body.md")).Contains("rejected.json", StringComparison.Ordinal));

    // Merged: the Wago one is listed with the mark; the CurseForge one, still without its Project ID, isn't.
    File.Copy(Path.Combine(wagoPr, "files/listed/claimedaddon.json"), P("listed/claimedaddon.json"), true);
    File.Copy(Path.Combine(cfPr, "files/listed/cfclaimed.json"), P("listed/cfclaimed.json"), true);
    Run("generate.cs", generate);
    var withClaims = JsonNode.Parse(File.ReadAllText(P("catalog.json")))?["addons"]?.AsArray().OfType<JsonObject>().ToList() ?? [];
    Expect("generate: a merged claim is listed with the page marked as named by players, and one without its Project ID isn't",
        withClaims.FirstOrDefault(a => a["id"]?.GetValue<string>() == "claimedaddon")?["sources"]?[0]?["namedBy"]?.GetValue<string>() == "players"
        && !withClaims.Any(a => a["id"]?.GetValue<string>() == "cfclaimed"));
}
catch (Exception e) when (e is InvalidOperationException or IOException or System.Text.Json.JsonException)
{
    Console.WriteLine($"FAIL {e.Message}");
    failures++;
}
finally
{
    Directory.Delete(work, true);
}
Console.WriteLine(failures == 0 ? "reports end-to-end test passed." : $"reports end-to-end test: {failures} failed.");
return failures == 0 ? 0 : 1;

string P(string name) => Path.Combine(work, name);

void Write(string name, JsonNode node) => File.WriteAllText(P(name), node.ToJsonString());

JsonObject? Entry() => JsonNode.Parse(File.ReadAllText(P("catalog.json")))?["addons"]?.AsArray().OfType<JsonObject>()
    .FirstOrDefault(a => a["id"]?.GetValue<string>() == "madeup-addon");

void Expect(string name, bool ok)
{
    if (!ok)
    {
        failures++;
        Console.WriteLine($"FAIL {name}");
    }
}

// Decrypts the store as reports.cs writes it.
string Open(string text)
{
    var node = JsonNode.Parse(text)!;
    byte[] B(string field) => Convert.FromBase64String(node[field]!.GetValue<string>());
    var (data, plain) = (B("data"), new byte[B("data").Length]);
    using var aes = new AesGcm(Convert.FromBase64String(storeKey), 16);
    aes.Decrypt(B("nonce"), data, B("tag"), plain, Encoding.UTF8.GetBytes("forever-addon-catalog relay store v1"));
    return Encoding.UTF8.GetString(plain);
}

// Runs one of the scripts with dotnet from the repository root and returns its exit code.
int Code(string script, string[] arguments)
{
    var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
    start.Environment["STORE_KEY"] = storeKey;
    foreach (var a in new[] { "run", Path.Combine("scripts", script), "--" }.Concat(arguments))
    {
        start.ArgumentList.Add(a);
    }
    using var process = Process.Start(start)!;
    _ = process.StandardOutput.ReadToEndAsync();
    _ = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    return process.ExitCode;
}

// Runs one of the scripts with dotnet from the repository root; throws, with its output, when it fails.
string Run(string script, string[] arguments)
{
    var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
    start.Environment["STORE_KEY"] = storeKey;
    foreach (var a in new[] { "run", Path.Combine("scripts", script), "--" }.Concat(arguments))
    {
        start.ArgumentList.Add(a);
    }
    using var process = Process.Start(start)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
        throw new InvalidOperationException($"{script} {arguments.FirstOrDefault()} exited {process.ExitCode}: {stderr.Result.Trim()} {stdout.Result.Trim()}");
    }
    return stdout.Result;
}

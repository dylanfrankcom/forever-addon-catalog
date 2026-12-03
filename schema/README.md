# Catalog format (schema 4)

`catalog.schema.json` is the format of `catalog.json`, as JSON Schema 2020-12. `catalog.json` is written by `scripts/generate.cs` (see [Where the catalog comes from](#where-the-catalog-comes-from)), never by hand. Rules the schema can't express are checked by `scripts/validate.cs`:
- IDs are unique.
- `requires`, `optional` and `conflicts` name existing IDs.
- Every entry's `author` is in `authors`, and every author is the author of at least one entry.
- An author's `name` is one name, and their `profiles` are on GitHub, Wago or CurseForge, at most one per site.
- No two entries claim the same folder, except a port and its original (`portOf`), which share no edition.
- `portOf` names an existing entry that isn't itself a port and shares no edition with it.
- Each edition's `interface` is its `gameVersion`'s, a PTR's `of` is a live edition, every edition an entry lists is in `editions`, its `upToDate` is right, and its `released` is a real day, not in the future. No edition lists a `.toc` suffix twice, ignoring case.
- `added` is a real day and not in the future.
- On a PR, compared with the base branch: changed entries or authors come with a `version` bump, and new entries have `added`.

## Top level
| Field | What |
|---|---|
| `schemaVersion` | Always `4` for this format. The app refuses a catalog whose `schemaVersion` it doesn't know and keeps using the copy it has. Format 2 (catalog 2.0.0) made `sponsor` a list; format 1's was one link. Format 3 (catalog 3.0.0) gave authors a record of their own. Format 4 (catalog 4.0.0) is the generated catalog: the `forever` block is gone (`editions.forever` replaces it), `editions` is required, and an entry's `homepage`, `repository` and `issues` moved into `links` (see [Changing the format](#changing-the-format)). |
| `version` | The catalog's own version: the UTC date it was built and that day's build number (`2026.11.28.3`). The generator changes it whenever entries change; the app uses it to say what's new and how fresh the catalog is. Catalogs before it used a semantic version (`4.20.0`), which counts as earlier. |
| `editions` | Every edition of the game the catalog covers (see [Editions](#editions)). Added in catalog 3.1.0, required from format 4. |
| `tagList` | Optional. The tags the catalog allows, in display order: `id`, `name` (sentence case, safe to lowercase), `group` (`interface`, `playing`, `items`, `people`, `other`) and `discover: false` on a tag left out of Discover and Trending (libraries and developer tools). An app names a tag it doesn't know yet from here. |
| `rankings` | Optional. Orders for finding add-ons, keyed by edition ID, or `all` for every edition (an app uses its edition's when there is one, else `all`): `asOf` (the UTC day they were worked out), `popular` (every add-on the catalog can measure, most first: GitHub's download total less the downloads the release check made itself; the rest come after, by name), `trending` (add-ons growing now, most first; being in it is the Trending mark: a week's downloads, less the check's own, well above what every add-on gets, two weeks running, so a jump from nothing waits a week; never an add-on with warning signs for a new owner or a single release; most gained for its size first) and `newPick` (Discover's New this month, up to 8, changed when downloads are read, weekly: add-ons whose first GitHub release is under a month old, never Check first or From players, from an owner account that isn't brand new unless the author already has an established add-on here, ranked by downloads, less the check's own, for their age). An edition's lists name only entries listed for it; no library is ever in `trending` or `newPick`. Orders and membership only, never a count. |
| `renamed` | Optional. IDs that were renamed, each old ID to the entry it is now (`{ "old-id": "new-id" }`), from `renames.json` with chains followed to the listed entry. An app moves what it keeps under an old ID (its library, pins, notes) to the new one, so a rename needs only a catalog update. An old ID is never reused, and the map keeps every rename, so a copy that was offline for months still finds its way; an old ID taken again before the beta, or whose entry is gone, is left out. |
| `authors` | Every author an entry names, keyed by author ID (see below). |
| `addons` | The entries. |

## Editions
`editions` is keyed by a fixed edition ID, in Battle.net's order. The app takes every edition's names and current Interface from here, so the next Classic expansion renames an edition, or moves its Interface, without an app update. Adding an edition ID is a schema change.

| ID | `name` | `shortName` | `product` | `folder` |
|---|---|---|---|---|
| `retail` | World of Warcraft (Retail) | Retail | `wow` | `_retail_` |
| `classic` | Mists of Pandaria Classic | MoP Classic | `wow_classic` | `_classic_` |
| `anniversary` | Burning Crusade Anniversary | TBC Anniversary | `wow_anniversary` | `_anniversary_` |
| `classic_era` | World of Warcraft Classic | Classic Era | `wow_classic_era` | `_classic_era_` |
| `forever` | WoW: Forever | Forever | `wowf` | `_forever_` |

| Field | What |
|---|---|
| `name` | Battle.net's name, with "(Retail)" added to World of Warcraft. |
| `shortName` | For tight places: labels on rows and the edition switcher. |
| `product` | The product code in Battle.net's `.build.info`. |
| `folder` | The edition's folder in the `World of Warcraft` folder; its AddOns folder is `<folder>\Interface\AddOns`. |
| `gameVersion` | The live client's version (`12.1.5`). |
| `interface` | That version's Interface: major × 10000 + minor × 100 + patch (`12.1.5` is `120105`, `1.60.1` is `16001`). The validator checks the sum. |
| `interfaceSince` | The day the live client moved to this Interface, `YYYY-MM-DD`. An add-on whose latest checked release still lists the previous one stays listed for 60 days from this day, marked "Not updated for 12.1.5 yet", then only under "Include out of date" until a release lists the current one. Installed copies are never affected. |
| `tocSuffixes` | The `.toc` suffixes the edition loads, most preferred first (see [How an edition reads an add-on](#how-an-edition-reads-an-add-on)). Added in catalog 3.4.0. |
| `gameTypes` | The game type names its `[AllowLoadGameType]` / `[ExcludeLoadGameType]` load conditions use. Added in catalog 3.4.0. |
| `packagerFlavors` | The flavors the common packager's `release.json` gives this edition's files. Added in catalog 3.4.0. |
| `fileWords` | Words in a release file's name that mark it as this edition's. Added in catalog 3.4.0. |

### How an edition reads an add-on
The app and this repo's release checker both follow these fields, so they never disagree about which file an edition reads. When Blizzard adds an expansion or a PTR moves to another version, only the edition's entry changes.

- **Which `.toc`:** for an add-on folder `<F>`, the edition reads `<F><suffix>.toc` for the first of its `tocSuffixes` that exists, in order, and otherwise the plain `<F>.toc`. File names ignore case, so the validator refuses two suffixes that differ only in case. Every suffix starts with `_` or `-`.
- **Load conditions:** a `## Key: value` line may end with `[AllowLoadGameType a, b]` or `[ExcludeLoadGameType a, b]`. The line applies to the edition only when every `Allow` condition names one of its `gameTypes` and no `Exclude` condition does; lines that don't apply are ignored. For a key given more than once, the last line that applies wins.
- **The Interface line:** `## Interface:` may list several values, separated by commas, spaces or tabs (`## Interface: 11509, 50504, 16001`). The add-on supports the edition when one of them is the edition's `interface`.
- **Which file in a release:** when the release has the common packager's `release.json`, the edition's file is the one whose flavor is in its `packagerFlavors`. Otherwise, a release with one file per edition is matched by `fileWords` in the file name, and a release with a single file uses that file for every edition.
- **PTRs** list the values of the version they run: PTR (Classic Era) on 2.5.6 reads `_TBC` files, like TBC Anniversary.
- **Folders made for other editions:** a release made for every edition can carry folders only some of them load (Deadly Boss Mods' Midnight modules list only Retail's Interface). For an edition, a folder whose `.toc` lists only Interfaces that other editions accept is left out: the edition's `folders` lists the ones it installs, and the app installs only those. Never the add-on's main folder, never a folder one that stays requires (the release then fails for that edition), and never a folder whose Interface no edition accepts (that's out of date, and fails as before). Left-out folders get every safety check all the same.

| Edition | `tocSuffixes` | `gameTypes` | `packagerFlavors` | `fileWords` |
|---|---|---|---|---|
| `retail`, `retail_ptr`, `retail_ptr2` | `_Mainline`, `-Mainline` | `mainline`, `standard` | `mainline`, `retail` | `mainline`, `retail` |
| `classic`, `classic_ptr` | `_Mists`, `_Classic`, `-Mists` | `mists` | `mists` | `mists`, `mop` |
| `anniversary`, `classic_era_ptr` | `_TBC`, `_BCC`, `_Classic`, `-TBC`, `-BCC` | `tbc` | `bcc`, `tbc` | `tbc`, `bcc`, `anniversary` |
| `classic_era` | `_Vanilla`, `_Classic`, `-Vanilla`, `-Classic` | `vanilla`, `classic` | `classic`, `vanilla` | `vanilla`, `era` |
| `forever` | `_Forever`, `-Forever`, `_Camelot`, `-Camelot` | `camelot` | `camelot`, `forever` | `forever` |

"Camelot" is the Forever client's own name: add-ons built with the common packager ship `_Camelot.toc` files with Forever's Interface. `_Classic` is read by every Classic edition; `-Classic` only by Classic Era.

### PTRs
The PTRs Battle.net offers are editions too, with one more field: `of`, the live edition Battle.net files the PTR under. That stays so even when the PTR runs another edition's version (today PTR (Classic Era) runs 2.5.6); the app checks add-ons against the version a PTR runs. The validator checks that `of` is a live edition. Betas aren't listed: Battle.net shows them only to invited accounts. The app manages PTRs only when the player turns them on.

| ID | `of` | `name` | `shortName` | `product` | `folder` |
|---|---|---|---|---|---|
| `classic_ptr` | `classic` | PTR (MoP Classic) | PTR MoP Classic | `wow_classic_ptr` | `_classic_ptr_` |
| `classic_era_ptr` | `classic_era` | PTR (Classic Era) | PTR Classic Era | `wow_classic_era_ptr` | `_classic_era_ptr_` |
| `retail_ptr` | `retail` | PTR (Midnight 12.1.7) | PTR 12.1.7 | `wowt` | `_ptr_` |
| `retail_ptr2` | `retail` | PTR (Midnight 12.1.5) | PTR 12.1.5 | `wowxptr` | `_xptr_` |

Battle.net puts the expansion and version in a Retail PTR's name, so the name changes with each patch: it's updated here with its `gameVersion`.

## The wanted list: wanted.json
`wanted.schema.json` is the format of `wanted.json`, which `scripts/reports.cs` (`wanted`) writes with each catalog build: what the catalog is missing, for an add-on manager to show its players, so they know where a report helps. It's rewritten from the reports players sent (see [CONTRIBUTING.md](../CONTRIBUTING.md#version-reports-from-the-app)); an item leaves once its change has merged.

| Field | What |
|---|---|
| `schemaVersion` | Always `1` for this format. |
| `items` | The items, add-ons first, then by ID. |

Every item has `kind`, `needs` and `progress`: how far it has come toward a decision under the rule for its kind, rounded down to `0`, `25`, `50`, `75` or `100`, where `100` means it's being checked. It combines how many players reported it and over how long; the counts and the rules aren't published.

| `kind` | Fields | `needs` |
|---|---|---|
| `addon` | `source` (`curseforge` or `wago`), `name`, `editions`, and when known `folder` (its main folder), `project` (the CurseForge project ID or the Wago Project ID) and `state` | `listing`: players suggested it and it isn't listed (it's proposed as an entry in a pull request of its own until the maintainer merges it). One row per add-on (its main folder), with the site that's furthest along, and only once more than one player has sent it. `state` is `differs` when players sent different files under the add-on's name (the same version, not the same file); the row then has no page. Otherwise it's left out. `project` is there only once players agree on that one page: enough different players named it, nearly all of those who suggested the add-on on that site, and no other page is named by more than one player. Until then, or while players name different pages, the row has no page. |
| `page` | `key` (`<edition>/<main folder>`, lower-cased), `name`, `folders`, `editions` | `page`: players have this add-on and its files don't say where it's published; helpers are asked to find its CurseForge or Wago page. Listed only past a bar, never with a page anyone named, and gone once an entry lists that folder for the edition. Its progress is toward listing. |
| `details` | `id`, `name` | Any of `summary` and `languages` (the entry has none), and `toc` (players' `.toc` details are waiting). For entries listed by hand. |
| `version` | `id`, `name`, `source`, `edition` | `version` (no confirmed version for that edition yet) or `newer-version` (players reported a newer one). For entries listed by hand. |

## Checksum history: checksums.json
`checksums.schema.json` is the format of `checksums.json`, which `scripts/generate.cs` writes beside `catalog.json` and keeps as it goes: the files each listed add-on was known by, so an add-on manager can recognise a zip exactly even when it isn't the latest (otherwise only the folder names match, which is never proof). Each run adds the GitHub releases the release check downloaded (as in `versions.json`) and the CurseForge and Wago versions players confirmed (`confirmed.json`), and keeps the rows the previous file had: the latest-only files can't rebuild it. `addons` is keyed by catalog ID, each a list of files newest first:

| Field | What |
|---|---|
| `sha256` | The zip's SHA-256, lowercase hex. |
| `edition` | The edition it was checked or confirmed for. |
| `source` | `github`, `curseforge` or `wago`. |
| `version` | The version as the source names it: a GitHub tag, or the version players reported. |
| `date` | The day it was first known: the release's publish day, or the day the version was confirmed. A file seen again keeps its first day. |
| `shared` | `true` when the same checksum is listed under another add-on too (a re-upload, or one zip for several): treat it as no exact match for either. |

Bounded: the last 10 files per add-on, edition and source, none older than a year. An add-on the catalog no longer lists leaves the history. The validator checks the order, the bound, a file listed once per edition and source, and that `shared` is set exactly when another add-on lists the checksum.

## IDs used: ids.json
`ids.schema.json` is the format of `ids.json`, which `scripts/generate.cs` writes beside `catalog.json` and only ever adds to: every add-on and author ID the catalog has published, kept after the entry or author is gone, so an ID is never reused. It was started from `catalog.json`'s history.

- **`addons`**, keyed by ID: what the add-on was known by: `repos` (GitHub, `owner/name`), `repoIds` (those repositories' permanent IDs), `curseforge` (project IDs) and `folders` (its main folder). IDs follow the repository: an add-on that comes back from the same repository (by its permanent ID, whatever its name now) or CurseForge project gets its ID again. A repo with only the same name, another repository's ID or none known, is held for the maintainer, and an override's `id` settles it. A listed entry follows its repository too: a different repository now at its name is held. Any other add-on never gets the ID, even one with the same folder.
- **`authors`**, keyed by ID: `githubId`, the permanent ID of the GitHub account the author was made from, when it was. No other account gets that ID. A gone author's ID with no account recorded and no hand-written record is never given out again, even to the login it was made from, and a new author named in players' reports never gets one used before.

The validator checks that every entry's ID is recorded with its repos, CurseForge projects and main folder, and every author's with its account. A file that can't be read stops the generator.

**Renames before the 0.9.0 beta** (`renames.json`, format `renames.schema.json`): `{ "from", "to", "repo", "reason", "date", "issue" }` for each. The generator applies one while `from` still belongs to `repo` (its record here, else the catalog's entry): the entry, its record here and its history in `versions.json` and `checksums.json` move to `to`, and `from` is freed. Applied, the line is a no-op kept as the record. A `to` that's taken stops the run, and so does one an earlier line renamed away, unless the line says `"reusesId": true` (before the beta only). An old ID is never handed to a new entry. From the beta on, IDs are renamed only this way, and `catalog.json` publishes every rename in `renamed` (below).

## Checked releases: versions.json
`versions.schema.json` is the format of `versions.json`, which `scripts/generate.cs` writes from the release check, beside `catalog.json`: the latest checked release of each add-on for each edition, so the app finds updates without asking GitHub. `addons` is keyed by catalog ID, then by edition ID.

| Field | What |
|---|---|
| `release` | The release as the source names it (a GitHub tag). |
| `file` | The release file's name. |
| `url` | Where it downloads from, `https://` only. |
| `size` | The file's size in bytes, as GitHub lists it. |
| `sha256` | The file's SHA-256 in lowercase hex. The app refuses a download that doesn't match. |
| `interface` | The Interface the file's `.toc` lists for this edition. |
| `upToDate` | Whether that's the edition's current Interface; false for a release that isn't updated yet. |
| `folders` | The folders this edition installs, when some of the release's are left out for it ([folders made for other editions](#how-an-edition-reads-an-add-on)). Left out, it's all of them. |
| `scripts` | The script files the release ships (`.py`, `.sh`, `.ps1`, `.psm1`, `.psd1`: Windows doesn't run them on a double-click), by path in the zip, at most 200: usually the author's build tools, which the game never loads. They don't fail the check; the app warns before installing, and asks again when an update adds one. Programs, and files Windows runs on a double-click (`.exe`, `.dll`, `.msi`, `.bat`, `.cmd`, `.vbs`, `.js` and the like), still fail it. Left out when there are none. |
| `published` | The day the release was published. |

Only releases that passed the release check, or that it found not updated yet, are listed, at the next check after a release is published. Each release gives the day it was published (`published`) and the exact time (`publishedAt`, UTC), which an app measures its waits from. `checked` is when the run that last changed the file finished: a run that finds nothing new doesn't rewrite it, so its ETag stays valid. A run that would drop more than half the listed add-ons writes neither file and keeps the last good ones. One file for several editions is listed under each of them, with the same hash and link (the validator checks). A release with one file per edition lists each edition's own file.

```json
{
  "schemaVersion": 1,
  "checked": "2026-11-26T04:00:00Z",
  "addons": {
    "questie": {
      "classic_era": { "release": "v12.1.1", "file": "Questie-v12.1.1.zip", "url": "https://github.com/Questie/Questie/releases/download/v12.1.1/Questie-v12.1.1.zip", "sha256": "…", "interface": "11509", "published": "2026-11-20" },
      "forever": { "release": "v12.1.1", "file": "Questie-v12.1.1.zip", "url": "https://github.com/Questie/Questie/releases/download/v12.1.1/Questie-v12.1.1.zip", "sha256": "…", "interface": "16001", "published": "2026-11-20" }
    }
  }
}
```

## Add-on details: addons/&lt;id&gt;.json
One file per listed add-on released on GitHub, written by `scripts/details.cs`, never by hand (format: `schema/details.schema.json`). The app fetches it, with its ETag, only when the player opens the add-on, and shows `catalog.json`'s data while it loads or when it can't be fetched. An add-on with no GitHub source has none.

| Field | What |
|---|---|
| `schemaVersion` | Always `1`. |
| `id`, `repo` | The catalog ID (the file's name) and the repo it was read from. |
| `about` | The README, as Markdown. An add-on that shares its repo with other listed add-ons gets the README in its own folder, or the root one only when its title is the add-on's name; otherwise there is no `about`. `aboutTruncated` is `true` when it was cut at the size cap. |
| `releases` | The five latest stable releases, newest first: `tag`, `name` (when it isn't the tag), `published` (UTC day), `notes` (Markdown; `truncated` when cut). |
| `changelog` | The repo's CHANGELOG, as Markdown, only when no release has notes (`changelogTruncated` when cut). |
| `screenshots` | Up to 12 images on GitHub (`raw.githubusercontent.com`, `user-images.githubusercontent.com`, `github.com/user-attachments/assets`), from the README and a `screenshots` folder. Linked, never copied. |
| `stats` | `stars`; `openIssues` (left out when issues are off); `contributors` (left out when GitHub won't say); `lastRelease` and `releaseDates`, the days of the 50 latest stable releases. |
| `languages` | Locales the main `.toc` has a `Title-xxXX` or `Notes-xxXX` for. |
| `technical` | `folders` (as in `catalog.json`), `editions` (every edition its `.toc` files list an Interface for, checked or not), and from the main `.toc`: `requires`, `optional`, `savedVariables`, `savedVariablesPerCharacter`. |

**Markdown is text only:** no raw HTML outside code, links are absolute http(s), mailto or `#` anchors, and images are https. Images can be on any host; an app may choose to load only those on GitHub. The validator checks all of it, that each file is named after its ID, and that the ID is listed in `catalog.json`.

## An author
`authors` is keyed by a stable author ID, with the same rules as an add-on's `id`: lowercase words joined by hyphens (`plusmouse`, `nikita-snetkov`), never changed or reused. Every author an entry names has a record, so the app can group their add-ons and give them a page, and every record is used by at least one entry.

| Field | Required | What |
|---|---|---|
| `name` | yes | How the author is shown: one name, the add-on's main author or the owner of its listing on its first source (the Wago or CurseForge author, else the GitHub owner). Not a list of contributors or a group: the validator refuses a comma, a semicolon, "&", "and others" or "contributors". |
| `homepage` | | The author's own site, `https://` only. Not an add-on's page. |
| `profiles` | | Full links to the author's own pages on GitHub, Wago and CurseForge, as each site writes them, at most one per site. The app shows them on the author's page, named by site. |
| `sponsor` | | Every page where the author asks for support, `https://` only, most preferred first. How they're chosen: [Support links](#support-links). |
| `githubId` | | For an author made from a GitHub account, the account's permanent ID. Author records follow the account, not its name: a renamed account keeps its author ID, and a login now belonging to a different account never gets the author, its profile or its support links; its add-ons wait for the maintainer. Written by the generator; a record written by hand may set it. |

```json
"authors": {
  "example-author": {
    "name": "Example Author",
    "homepage": "https://example.com/",
    "profiles": ["https://github.com/example", "https://www.curseforge.com/members/example"],
    "sponsor": ["https://ko-fi.com/example"]
  }
}
```

### Support links
A wrong link would send a player's money to the wrong person, so `sponsor` lists only pages the author lists themselves, never guessed, and each is checked:
- **From the author's own repositories only:** each listed repository's `FUNDING.yml` (or the owner's `.github` repository's), as GitHub reads it. Never from a fork or another account's repository.
- **GitHub Sponsors:** only an account that has a Sponsors listing and owns the repository, or is a public member of the organisation that does. It comes first.
- **Everything else:** in the file's order, `https` only (an `http://` link, or one written without a scheme like `paypal.me/name`, is read as the same page over `https`). A shortened link (bit.ly and the like) is listed as the page it leads to, found from the shortener's redirect, never as the short link. A page listed under two addresses is included once.
- **Reported:** every refused link, and every link that appears, changes or goes away, is listed in the generator's report for the maintainer to look at.

An author's name never shows an email address: the generator drops one from a `.toc`'s Author (in brackets, angle brackets or on its own; a handle like `Name@GitHub` stays), and the schema refuses one in `overrides/_authors.json`.

Authors written by hand (`overrides/_authors.json`) keep their own list, which can also include the Donate button on their CurseForge or Wago page. A player can suggest one with the [Suggest a support link](../.github/ISSUE_TEMPLATE/support-link.yml) form; the maintainer adds it by hand, only after seeing on the author's own page that the author links to it.

## An entry
| Field | Required | What |
|---|---|---|
| `id` | yes | Lowercase words joined by hyphens (`baganator`, `wim`). Stable: never changed or reused. The app's library refers to it. A new entry's ID is its main folder in lowercase, with anything but letters and digits turned into hyphens (`DBM-Core` → `dbm-core`, `WeakAuras` → `weakauras`); the owner is added when two add-ons share a folder name. |
| `name` | yes | Display name: the main `.toc`'s Title, cleaned of colour codes, textures and version numbers, with a leading tag in angle brackets turned into plain words (`<DBM Media> Countpack HotS` gives "DBM Media Countpack HotS"), else the main folder. |
| `languages` | | The WoW locales (`enUS`, `deDE`, `zhCN` …) the add-on's text supports, so apps can hide add-ons a player can't read: the translation files its release ships outside its libraries (`Locales/deDE.lua`, or Deadly Boss Mods' `localization.de.lua`; `enGB` counts as `enUS`), and its `.toc`'s translated Notes. When it has translations and its name and summary are in Latin script, `enUS` too, as the base text they're made from. With neither, the script of its name and summary when it isn't Latin: Chinese gives `zhCN` and `zhTW`, Korean `koKR`, Cyrillic `ruRU`. Left out when unknown, which never means English. An override can give its own. |
| `otherNames` | | Other names the add-on is known by, for search only, never shown as its name: the repository's name as words (`Max-Camera-Distance` and `MaxCameraDistance` give "Max Camera Distance"), without a leading or trailing "wow" or "addon", and left out when `name` already holds it once case and symbols are ignored, and for a repository that releases several add-ons. An override can give its own list. |
| `summary` | yes | One line, from the author: the main `.toc`'s Notes, else the repository's description, else its README's first sentence. Cleaned like `name` and kept whole up to 500 characters: a longer one ends at its last sentence end within that, else at a word with "…". The app fits it to each place's space (one line in a list row, two on Discover, all of it in the details). An add-on with none of these isn't listed unless an override gives one. |
| `summaries` | | The summary in other languages, from the `.toc`'s `Notes-deDE` lines and the like, keyed by the game's locale. |
| `sources` | yes | Where to get it, in order of preference (see below). At least one. |
| `folders` | yes | Every top-level AddOns folder it installs. Several-folder add-ons list all of them (Questie, QuestieDB, QuestieTrace); they're always installed, updated and removed together. Letters, digits, `_`, `.`, `-`, `!` and inner spaces: a leading `!` is how an add-on loads before the others (`!BugGrabber`). No paths, no leading dot, and no trailing space or dot. |
| `editions` | | The editions it supports and what its latest checked release lists for each (see [Editions](#editions)): its `interface`, whether that's `upToDate`, `released`, the day (UTC) the release was published, left out when it isn't known, `folders`, the ones the edition installs when some of the entry's are [made for other editions](#how-an-edition-reads-an-add-on) (left out, it's all of `folders`), and `scripts`, the script files the release ships, as in `versions.json` (left out when there are none). Written by the generator; for an add-on that isn't released on GitHub, from the editions its override lists, which the maintainer checked by hand (`upToDate` is still worked out from the edition's current Interface). |
| `tocPath` | | The `.toc` to read the Interface from, relative to the zip's top level (`Questie_Forever.toc`, `OpenMap/OpenMap.toc`). Without it, the app looks for `<Folder>_Forever.toc`, `<Folder>-Forever.toc`, `<Folder>_Camelot.toc`, `<Folder>-Camelot.toc`, then `<Folder>.toc` in the first folder (Camelot is the Forever client's own name). |
| `author` | yes | The author's ID in `authors` (`plusmouse`). The author's name, links and support pages live in their record, once for all their add-ons. A curated record (`overrides/_authors.json`) when there is one, else one made from the repo's GitHub owner, else, for an add-on listed from players' reports, a name-only one (the name from its `.toc`, no links). For one listed from its declared pages that no player's file has tied to its repo yet, the owner's record has no links either. |
| `authorUnconfirmed` | | `true` on an add-on listed from the pages its GitHub repo's `.toc` declares while no player's file from those pages has named that repo: the repo isn't linked and the author is shown as unconfirmed. Left out once one has. |
| `tags` | | From the [closed list](#tags), main tag first (see below), at most 3: chosen in [`tags.json`](../tags.json) from the add-on's name, summary, folders and README, with the author's own Category and topics as a hint, and marked `from.tags: "inferred"`. Only an entry with no chosen tags yet gets the author's words matched against the list (`toc-category`, `topics`); an override's tags win over both. |
| `icon` | | A square-ish PNG of the add-on's own image (never game art), kept in this repo's `icons/`, from the first that can be read: the image its author names for the catalog (`## X-Forever-Icon` in the main `.toc`, a path into the add-on's own folders written like IconTexture); a logo file in its repo at the release's tag (in the root, the main folder or a folder for pictures, named with "logo" or starting with "icon", at least 128 px and at most 5:4); the main `.toc`'s IconTexture. Larger ones are shrunk to 256 px. `from.icon` says which (`author-icon`, `repo-logo`, `toc-icon`). Left out otherwise; the app shows its main tag's icon. |
| `iconSize` | | The icon's shorter side in pixels, for an icon in `icons/`, so the app can show a small one without blowing it up. |
| `added` | for new entries | The day the entry joined the catalog, `YYYY-MM-DD` (`2026-11-20`). The app sorts by it. Optional in the format, but on a PR the validator requires it on every new entry. |
| `links` | | The add-on's own pages: `homepage` (only when it isn't the default: the app's default is the `repository`, else the first source's page), `repository` (the public GitHub or GitLab repo with its code) and `issues` (where players report problems). All `https://`. The generator fills `repository` and `issues` from the GitHub repo. Also `curseforge`, `wago` and `wowinterface`: the add-on's pages on those sites, from its main `.toc`'s `X-Curse-Project-ID`, `X-Wago-ID` and `X-WoWI-ID`. Those IDs are taken as the author states them (`from` says `toc`), never confirmed with the sites, which can't be asked automatically. Instead: none is taken from a fork, and an ID two listed add-ons both claim stays on the one that already had it in the previous catalog and was listed before the other (the newer claim is dropped and named in the generator's report), and otherwise goes to neither, unless an override confirms the right one (`from` then says `override`). The CurseForge and Wago sources an override lists (every add-on listed by hand) give the entry those links (`from` says `source`), in place of its `.toc`'s, and count as claims a `.toc` can't share. An override sets a link, or removes one with `null` (a player's "Wrong link" report). Nothing in the catalog asks CurseForge, Wago or WoWInterface anything: a link that no longer leads anywhere is reported by players. |
| `downloads` | | How often it's downloaded, for lists, sorting and its page: `total` (every release's files), `latest` (GitHub's Latest release's files) and `read`, the day (UTC) the counts were read. Only GitHub's own public download counts for release files, read weekly by discovery; the app tracks nothing (its installs download from GitHub, so they're already counted). GitHub doesn't count its source-code archives. Left out for add-ons not released on GitHub. |
| `trust` | | What players can go on to trust it, from public data only: see [Trust signals](#trust-signals). |
| `requires` | | IDs that must be installed too. Browse offers them together. |
| `portOf` | | The ID of the add-on this entry is a port of: the same add-on (a folder or CurseForge project) from another GitHub owner, for editions the original doesn't support. Only on a port, never on an original; the two share no edition, so for any one edition at most one of them has the folder. |
| `requiresFolders` | | Required add-ons that no entry ships, by folder name, from the `.toc`'s `## Dependencies` or `## RequiredDeps` (`DBM-Core` for the DBM packs), so apps can say what's missing. Blizzard's own `Blizzard_` folders are left out. A folder an entry ships goes in `requires` instead. |
| `optional` | | IDs it works with when they're there. Listed, not added. |
| `conflicts` | | IDs it overlaps with. A warning, never a blocker. |
| `similar` | | Up to four other add-ons in the catalog that do the same job or go well with this one: `{ "id": "sortwell", "why": "Also one bag window, sorted into sections you define." }`. `why` is plain words on one line, at most 80 characters, with no links or markup. Never the entry itself, each once. From [`similar.json`](../similar.json) ([`similar.schema.json`](similar.schema.json)), chosen by `scripts/similar.cs` from a shortlist the script made and reviewed in a pull request. |
| `notes` | | Anything worth knowing ("the author disabled CurseForge API downloads, so Wago comes first"). |
| `tagged` | | The newest version the add-on's author tagged on GitHub, `{ "version", "date" }`, for an entry tied to its repo (by the repo's permanent ID) whose releases have nothing to download. Only where the tag clearly is the version: the packager's `.pkgmeta` with a main `.toc` whose Version is `@project-version@`, or a tag named as the `.toc`'s Version; never one that looks like a pre-release (alpha, beta, rc, pre, dev, test, nightly, or a hyphenated suffix after the version: tags carry no pre-release flag), and never one dated ahead of today. It's what the author tagged, never a file a page is known to have. A page players got an older version from, since the tag, is `behind`. From discovery's newest tags, at no extra request. |
| `linkOnly` | | Link only, at the author's request: `{ "url": "https://..." }`, their chosen download page. The entry stays listed, but the app sends players to that page and never downloads the file itself, and it's left out of `versions.json`. From the add-on's override. |
| `ownApp` | | The add-on's own app, when its author recommends one for installing and updating it (Spoken Manager for Spoken): `name`, `url` (its page, `https`) and an optional `marker`, a folder or file name the app leaves in AddOns while it's in use (`.spoken-manager`), a plain name with no path separators or wildcards. An optional `folders` lists every folder the app installs, packs the catalog doesn't list included: folder names, or a name ending in `*` for every folder that starts with it (`SpokenQuestsAudio*`); left out, it's the entry's own `folders`. A pattern may not cover another entry's folder. The app recommends it, and leaves the add-on and those folders to it while the marker is there, so two tools never change the same folders. From the add-on's override. |
| `githubWithdrawn` | | The GitHub repo the catalog had linked this add-on to was withdrawn because the link stopped holding: `{ "repo": "Owner/Name", "reason": "archived", "date": "2026-11-28" }`. `reason` is `archived` (the repo is archived or gone), `new-owner` (it moved to another owner or name) or `not-named` (its `.toc` no longer names the add-on and its release isn't the confirmed file). An app warns players who installed the add-on from that repo. Written by the reports workflow into the add-on's override, and cleared when it's linked again. |
| `standing` | | Only for an entry listed from players' reports (`listed/`) or from its declared pages: `provisional` while it's new (the app marks it From players), `established` once it has stood long enough. Left out, the entry is established. |
| `places` | | Only for an entry listed from players' reports or from its declared pages: every page it's on, `{ "site", "state", "evidence" }`, in the order the app lists them (current first). `site` is `curseforge`, `wago` or `github`, and the page's address is in `links`. `state`: `current` (players get files from it), `behind` (another page has a newer version), `unseen` (the add-on's author names it, and no player has got a file from it yet), `quiet` (players got files from it before, none lately) or `reported` (players report a problem with it). `evidence`: `read` (the catalog read the add-on's own files there), `declared` (the add-on's files name it), `download` (players' downloads came from it) or `named` (players named it). A place whose page isn't in `links` is left out. |
| `withdrawn` | | Releases the app never offers: `{ "release": "861", "reason": "…" }`. `release` is a GitHub tag, CurseForge file ID or Wago release, as the source names it. |
| `overrides` | | Changes from a release on: `{ "releaseFrom": "900", "folders": [...] }` and/or `tocPath`. Rare. |
| `from` | | Where the generator took each value from (`name`: `toc-title`, `folder` or `override`; `summary`: `toc-notes`, `repo-description`, `readme` or `override`; and so on), so a wrong one is easy to trace. `"entry": "override"` marks an add-on that isn't released on GitHub, whose whole entry is an override, and `"entry": "declared"` one listed from the pages its GitHub repo's `.toc` declares, with that repo in `repository` (`owner/name`), linked or not. |

## Trust signals
`trust` is written by the generator for add-ons released on GitHub, from public data only. Nothing here keeps an add-on out of the catalog: every add-on whose release passes the check is listed, and the signals decide how the app shows and handles it.

| Field | What |
|---|---|
| `built` | The workflow in the add-on's own repo that built the file, from GitHub's build record for it (an [artifact attestation](https://docs.github.com/actions/security-for-github-actions/using-artifact-attestations), as `actions/attest-build-provenance` writes it), for every listed edition's file. A hand-uploaded zip has none. The catalog reads the workflow the record names; it doesn't verify the record's signature (`gh attestation verify` does). |
| `repoSince`, `ownerSince` | The days (UTC) the repo and its owner's GitHub account were made. |
| `releases`, `stars` | Its number of GitHub releases, and its stars. Download counts are in `downloads`. |
| `ownerAddons` | How many other listed add-ons come from the same GitHub owner. |
| `marker` | `yes` or `no`, from the author's `## X-Forever-Catalog:` line in the `.toc`. |
| `badges` | `built`: `built` is set. `new`: its first release came out less than 30 days ago (known only when it has at most 100 releases). |
| `warnings` | Warning signs, also listed in the generator's report for the maintainer: `hidden-code` (a `.lua` file that runs text as code with `loadstring` or `load` and also holds a long run of base64, `\ddd` escapes or a long `string.char` list), `unexpected-files` (archives or native code, which an add-on never needs; programs already fail the check, and scripts are listed in `versions.json`'s `scripts`), `new-owner` (the owner's account is less than 90 days old), `single-release` (it has one release). |
| `careful` | True when it has any warning sign. The app holds its new releases longer before offering them and leaves it out of Update all until it has none. |

Cross-references count too: the `.toc`'s CurseForge, Wago and WoWInterface pages are in `links`. A wrong signal is corrected the usual way: an issue, then an override or a fix to the rule.

## Tags
`tags` come from this list, and the validator refuses any other. **The first tag is the add-on's main one:** the app shows its icon on the add-on's cards when the add-on has no `icon` of its own, and suggests add-ons that share it as related, so put first what the add-on is mainly for. Add more only when they help someone find it (Questie: `quests`, `map`).

**Chosen tags.** Most add-ons set no Category or topics, and those that do rarely say enough, so [`tags.json`](../tags.json) ([`tags.schema.json`](tags.schema.json)) keeps tags chosen for every entry by reading what each add-on is, not by matching words ("Accountant" isn't `class`). The author's `.toc` Category and repository topics go with each add-on as a hint, never as tags, and a row on the current `list` (3) decides its entry's tags: keyword matching can't tell what an add-on mainly does (a hunter-pet add-on isn't `collections`). A row on list 2, chosen before the hint, keeps the author's own first and fills up to 3 from it, until the re-tag replaces it; `other` is used only when nothing else is. An override's tags are never touched. Each row keeps a `fingerprint` of the name, summary and folders they were chosen from (the first 16 hex digits of their SHA-256, one per line), so they're chosen again when those change, and the `list` it was chosen against: a row from an earlier list is used only for an entry its author tagged nothing, until the re-tag replaces it. The **tags** workflow (`scripts/tags.cs`) chooses them for new and changed entries and proposes them in a pull request the maintainer reviews.

The list, in display order (the catalog's `tagList` names and groups them for the app):

| Tag | Group | For add-ons about |
|---|---|---|
| `interface-suites` | interface | A whole replacement interface, or a plugin for one. |
| `unit-frames` | interface | Player, target, party and raid frames. |
| `action-bars` | interface | Action bars and their buttons. |
| `nameplates` | interface | Nameplates. |
| `tooltips` | interface | Tooltips and what they show. |
| `keybinds-macros` | interface | Key bindings, click casting and macros. |
| `controller` | interface | Playing with a gamepad or controller. |
| `info-bars` | interface | Data bars and broker displays. |
| `skins-fonts` | interface | Skins, textures, fonts and themes. |
| `interface-tweaks` | interface | Moving, hiding, scaling and fixing the game's own windows, bars and buttons. |
| `combat` | playing | Damage and threat meters, cooldowns, auras, combat text. |
| `dungeons-raids` | playing | Boss mods, timers, group finders, Mythic+. |
| `class` | playing | One class's or spec's helpers. |
| `pvp` | playing | Battlegrounds, arenas and world PvP. |
| `quests` | playing | Quests, objectives and quest givers. |
| `leveling` | playing | Leveling guides and experience. |
| `map-travel` | playing | The world map and minimap, waypoints, routes and travel. |
| `bags` | items | Bags, the bank and items across characters. |
| `gear` | items | Equipment sets, item level, stats, upgrades, repairs. |
| `loot` | items | Loot tables, drops and rolling for loot. |
| `professions` | items | Professions and gathering. |
| `auction-house` | items | Buying, selling and pricing at the auction house. |
| `gold-trade` | items | Gold, vendoring, mail and trading with players. |
| `collections` | items | Mounts, pets, toys, appearances, achievements, reputations. |
| `chat` | people | Chat windows, whispers and messages. |
| `social-guild` | people | Friends, guilds, groups and other players. |
| `roleplay` | people | Character profiles, emotes, immersion. |
| `sound-music` | other | Sounds, music and voice. |
| `alts-records` | other | Your characters at a glance: played time, records, statistics. |
| `games` | other | Mini-games and fun. |
| `settings-performance` | other | The game's settings, profiles and performance. |
| `addon-dev` | other | Libraries and tools for add-on authors (`discover: false`: left out of Discover and Trending). |
| `other` | other | Nothing above fits. |

Changing the list is the maintainer's: a schema change (the enum), the generator's `tagList` and `tags.cs`'s descriptions together, made with the app's side.

## Sources
| `type` | Fields |
|---|---|
| `github` | `repo` (`owner/name`), `assetPattern` (regex the asset's file name must match), optional `excludePattern` and `tagPrefix`. The release GitHub flags as **Latest** is used, never a pre-release. With `tagPrefix`, for a repo that releases several add-ons, only releases whose tag starts with it (case-sensitive, `"spoken/"`) are this add-on's: the newest stable one by publish date among the repo's newest 100 releases, never a draft or pre-release, and its version is the tag after the last `/` (`spoken/v3.13.1` is `v3.13.1`). |
| `curseforge` | `projectId`. The newest stable (release-type) file that lists `editions.forever.gameVersion`. |
| `wago` | `id`, the Wago Project ID the author declares in `X-Wago-ID` (6 to 12 letters and digits, case kept), as in `https://addons.wago.io/addons/<id>`. Compared exactly. An optional `slug` is kept for reading only. Newest stable release. |

A CurseForge or Wago source players named (its author's files don't declare it) carries `namedBy: "players"` and `checked`, the day it was proposed: it came from a claim's pull request the maintainer checked and merged. The mark goes once the author declares the same ID; a declared ID that differs goes to the maintainer and never replaces it by itself. In an override, a CurseForge one's `projectId` is `null` until the maintainer fills it in on that pull request; nothing is listed from it until then.

CurseForge and Wago sources can also say where a player downloads the Forever release by hand, for the app's **Open download page** button. On both sites the newest upload is often for another game flavor, so the front page can lead to the wrong file. Both fields are optional; leave them out when the front page gets it right.

| Field | What |
|---|---|
| `downloadPage` | The files page to open instead of the front page, filtered to the Forever game version where the site allows it. CurseForge: `https://www.curseforge.com/wow/addons/<project>/files` or `/files/all`, with an optional query. Wago: `https://addons.wago.io/addons/<id>/versions` (the Project ID, or the slug), with an optional query. The validator refuses any other host or path. |
| `downloadHint` | One short sentence telling the player which file to pick, when the page alone doesn't make it clear ("the file whose name ends in -forever"). |

CurseForge and Wago sources can also carry `confirmed`: versions players reported downloading and the maintainer confirmed, keyed by edition ID, each with `version` (as the `.toc` gives it), `sha256` (of the zip, lowercase hex) and `date` (the day it was confirmed). It's only for editions the entry lists. The generator copies it from [`confirmed.json`](../confirmed.json) ([`confirmed.schema.json`](confirmed.schema.json)), which changes only through the reports workflow's reviewed pull request; an override can't set it. An app can treat a download whose hash matches as that version, and a newer confirmed version as an update.

Regexes use .NET syntax, matched against the file name only.

## Where the catalog comes from
`scripts/generate.cs` writes `catalog.json` from three things:
1. **The release check** (`checks.json`, from `scripts/check.cs`): every add-on whose latest GitHub release passed for the catalog's scope, the Forever edition for now. Only that release's folders, `.toc` and editions are used, so nothing is listed that wasn't downloaded and checked.
2. **Discovery** (`candidates.json`, from `scripts/discover.cs`): the repo's description, topics and `.toc` fields (Title, Notes, Author, Category, IconTexture, dependencies), taken from the `.toc` of the main folder the release check found: as the release itself has it when the check recorded it, else the repo's, whichever `.toc` discovery picked first.
3. **Overrides** (`overrides/<id>.json`, format `override.schema.json`): hand corrections for one entry. With `"repo"`, they correct that GitHub repo's generated entry and apply only while its release passes the check; without it, the file is the whole entry of an add-on that isn't released on GitHub. A repo that releases several add-ons gets one override for each, with `"repo"` and its `"tagPrefix"`: the check then reads each prefix's release instead of the repo's Latest, and the repo is listed only through those entries (they carry no CurseForge project or download counts, which are the whole repo's). An override with `"partOf": "<id>"` makes its add-on part of that entry instead of an entry of its own: its release is still checked, and its folders are added to the entry's `folders`. That entry must be link only, since the app installs neither (a part of any other entry is left out and reported); Spoken's voice packs are parts of Spoken this way. Without `"repo"`, an override also lists `editions`: each edition the maintainer checked the release for by hand, with the `interface` it lists (and `folders` or `released` when needed). Any edition the catalog covers can be listed; one it doesn't is left out and reported. With `"repo"`, editions always come from the checked release, except on an add-on listed by hand that the reports workflow linked to its GitHub repo: its override keeps `editions` beside `repo`, and the entry comes from the checked release while it passes and from the hand-written fields while it doesn't (it isn't dropped). A repo that releases several add-ons (`tagPrefix`) never has `editions`. `overrides/_authors.json` (format `authors.schema.json`) holds the author records written by hand.
   The one exception: an add-on on GitHub with nothing to download there (no release, or one with no `.zip`) whose own `.toc` declares its CurseForge or Wago page is listed from those pages (`from.entry` `declared`): provisional, with no `github` source (the repo is linked as source code only), each page `unseen` until players get files from it, its edition from the `.toc` at the repo's HEAD and its version from the author's tag (`tagged`). How it's screened, limited and withdrawn is in `scripts/README.md` (generate.cs).
4. **What players' reports add** (`listed/<id>.json`, format `listed.schema.json`): the reports workflow's own file for an entry, never edited by hand. It holds what players' `.toc` details add to an entry (editions, languages, optional add-ons, a missing summary), a GitHub repo the workflow linked, and the whole entry of an add-on listed from players' suggestions, with its `standing` and `places`. It can say less than an override: no web addresses of its own, no GitHub download source (a repo only through `repo`, the link rule) and no notes. The override with the same ID is laid over it and always wins: a field the override sets is the override's, and the workflow's value is ignored and not proposed again. Editions, languages, optional add-ons and sources are merged instead: the override's first, then the workflow's additions, the override's winning for the same edition or site, so an add-on listed by hand keeps getting new editions. `rejected.json` (format `rejected.schema.json`) lists what the maintainer turned down (`{ "addon", "field", "value" }`: an edition, a language, an optional add-on, a summary, a GitHub repo, a version the maintainer undid (`source/edition/version`), or the entry itself), which the workflow never proposes again.

Never listed: repos on `optout.json` (format `optout.schema.json`: `{ "repo", "reason", "date", "issue", "ownerId", "reuploads" }` for each; an author's request, or the maintainer's decision, such as an account that re-uploads other authors' add-ons (`reuploads`: still read, so its copies count against others); `ownerId` matches the account by its GitHub ID), add-ons whose `.toc` says `## X-Forever-Catalog: no` (the author's own opt-out), compilations of unrelated add-ons, collections (a release that also ships a separate add-on: a folder with its own `.toc` and Title, not named after the main folder, not a library or a `!` helper, and with no dependency either way with another folder of the release; a plugin, library or module that depends on, or is depended on by, another folder belongs), copies of an add-on already listed (same CurseForge project or folder; the one already in the catalog, else the one released for more editions, stays), and add-ons with a folder name the format doesn't allow. An entry keeps its ID and `added` date from run to run. The catalog `version` goes up a minor version when anything changes and a major version when the format does.

## Changing the format
- **A new optional field** stays in the same format: an app that doesn't know the field ignores it.
- **Removing or changing a field**, or making one required, needs a new `schemaVersion`. An app that doesn't know the new format keeps the last copy it has, so the app that reads it ships first.

## Example
```json
{
  "id": "baganator",
  "name": "Baganator",
  "author": "plusmouse",
  "summary": "Bag and bank replacement with search and sorting.",
  "tags": ["bags"],
  "added": "2026-11-20",
  "sources": [
    { "type": "wago", "id": "a1B2c3D4" },
    { "type": "curseforge", "projectId": 914482 }
  ],
  "folders": ["Baganator"],
  "tocPath": "Baganator/Baganator.toc",
  "requires": ["syndicator"]
}
```

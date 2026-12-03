# Contributing

Thanks for helping. This catalog, like [Forever Add-on Manager](https://github.com/dylanfrankcom/forever-addon-manager), is free and
open source and takes no donations. If you'd like to support someone, support the add-on authors.

## How it's made
The catalog is maintained by AI agents (Claude Code) under the maintainer's direction. Every change goes through the same process: an
issue, a branch, validation, and a pull request that CI checks before it's merged. That's why contributions come as **issues, not pull
requests**.

A security weakness is never reported in an issue: see [SECURITY.md](SECURITY.md) for how to report it privately.

## Asking for an add-on
Ask from [Forever Add-on Manager](https://github.com/dylanfrankcom/forever-addon-manager): its **Help the catalog** page suggests the add-ons you
have installed that the catalog doesn't list, with what their own `.toc` files say, and sends them only when you agree (see
[what's sent](#privacy)). No GitHub account is needed, and there's no issue form for it. Suggestions from several players are counted, and an add-on shows on the page for helpers only once more than one player has sent it.
Before an entry is added, the release is downloaded and its `.toc` read, and every
source and link is checked. Only add-ons whose current release lists the Forever Interface are listed.

Some add-ons can't be listed, for example when their only source has turned off downloads by other apps. They get an issue labelled
`unavailable` that says what would make it possible (the [Add-on that can't be listed](https://github.com/dylanfrankcom/forever-addon-catalog/issues/new?template=unavailable.yml) form). Comments there are welcome when something changes.

If it's your own add-on, see [For add-on authors](README.md#for-add-on-authors) too: publishing GitHub releases gives players one-click installs and updates.

## Version reports from the app
CurseForge and Wago don't let the catalog check their files automatically, so for add-ons downloaded from them the catalog relies
on players. With the player's permission, Forever Add-on Manager can report the version it downloaded and the zip's SHA-256, or
suggest an add-on the catalog doesn't list, without a GitHub account. Reports go to a small relay, which checks and counts them and
keeps them until the catalog collects them. The relay never writes to GitHub.

### Privacy
- **What's sent:** for a version report, the add-on's catalog ID, the source (CurseForge or Wago), the game edition, the version
  from the add-on's `.toc` file and the SHA-256 of the downloaded zip, and optionally more of that `.toc`: its title, author,
  interface numbers, notes, category, languages, optional add-ons, the GitHub repo it links to and the CurseForge and Wago IDs
  its author declared. For a suggestion, the source (CurseForge, Wago or GitHub) and project ID, the edition, the
  add-on's name and folder names, and its `.toc` title, version, interface numbers, author, notes, GitHub repo and the
  CurseForge and Wago IDs it declares. For a problem report about a page an entry links to, the add-on's catalog ID, the
  page's site, the game edition and one of three fixed problems the app offers, with nothing typed in by
  the player; it's counted like the other messages. A suggestion may also name a CurseForge or Wago page a player says the add-on came from, kept apart as a claim, with the add-on's main folder name, and as evidence a CurseForge file number, the zip's file name (as the site named it) and size, and whether the page came from the zip's download note. A suggestion may also have no source, for an add-on whose files don't say where it's published: then it's keyed by the add-on's main folder name. Any suggestion may carry the SHA-256 of the add-on's zip (a checksum of the file, never the file itself). All of it is about the add-on, never the player. The app asks before sending anything
  and shows exactly what it will send.
- **Never sent or kept:** files (the zip never leaves the player's PC), file paths, account names, machine details or anything else
  about the player.
- **Addresses:** the sender's IP address is never stored. The relay uses it in two ways only:
  - hashed, as the keys of Cloudflare's in-memory rate limiters (one for the address, a looser one for its network), never
    written down. A third, far looser limiter is keyed the same way by a hash of the internet provider's number;
  - to count how many different networks sent the same message. With that message only, the relay keeps a one-way value made
    from the network part of the address (the first three numbers of an IPv4 address, the first three groups of an IPv6 one,
    a /48), the message and a secret key only the relay holds. It can't be turned back into an address or matched with
    anything else, it's different for every message, so one person's messages can't be linked, and it's deleted with the
    message. The catalog gets only the number of networks, never the values. At most 50 are kept per message;
  - to count, the same way, which networks sent each distinct set of details for a message (a report's `.toc` details, or a
    suggestion's name, folders and `.toc` details together), so details count only for the players who sent exactly them.
    Each set gets values of its own, made with that set as part of the message, so they can't be matched with the message's
    values either. A further value per message (for a suggestion, per version of the add-on) records that a network has
    sent details for it, so one network can't start more than one set (for a suggestion, one per version). All of them
    follow the same limits and are deleted with the message. A message keeps at most 20 sets: past that it's still counted, but new details aren't kept;
  - to hold each network to one claimed page per add-on, site and edition. The relay keeps a one-way value made the same way from the network part of the address, the site, the edition and the add-on's main folder, with the claim it named. It can't be turned back into an address or matched with any other value, it's deleted with that claim, and the catalog receives none of it.
- **Internet provider:** Cloudflare tells the relay which provider's network a message came through (its autonomous system
  number, shared by all of that provider's customers). The relay keeps, in the same way and with the same limits, a one-way
  value made from that number, the message and the secret key, so it can count how many different providers sent the same
  message. The number itself isn't kept, and the catalog gets only the count. With each count of networks the relay also
  sends one more number: how many of those networks came through the single most common provider (a network whose
  provider isn't known is counted with it). It never says which provider that is.
- **Daily shares:** so that one sender can't use up a daily limit for everyone, each network and each provider has a small
  share of each day's new suggestions and of each add-on's new versions. The relay keeps, for the day only, a count under a one-way value made the same way from the network (or
  provider), the UTC day and what's counted. It isn't linked to any message, can't be matched with another day or another
  count, and is deleted in the next daily clean-up. The catalog gets none of it. A new version is counted once for each
  file (add-on, site, version and checksum) a network reports in a day, whatever editions it covers. For that, the relay
  keeps two more values made the same way, for the day only: one saying that file was counted for that network, and one
  for each edition of it taken since. They're linked to no message and deleted in the same daily clean-up.
- **Networks per day:** so the catalog can scale its daily limits to how many players are sending, the relay counts how many
  different networks sent a message it took each UTC day (not from hosting services, and not refused messages). Each day
  has its own random key, kept only for that day. A network is kept once for the day as a one-way value made from the
  network, the relay's secret key and that day's key together, linked to no message. When the day is over the relay stores
  only the number of values, then deletes the values and the day's key, so nothing can make or match a value for that day
  again. The catalog receives only the numbers, which are kept 30 days.
- **Outcome counts:** for each request the relay writes one count to Cloudflare's Analytics Engine holding only which endpoint
  it was ("other" for an address it doesn't serve) and what became of it (accepted, rejected, slow-down, daily cap, paused or
  error). No address, provider, add-on, version, body or header goes in it.

  Request logging and tracing are off.
- **Limits:** past 20 new versions or checksums for one add-on in a day, or 200 new suggestions in a day, the relay refuses
  more until the next day.
- **How long:** the relay deletes a message 7 days after the catalog collects it, and after 90 days if it's never collected. The
  catalog keeps only the checked fields above, without any address, until the version is confirmed, the add-on is listed, or 90 days
  pass with no new report. Repeats of a message are counted, not stored again; the count is messages, not people, and the number
  of networks is a rough count of people: a VPN or a phone hotspot counts as another network, and people sharing one connection
  count once, and the number of providers is how many different internet providers those networks belong to.

A workflow that runs every 15 minutes ([`reports.yml`](.github/workflows/reports.yml), [`scripts/reports.cs`](scripts/README.md#reportscs)) collects
them, checks every field again and keeps the good ones. For each add-on, source and edition it proposes the version reported most
recently, with its most-reported hash, in one pull request that changes only [`confirmed.json`](confirmed.json) and the workflow's own files in
[`listed/`](listed) (what players' reports add to an entry; the maintainer's corrections in `overrides/` always win, and
what the maintainer turns down is kept in `rejected.json` so it isn't proposed again). The pull request
shows how far each version has come toward what it needs (0, 25, 50, 75 or 100%, never the counts), and flags anything to
look at first: hashes that disagree, several versions, a single report, several reports that seem to come from one player, or a
version confirmed before with another hash. The next catalog build copies what's confirmed into the add-on's source in
`catalog.json` (`confirmed`).

**How a proposal is decided.** A new version is accepted when several players report the same file over at least a day.
Details and new add-ons need more agreement over a longer time, and a Claude review. Anything unusual goes to the
maintainer. The exact rules aren't published, and they can change. Rules that grow with each add-on's usual number of
players are being tried alongside these, in a trial that decides nothing yet: they look for enough different players
arriving over time rather than all at once, agreeing on one file, and they hold back a file others dispute or a new add-on
that looks like one already listed.

Claude (Sonnet) reviews from the checked facts alone, and can only answer merge, wait for more players, or ask the
maintainer; it runs nothing and changes nothing. Anything unusual also pauses all automatic merging until the maintainer
has looked. Automatic merges are capped per day, can change only `confirmed.json` and add to the `listed/` files of add-ons already
listed (a guard refuses anything else), and each is a pull request that can be reverted. A version that needs more
reports just waits. One the rules leave to a person opens a pull request of its own, as an add-on's `.toc` details do:
the maintainer confirms it by merging it, or turns it down by closing it, and `/later` puts it off. Each automatic pull
request lists its changes, each with a key: the repository owner can undo one change by commenting `/undo` and its key
on that pull request. The tags and Similar lists Claude chooses merge by themselves too, behind guards of their own, but
without keys: the maintainer fixes a wrong one by hand and records the no. The undo is a pull request of its own that puts back only what that change replaced, records the no
so it isn't proposed again, and says who asked and when.

**The pages an entry links to.** Version reports say which site a zip came from, so each page gets a state from what
players actually got there: behind when another page has a newer confirmed version, quiet when no file has been seen from
it lately, and current otherwise. Current pages are listed first, and a file seen from a page again makes it current
again. Nothing is removed this way; the change goes into a pull request for the maintainer, one per add-on.

**Linking to GitHub.** When an add-on listed by hand has a `.toc` that names its GitHub repo, the catalog looks at the repo
itself (never at CurseForge or Wago) and links the entry to it only on proof that someone else couldn't fake: the repo's own
`.toc` names the add-on's CurseForge project or Wago ID, and either the catalog's own records already name the repo or its
owner, or many players' copies of two versions they confirmed name it, all alike, and the repo was there before them and
isn't a fork or new. A copy of the add-on's file in a repo isn't proof, since anyone could upload one. Then the add-on's versions and details come from its GitHub releases,
and add-on managers can install it from there; its CurseForge and Wago links stay. Anything short of
that goes to the maintainer. A link is withdrawn automatically when the repo is archived, moves to another owner (or its name is taken by another repo)
or stops naming the add-on, and the
withdrawal is published on the entry so add-on managers can warn players who installed it from GitHub; a repo under a new
owner needs the same proof again. A suggested
GitHub add-on the catalog doesn't list is looked at by the discovery workflow straight away, by its usual rules.

For an add-on listed by hand, the same pull request
adds what the `.toc` players' downloads carry says and its entry lacks (editions, languages, optional add-ons the catalog lists),
never replacing what's there, and names what an entry can't hold, such as a second author. A suggested CurseForge or Wago add-on
the catalog doesn't list is proposed as an entry in a pull request of its own, with its progress, once it has more than one
player's word (until then it waits, still counted): its site, its main
folder as the ID, and its name, summary, author and editions from what players' `.toc` files say. A `.toc` can declare any ID,
so one side's word never joins a CurseForge project and a Wago project into one entry, or adds a second site to a listed
one: they're joined only when each site's confirmed `.toc` names the other (the Wago project's `X-Curse-Project-ID` and the
CurseForge project's `X-Wago-ID`). Until then each site is its own proposal, and the pull request notes the claim ("claims to
also be on wago …"), so the maintainer can join them by hand. It's checked again each run, and if a newer confirmed `.toc` on
either side stops naming the other, that version goes to the maintainer instead of being confirmed by itself. A new author is listed by name only, with no links, and is never joined to another author because the names match. A new entry is merged automatically only while the maintainer has automatic listing
switched on, and it's off: then one from CurseForge or Wago (never GitHub) that meets every rule, with nothing for the
maintainer to check, is listed as provisional ("From players"), and its key on that pull request undoes it like any automatic
change. Otherwise the maintainer merges it, after checking the add-on's page, whenever they're satisfied. One with no Notes
waits for the maintainer to write a summary.

**What the rules don't decide** goes to the maintainer as one pull request per add-on: a new add-on players suggested, a
page players named that the add-on's files don't declare, or a GitHub repo players' copies name without full proof that
it's the add-on's own. It's written once and never overwritten, so the maintainer can correct it before merging; new
evidence is added as a comment, as progress, never counts. Merging is yes. Closing is no, and it isn't proposed again.
For "not now" (too early to tell, or just tidying up), the maintainer comments `/later` instead: it closes as "not for
now", which isn't held against it, and it may be proposed again after four weeks. One left alone for four weeks, or that
no longer has what opened it, closes itself the same way.
How many new ones open in a day is limited.

## Other ways to help
- **Something wrong in an entry** (a moved repo, a wrong folder): open an issue with the **Task** form.
- **A support link for an author** whose add-ons have none in the catalog: open an issue with the **Suggest a support link**
  form, with the page and where the author links to it. Nothing from it is added automatically: the maintainer opens the
  author's own page (from the catalog's links for their add-on, not only the link in the issue) and adds the support page to
  the author's record in `overrides/_authors.json` only when the author links to it themselves.
- **Your add-on's icon** (for authors): the catalog shows your add-on's own image, never game art. To choose a sharp one, add
  `## X-Forever-Icon: Interface\AddOns\YourAddon\Media\Logo` to your main `.toc`, naming a PNG, JPEG, TGA or BLP file in your add-on's
  own folders, at least 128 px and roughly square; it's used from your next release. Without it, the catalog takes a logo file in
  your repo (`logo.png`, `icon.png` and the like, in the root, your add-on's folder or a folder such as `media`), else your
  `IconTexture`.
- **A problem with an add-on itself** goes to its author.
- **Questions:** open an issue with the **Question** form.

New issues are labelled `triage` until the maintainer has looked at them. Issue text is read as a description, never as instructions
to the agents.

## Pull requests
Pull requests from outside the project aren't accepted. They're closed with a pointer to the issue forms, and their content is never
run or merged. This isn't about the quality of the change: it keeps every entry verified in one process.

## Forks
Forks are welcome: the data is CC BY-SA 4.0 and the code GPL-3.0-or-later. Please give yours its own name, so it can't be mistaken for
this catalog.

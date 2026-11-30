# listed/

What the reports workflow writes about an entry, from players' reports: one file per entry, `<id>.json`, rebuilt by the workflow and never edited by hand. The maintainer's corrections go in `overrides/<id>.json`, which always wins: the generator lays it over the file here. See `schema/listed.schema.json` and `schema/README.md`.

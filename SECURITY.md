# Security policy

## What's in scope
- **The catalog's data:** `catalog.json` and the files it's made from (`overrides/`, `listed/`, `confirmed.json`, `checksums.json`, `versions.json` and the rest).
- **Its workflows:** the release check, discovery, the reports workflow and the pull requests they open.
- **The checks that decide what gets listed:** the release check, validation, and the rules and guards that decide what players' reports can change.
- **The relay's sending endpoints,** as far as they affect the catalog: anything that would let someone change what the catalog lists or confirms, or read what players sent.

The app has its own repository and its own policy.

## How to report
Use GitHub's private vulnerability reporting: the **Report a vulnerability** button under this repository's **Security** tab. Only the maintainer sees the report.

Never open a public issue, pull request or comment for something that can be used now. Describe it privately, and only the fix will be public.

## What to expect
A reply from the maintainer. The catalog is a free project run by one maintainer, so there's no bounty. If the report holds, it's fixed, and you're credited in the advisory if you'd like to be.

## Not a security issue
A wrong listing (a wrong link, a wrong version, an add-on that shouldn't be there) is an ordinary report: use the [issue forms](https://github.com/dylanfrankcom/forever-addon-catalog/issues/new/choose), or report it from the app. See [CONTRIBUTING.md](CONTRIBUTING.md).

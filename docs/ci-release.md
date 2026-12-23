# CI and releases

## Trigger matrix

| Event | Windows build + checks | Release guard tests | GitHub Release |
|---|---|---|---|
| Push to `main` or `develop` | Yes | Yes | No |
| PR targeting `main` or `develop` | Yes | Yes | No |
| Manual dispatch | Yes | Yes | No |
| Push `v*` tag | Yes, tag/version must match | Yes | Only after both jobs succeed |
| Other branch push | No | No | No |

`Directory.Build.props` is the single application/test version source. `scripts/XrayDistribution.psm1` is the single source for the pinned Xray version, release asset, archive SHA-256 and packaged payload hashes. The build job downloads and verifies that pinned distribution once, then reuses the same bytes for integration checks and packaging; it never resolves a floating `latest` release. Packaging verifies the external archive checksum, the internal manifest, byte identity of the core and geodata, the extracted core version, the extracted GUI and a real-core integration run. Tag format is `v<major>.<minor>.<patch>` or `v<major>.<minor>.<patch>-<prerelease>` with no build metadata. The checked-out project version must match the tag exactly. Do not move or reuse published release tags. Protect version tags with repository rulesets where possible.

## Publish a candidate

From an up-to-date `main` with both CI jobs passing, where `Directory.Build.props` holds the new version (here `1.2.3`):

```sh
git switch main
git pull --ff-only origin main
git tag -a v1.2.3 -m "Release 1.2.3"
git push origin v1.2.3
```

The tag runs the full Windows pipeline again. Publication downloads the actual tested artifact, verifies its SHA-256 manifest again, resolves the exact tag ref (including annotated tags) to the tested commit, refuses existing releases, then creates a GitHub Release with generated notes and these two files:

- `XrayDesktop-1.2.3-win-x64.zip`
- `XrayDesktop-1.2.3-win-x64.zip.sha256`

The ZIP contains the GUI, the verified Xray-core v26.11.9 executable, its GeoIP and GeoSite data, README, third-party notices, license texts, example configuration and the internal SHA-256 manifest. Tags with a prerelease suffix, such as `v1.2.3-rc.1`, are marked as prereleases and not latest; others publish as regular releases. Use a suffix for a candidate that should not become the latest release. A stable release still requires first passing the manual acceptance checklist. Publication of a stable tag is an explicit maintainer approval; CI cannot verify interactive/manual checks on its own. The package contains only the pinned public Xray distribution and the application; private configurations, test data and logs are never published. No PAT is required: the publication job uses the repository's `GITHUB_TOKEN` with `contents: write`, subject to repository/organization rules. The other jobs have read-only contents permissions. If a release already exists, review it rather than overwriting its assets or moving the tag.

## Release guard checks

```sh
bash scripts/Test-Release.sh
```

The shell fixture uses a mocked `gh` executable and synthetic assets. It verifies prerelease and stable annotated-tag paths, moved-tag rejection, existing-release refusal, checksum mismatch, missing checksum, branch/manual event rejection and invalid tag rejection. These checks run on Ubuntu independently of the Windows build. They do not make any real GitHub requests or establish Windows acceptance.

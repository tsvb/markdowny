# Publishing to winget

markdowny goes into the [Windows Package Manager](https://learn.microsoft.com/windows/package-manager/)
community repository, [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs), as the
package `tsvb.markdowny`. winget installs the same release zips that the Releases page offers: it
extracts the zip for the PC's architecture and adds the folder to the user's PATH, so `markdowny`
starts the app from a terminal. Settings, open tabs and unsaved changes are stored under
`%LOCALAPPDATA%`, apart from the app's folder, so `winget upgrade` and `winget uninstall` leave them
in place.

## What the Release workflow makes

For every release the workflow writes the three manifests winget-pkgs needs (version, en-US locale,
and installer, in [manifest format 1.10.0](https://github.com/microsoft/winget-cli/tree/master/schemas/JSON/manifests/v1.10.0)),
with the download URL and SHA-256 of each zip, and checks them against the winget schemas. They are
attached to the release as `winget-manifests-<version>.zip`, laid out as winget-pkgs lays them out:

```
manifests/t/tsvb/markdowny/1.2.3/tsvb.markdowny.yaml
manifests/t/tsvb/markdowny/1.2.3/tsvb.markdowny.installer.yaml
manifests/t/tsvb/markdowny/1.2.3/tsvb.markdowny.locale.en-US.yaml
```

`.github/scripts/winget_manifests.py` writes and checks them; the package's description, tags and
publisher are in that script. CI runs it on every pull request with stand-in zips. To run it
yourself:

```bash
python3 -m venv .venv && .venv/bin/pip install -r .github/winget/requirements.txt
.venv/bin/python .github/scripts/winget_manifests.py write --version 1.2.3 --zips <folder with the zips> --out winget
.venv/bin/python .github/scripts/winget_manifests.py check --dir winget
```

Submitting is a separate, manual step: a submission is a pull request to a Microsoft repository and
the release should be published first, since winget-pkgs' validation downloads the zips.

## Trying the manifests before submitting

On a Windows PC with winget, after extracting `winget-manifests-<version>.zip`:

```powershell
winget validate --manifest .\manifests\t\tsvb\markdowny\1.2.3
winget settings --enable LocalManifestFiles   # once, in an administrator terminal
winget install --manifest .\manifests\t\tsvb\markdowny\1.2.3
```

## The first submission

winget-pkgs reviews a new package by hand, so the first version is submitted once, by a person, with
[wingetcreate](https://github.com/microsoft/winget-create) (`winget install wingetcreate`):

```powershell
wingetcreate submit --token <GitHub token> .\manifests\t\tsvb\markdowny\1.2.3
```

The token is a classic personal access token with the `public_repo` scope: wingetcreate forks
winget-pkgs into that account and opens the pull request from it. Leave the token out and
wingetcreate signs in through the browser instead. The pull request runs Microsoft's validation
(installing the package in a clean VM); a moderator then reviews and merges it, which can take a few
days.

## Later releases

Once one version is in winget-pkgs, either submit each release's manifests the same way, or have
wingetcreate write them from the release URLs:

```powershell
wingetcreate update tsvb.markdowny --version 1.2.4 --urls `
  https://github.com/tsvb/markdowny/releases/download/v1.2.4/markdowny-1.2.4-win-x64.zip `
  https://github.com/tsvb/markdowny/releases/download/v1.2.4/markdowny-1.2.4-win-arm64.zip `
  --submit --token <GitHub token>
```

This could also run from a workflow when a release is published (for example with
[winget-releaser](https://github.com/vedantmgoyal9/winget-releaser) and `installers-regex: '\.zip$'`),
but that needs a personal access token stored as a repository secret that can open pull requests from
the maintainer's account, so it isn't set up here.

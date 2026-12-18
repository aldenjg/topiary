# Releasing

## Versioning

One version governs everything: [`Directory.Build.props`](../Directory.Build.props)
at the repository root. It feeds the assembly version, the About box, the support
bundle, and the installer. `Topiary.UI/package.json` carries the same number.

Release builds override it from the tag, so the tag is the source of truth:

```bash
git tag v1.2.3
git push origin v1.2.3
```

The release workflow strips the `v` and passes `-Version 1.2.3` through
`dotnet publish` and Inno Setup. Keep `Directory.Build.props` and
`package.json` in step with the last released tag so local builds are not
mislabelled.

## Code signing

An unsigned installer triggers a SmartScreen warning, which costs downloads and,
to a wary reader, looks like what malware looks like. Signing is worth doing once
a release has an audience to lose.

It is not, however, what makes a release stable, and the workflow used to treat
it that way: nothing could become "Latest" unsigned. That tied the project's
version number to a yearly invoice and left `/releases/latest` returning 404 for
every tool that reads it — package managers included. The two questions are now
separate.

**What decides "Latest"**: a tag at 1.0.0 or above with no pre-release suffix.
Nothing else. A pre-1.0 version, or a suffix such as `v1.0.0-rc1`, publishes as a
pre-release.

**What signing decides**: whether the notes open with a SmartScreen warning, and
whether Windows can name the publisher. An unsigned build says so in its own
release notes, directly above the checksum, however it is labelled — so a reader
is told plainly either way.

### What you need

An OV or EV code-signing certificate from a CA in the Windows trusted root
program.

Signing is necessary but not sufficient: SmartScreen reputation is built by an
application over time, from download volume and the absence of adverse reports.
Microsoft [no longer treats EV certificates as conferring instant
reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation),
so expect early downloads of a new signed build to still warn until reputation
accrues. Keeping one stable signing identity across releases is what lets
reputation accumulate rather than restart.

Since June 2023, CAs issue code-signing keys on hardware tokens or in a cloud HSM,
so a plain `.pfx` on disk is only possible for older certificates or with a cloud
signing service.

### Signing locally

```powershell
$env:TOPIARY_SIGN_THUMBPRINT = "<sha1 thumbprint of a cert in CurrentUser\My>"
# or, for a file-based certificate:
$env:TOPIARY_SIGN_PFX = "C:\path\to\cert.pfx"
$env:TOPIARY_SIGN_PFX_PASSWORD = "..."

# optional; defaults to DigiCert's RFC-3161 server
$env:TOPIARY_SIGN_TIMESTAMP = "http://timestamp.digicert.com"

cd installer
.\build-installer.ps1 -Version 1.2.3
```

The script signs the application binaries before packaging and the installer
after, always with SHA-256 and an RFC-3161 timestamp — without a timestamp,
signatures stop validating the day the certificate expires.

Pass `-SkipSigning` to build deliberately unsigned for local testing.

### Signing in CI

Add two repository secrets:

| Secret | Value |
|---|---|
| `SIGN_PFX_BASE64` | the `.pfx`, base64-encoded |
| `SIGN_PFX_PASSWORD` | its password |

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes("cert.pfx")) | Set-Clipboard
```

The workflow writes the certificate to the runner's temp directory, signs, and
deletes it in an `always()` step. A hardware-token or cloud-HSM certificate
cannot be used this way — use a cloud signing service's own action, or sign
release artifacts on a machine that holds the token.

## The WebView2 bootstrapper

The installer bundles Microsoft's Evergreen bootstrapper, downloaded from a
`go.microsoft.com` redirect whose target Microsoft can change at any time. The
build script verifies before shipping it:

1. `Get-AuthenticodeSignature` must report `Valid`.
2. The signer subject must contain `O=Microsoft Corporation`.

Either failure deletes the download and aborts the build, so an unsigned or
unexpectedly-signed stub is never shipped.

There is no SHA-256 pin, and adding one is a trap worth naming. The bootstrapper
has a single rolling URL that Microsoft re-points whenever it ships a new stub —
it changed between a local build and a CI build one day apart. A pinned hash
therefore does not freeze a version; it just breaks the next release after
Microsoft updates, with nothing actually wrong, and the fix is always to copy the
new hash over the old one. The signature check is the property that holds across
those updates. The hash is printed on every run, so a build log still records
exactly which stub went into a given installer.

## Reproducibility

`Directory.Build.props` sets `Deterministic` and, under CI,
`ContinuousIntegrationBuild`, so the same source produces byte-identical
assemblies. The build script writes a `.sha256` next to the installer and the
release workflow publishes it, so a downloader can verify what they received.

Reproducibility currently stops at the installer itself: Inno Setup embeds a
build timestamp, so two runs of `build-installer.ps1` do not produce identical
`.exe` files even from identical inputs. The assemblies inside are identical, and
the published checksum identifies the exact artifact that was released.

## Release checklist

- [ ] `Directory.Build.props` and `Topiary.UI/package.json` carry the version
- [ ] `dotnet test` and `npm test` pass
- [ ] `docs/BENCHMARKS.md` reflects the current build if the engines changed
- [ ] Signing secrets present, if this release is meant to be signed
- [ ] Tag pushed; workflow produced the release you expected
- [ ] A 1.x tag with no suffix shows as **Latest**; a pre-1.0 or suffixed tag
      shows as **Pre-release**
- [ ] An unsigned build carries the SmartScreen warning in its notes
- [ ] Installed the artifact on a clean machine and run one scan

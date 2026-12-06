# Release signing & package verification

VI Mod Manager's safety model stays **local-only**: no telemetry, no auto-updater, no package
execution, no privilege escalation. Packaging produces local artifacts; nothing is uploaded.

## What the app produces

`ReleasePackaging.Pack(...)` builds, offline:

- a ZIP of the shipped artifacts;
- `SHA256SUMS.txt` (SHA-256 of each artifact **and** the package);
- `RELEASE-MANIFEST.json` (name, version, package hash, artifact list, `signed: false`,
  `signingStatus`, safety flags `noTelemetry`/`noAutoUpdater`/`noPackageExecution`/
  `noPrivilegeEscalation`).

`ReleasePackaging.Verify(package, SHA256SUMS.txt)` checks checksums. `ReleaseVerifyResult` also
reports `Signed`. **VI Mod Manager never signs with a private key and never stores one.**

## What is *not* done in-app

Producing a **cryptographically signed** release or package is an **external** step. No signing key
or network signing service exists inside the app, and external signing infrastructure is not
configured here. `AppInfo.SigningStatus` currently reports **"SignPath application pending —
builds are unsigned"**, and `ReleaseSigning.BuildSigningStatus` returns the same.

## External signing step (required for a signed release)

1. Build the two release EXEs + `SHA256SUMS.txt` + `RELEASE-MANIFEST.json`.
2. Sign externally with **SignPath** (CI OIDC) or `dotnet sign` / `signtool` + a real
   Authenticode certificate, or sign the package with an external `.sig`.
3. Do not commit any private key; keep it in the signer's secure store.
4. Verify before publishing:
   - checksums match (`ReleasePackaging.Verify(..., requireSigned: false)`);
   - signature verifies against a trusted publisher
     (`ReleasePackaging.Verify(..., requireSigned: true)`, which uses
     `ReleaseSigning.IsAuthenticodeSigned` for Windows PE on Windows).
5. `IsAuthenticodeSigned` is a best-effort check; it does **not** validate a full trust chain,
   revocation, or timestamping. Combine with `SHA256SUMS.txt`.

Until an external signer is configured, releases ship **unsigned** but checksum-verified, with
`signed: false` in `RELEASE-MANIFEST.json`. This is reported honestly, not claimed as signed.

# Security and private reporting

## Supported versions

Only the latest published `v*` release receives fixes. v1.0 is the current stable release; use it for supported builds.

## Reporting a vulnerability

Please report security issues privately so they can be addressed before public disclosure:

- Use GitHub's **Report a vulnerability** option on the repository's **Security** tab (private vulnerability reporting is enabled), or
- Contact the maintainer privately through [GitHub](https://github.com/frame18studios) and ask for a private channel.

Do not open a public issue for an unpatched vulnerability. Include the affected version or build, reproduction steps, and the impact you observed. You should receive an acknowledgement within seven days, and maintainers will coordinate disclosure with you.

## Reporting infringing or unlawful material

Use the same private channel for takedown requests. Do not post personal contact details in a public issue. Include:

- The material you believe is infringing and its location.
- The right you believe is infringed.
- A statement that you are authorized to act for the rights holder.
- Your contact details, sent privately through the reporting channel.

See [DISCLAIMER.md](DISCLAIMER.md) for the project's scope and responsible-use terms.

## Scope

The shipped application makes no background network calls, requests no administrator privileges, and the manager executes no package payloads. It includes an optional ASI loader (source in `native/AsiLoader`) that loads user-supplied `.asi` plugins into the game only after an explicit opt-in; disable it for online play and use it only with games you own. Network activity is limited to an opt-in HTTPS download started by the user from the Add mods dialog and, since v0.4, read-only HTTPS checks of saved public source pages and download headers that the user explicitly starts after enabling the setting. Incremental updates keep deployed bytes only after the archive size, CRC-32 and the deployed SHA-256 all match; a replacement is planned before anything is unloaded; history restore only redeploys archives already in the local library or kept locally for that entry, and those kept copies are size-capped. Protocol registration is per-user and opt-in; `.vmmpack` files contain metadata only and are size-bounded on import. Generated config values merge into an existing JSON object only within a 4 MiB, 4,096-top-level-key, depth-32 read bound; larger or unreadable files are replaced after backup, and unrelated keys are otherwise preserved without ever executing package content. Library hard-link deduplication is opt-in and re-hashes both copies before touching a file; script management only renames user-supplied `.asi` files inside the chosen target folder, while the separate ASI loader is installed only when the user explicitly asks for it; saved script sets record names only, never file contents. Opaque adapters are data-only JSON descriptors with a fixed field set: they cannot run commands, load libraries, launch tools, or open proprietary containers, and exported inventories contain paths and sizes only. Reports about path traversal, unsafe writes, backup integrity, or hash verification are especially welcome. Build-time tooling and its notices are documented in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

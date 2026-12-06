# Legal Notice, Disclaimer & Responsible Use

**Last updated: 2026-12-06**

This document describes the intended scope of VI Mod Manager. It is a plain-language notice, not legal advice. It does not create rights, grant permissions, or guarantee that a particular use is lawful.

## 1. Independent, open-source local package manager

VI Mod Manager is an independent, open-source desktop utility for managing user-supplied packages in local folders. The current build provides package-based mod management, opt-in direct-link package fetching, limited read-only executable-name hints, a pre-deploy process/writability guard, a manifest-based mod maker, and reversible file deployment to user-selected folders. It also contains an optional ASI loader, built from the source in `native/AsiLoader`, which a user may install into a game folder and explicitly enable to load user-supplied `.asi` plugins into that game process. The manager itself never executes package code. Game-specific compatibility, RPF parsing or editing, game-file overrides, and mod discovery are not implemented.

- It is **not affiliated with, connected to, endorsed by, sponsored by, authorized by, or associated with** any game publisher, developer, platform holder, mod site, or other company. It is not a product of any such organization.
- It does not host, index, catalog, recommend, link to, or distribute third-party mods, game files, or game assets. The only bundled package is `examples/example-package-demo.zip`, an original text-and-JSON demo created for this project and covered by the repository's MIT License.
- The current release makes no compatibility, support, or endorsement claim for any specific product. The app operates on loose files inside a folder selected by the user. Opaque containers remain whole files; the app does not decrypt or rebuild them. Any future product-specific support would remain unaffiliated with the relevant rights holder.
- The project uses no third-party logos, art, or game assets and makes no claim to any third-party mark.
- All third-party product names, trademarks, service marks, and logos belong to their respective owners. The project name and logo are used only to identify this open-source project and do not claim any third-party mark.
- The word "mod" in the project name reflects the intended mod-management purpose. It does not imply affiliation with, endorsement by, or authorization from any modding community or rights holder.

## 2. What the software does — and does not do

The application:

- Reads ZIP archive structure and plain-JSON manifest metadata.
- Copies package payload files as opaque bytes into a folder the user selects.
- Optionally writes typed JSON configuration values declared by a package manifest.
- Backs up overwritten files and records SHA-256 hashes so deployment can be reversed.
- Stores its own settings, package library, and backups in a separate data directory.
- Optionally installs the ASI loader under a host DLL name and, only when the user explicitly enables loading, loads `.asi` plugins that the user supplied into the game process.
- Starts the game executable only on the user's explicit request; it never launches the game automatically.

The current application does **not**:

- Include, host, or link to game files, game assets, mods, `.asi` plugins, third-party mod repositories, or other third-party content. The app downloads only a direct archive link that you paste in yourself, at your request; the project supplies no download sources.
- Execute package code, scripts, installers, or payload content inside the manager. The separate, optional ASI loader loads user-supplied native plugins into the game only after an explicit opt-in. Opening a local folder in File Explorer is a separate, user-initiated convenience action.
- Decrypt, unpack, or modify proprietary game containers. Any format support would cover only formats the project has the rights to handle and would not bypass DRM, license checks, anti-cheat systems, or access controls.
- Patch memory, inject into another process, or interact with a game's network traffic or online services. The loader's only action is `LoadLibraryW` on files the user placed beside it.
- Provide cheat, piracy, account, or access-control functionality, or help evade anti-cheat or online restrictions.
- Send runtime telemetry or require an online account.
- Collect, transmit, or sell personal data.

This list describes the current source tree. Game-specific changes, if implemented, are documented in the release notes for the version that introduces them and remain subject to applicable permissions and terms.

The optional ASI loader is built from the source in `native/AsiLoader`; no `.asi` plugin is bundled. The embedded loader binary should be verified against a build of that source. It is unsigned until the project's signing setup covers native artifacts, and it is intended for offline, single-player use with games you own.

## 3. Third-party content and user responsibility

The [MIT License](LICENSE) applies only to the original source code of VI Mod Manager. It does not grant any license or permission to copy, modify, distribute, or deploy third-party files, mods, assets, trademarks, or game content.

If you import, deploy, or share a package, you are responsible for:

- Having the rights, licenses, and permissions required for that content.
- Complying with the terms of service, EULA, and community rules that apply to the target software or platform.
- Ensuring that your use does not infringe copyright, trademark, database, or other rights.
- Keeping backups and verifying that you are deploying to a folder you control.
- Disabling the ASI loader before playing online, and complying with the game's anti-cheat, online, and terms-of-service rules. Modding online games can lead to account penalties; this project does not support or encourage that.
- Owning a lawful copy of any game you modify. The project supplies no game, key, or bypass.

The app validates paths and hashes, not intent. It does not scan packages for malware or verify that their content is lawful. Only import packages from sources you trust.

Do not use VI Mod Manager to infringe rights, bypass technical protection measures, distribute malware, cheat online, or violate applicable law or platform terms.

## 4. No endorsement or compatibility claims

References to file formats, folders, game titles, or mod-management workflows are provided for interoperability and description only. Naming a third-party title to describe the local folder workflow is descriptive use; it does not grant permission to use associated trademarks, art, lore, or content, and it does not imply endorsement, partnership, sponsorship, compatibility, or authorization by any rights holder. The project does not authorize modding, reverse engineering, or any other activity that a target product's terms may prohibit.

## 5. Notice and takedown

This repository does not host user packages. If you believe that material in this repository or its release assets infringes your rights, including trademark or other intellectual-property concerns, use the private reporting channel described in [SECURITY.md](SECURITY.md). Do not post personal contact details in a public issue. Include:

- The material you believe is infringing and its location.
- The right you believe is infringed.
- A statement that you are authorized to act for the rights holder.
- Your contact details, sent privately through that channel.

Maintainers will review the request and remove or disable access to material where appropriate. Please only submit claims you are authorized to make.

## 6. No warranty

The software is provided "as is", without warranty of any kind, express or implied, including warranties of merchantability, fitness for a particular purpose, title, and non-infringement. To the maximum extent permitted by law, the authors and contributors are not liable for any claim, damage, or other liability arising from the software or its use. See [LICENSE](LICENSE).

## 7. Not legal advice

This notice describes the project's intended scope. It is not legal advice and does not guarantee that a use is lawful or that a rights holder will not raise a claim. A disclaimer cannot create permission to use third-party material. If you have a specific legal question, consult a qualified lawyer in your jurisdiction.

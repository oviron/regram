<div align="center">

<img src="assets/icon-1024.png" alt="Regram" width="128" height="128">

# Regram

**Native Windows 11 Telegram client with Fluent Design 2, Ghost Mode, saved deleted messages, and edit history.**

**English** · [Русский](README.ru.md)

<p>
  <a href="https://github.com/oviron/regram/releases/latest"><img src="https://img.shields.io/github/v/release/oviron/regram?include_prereleases&style=flat-square&color=4C8AD9&logo=github" alt="Latest Release"></a>
  <a href="https://github.com/oviron/regram/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/oviron/regram/ci.yml?branch=main&style=flat-square&logo=githubactions&logoColor=white&label=CI" alt="CI Status"></a>
  <a href="https://github.com/oviron/regram/releases/latest"><img src="https://img.shields.io/badge/platform-Windows%2011%20%7C%20.NET%2011-1A2028?style=flat-square&logo=windows11" alt="Platform"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/oviron/regram?style=flat-square&color=2B6CB0" alt="GPL-3.0 License"></a>
</p>

<p>
  <a href="#features">Features</a> ·
  <a href="#screenshots">Screenshots</a> ·
  <a href="#install--auto-updates">Install</a> ·
  <a href="#risks--privacy">Risks & Privacy</a> ·
  <a href="#how-the-fork-is-organized">Architecture</a> ·
  <a href="#building-from-source">Build</a>
</p>

<br>

<img src="docs/screenshots/regram-hero-dark.png" alt="Regram — Fluent 2 Cool Slate UI on Windows 11" width="840">

</div>

---

Regram is an unofficial, native Telegram client for Windows 11 built on [TelegramMessenger/Unigram](https://github.com/TelegramMessenger/Unigram) (`Telegram.Modern.slnx`: `.NET 11 + CsWinRT + UWP XAML + TDLib`) and inspired by [oviron/taugram](https://github.com/oviron/taugram) and AyuGram. No Electron, no Qt, no embedded browser — pure native Windows 11 Fluent Design 2 with **MicaAlt**, a unified **44 px** titlebar, and a **Cool Slate** dark palette.

Regram installs side-by-side with the official Store Unigram using its own package identity (`38833FF26BA1D.Regram`) and an isolated local database. It is not affiliated with Telegram.

## Features

### Everyday

Available out of the box without enabling risky switches.

| Feature | What it does |
|---|---|
| **Windows 11 Fluent 2 UI** | Unified `44 px` MicaAlt titlebar, Cool Slate elevated cards (`#1A2028` / `#212832` / `#171D24`), icon-first folder rail with 3 px accent bars, and `Segoe UI Variable` typography. |
| **OLED True Black mode** | Pure `#000000` backgrounds with Mica/Acrylic disabled. Locks theme overrides while active and restores Cool Slate when turned off. |
| **GitHub auto-updater** | Checks `oviron/regram` releases on GitHub, verifies `SHA256SUMS` before launching `.msixbundle`/`.msix` installers, and can be triggered manually from **Settings → Regram**. |
| **ID & data center** | User, group, and channel profiles show Bot API IDs and DC numbers with click-to-copy. |
| **Seconds in timestamps** | Message timestamps display `HH:mm:ss`. |
| **Hide stories** | Hides the story strip from the chat list. |
| **More accounts** | Raises the local multi-account limit beyond 6 accounts. |
| **Perceptual volume curve** | Applies a cubic (`x³`) perceptual gain curve to media playback for smooth low-volume control. |

### Dangerous

Hidden behind a first-launch 10-second consent dialog (`DangerousFeaturesAllowed`). See [Risks & Privacy](#risks--privacy).

| Feature | What it does |
|---|---|
| **Ghost mode** | Stops sending read receipts, online status, typing indicators, voice/video note played states, and channel view counts. Includes a titlebar **Ghost** pill and `Ctrl+Shift+G` shortcut, plus optional `ReadOnReply` and scheduled send. |
| **Saved deleted messages** | Sidecar SQLite (`RegramDatabase` in WAL mode) preserves messages deleted by others across restarts, showing a subtle `deleted` badge and a dedicated deleted-messages viewer. |
| **Edit history** | Stores up to 50 previous versions of edited messages, accessible from the message context menu. |
| **Content protection bypass** | Lets you copy text/media and forward messages as clean copies (without "Forwarded from") from restricted chats. |
| **View-once retention (`Kept`)** | Saves view-once photos and videos locally before expiration without marking them opened (with a triple safety gate for secret chats). |

### Planned

- **ChatLock** (DPAPI + Windows Hello per-chat lock with search/notification leak protection).
- **Color & bubble radius editor** + custom Regram app icons.
- **Local MCP server** (`127.0.0.1` loopback with Bearer auth) for AI assistants.
- **Additional Taugram parity** (translators, regex filters, JSON message inspector).

See [docs/regram/ROADMAP.md](docs/regram/ROADMAP.md) for the full roadmap (in Russian).

## Screenshots

<div align="center">
<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/regram-hero-dark.png" alt="Regram Main Window" width="420">
      <br><sub><b>Main window</b> — Unified 44 px titlebar, Ghost pill, Cool Slate cards &amp; <code>deleted</code> badge</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/regram-settings-dark.png" alt="Settings -> Regram" width="420">
      <br><sub><b>Settings → Regram</b> — Ghost Mode, Deleted Messages, OLED &amp; GitHub Auto-Updates</sub>
    </td>
  </tr>
</table>
</div>

## Install & Auto-Updates

**One-click install (Windows x64).** Download `Regram-<version>-win-x64-setup.exe` from [GitHub Releases](https://github.com/oviron/regram/releases/latest), run it and approve the Windows administrator prompt. Setup automatically adds the signing certificate to the computer’s Trusted People store, installs the MSIX bundle and opens Regram. Regram runs alongside official Unigram and keeps its data separate.

**Manual install.**

1. Download the `.msixbundle` and `SHA256SUMS` from the same release.
2. Run this command in PowerShell and compare the hash with the entry for your bundle in `SHA256SUMS`.
   ```powershell
   Get-FileHash .\Regram-*.msixbundle -Algorithm SHA256
   ```
3. If the hashes match and Windows trusts the signing certificate, open the `.msixbundle` and select **Install**.

**Auto-updates.** With either installation method, Regram checks GitHub Releases every 6 hours and verifies the downloaded `.msixbundle` against `SHA256SUMS` before starting the update. Manage checks in **Settings → Regram → Updates**.

## Risks & Privacy

- **Telegram ToS:** Dangerous features violate the [Telegram API Terms of Service](https://core.telegram.org/api/terms) and may lead to account restrictions or bans. Use them at your own risk.
- **Explicit 10-second consent:** Dangerous features stay hidden and inactive until you explicitly confirm the risk dialog (the **Enable** button unlocks after a 10-second countdown, and closing the dialog without choosing cancels). You can revoke all dangerous features anytime in **Settings → Regram**.
- **Zero telemetry:** Regram removes upstream crash/analytics keys and official Telegram cloud update channels, talking only to Telegram MTProto (via TDLib) and `api.github.com/repos/oviron/regram/releases/latest` (which can be disabled in Settings).

## How the Fork Is Organized

Regram keeps its diff from upstream Unigram minimal so upstream merges remain clean:

- Regram code lives in `Telegram/Tau/` (`Core/`, `Database/`, `Themes/`, `UI/`) and partial extensions (`ClientService.Tau.cs`, `Session.Tau.cs`).
- Upstream file edits are limited to single-line hooks marked with `// Regram`.
- Regram strings live in `Telegram/Strings/{en,ru}/TauResources.resw`.
- TDLib adjustments (if needed) live in `Libraries/tdjson/regram.patch`.
- Fast logic unit tests live in `Regram.Tests/` (`387` tests, running in seconds without UWP/XAML).

## Building from Source

Full Windows 11 isolated toolchain instructions are in [docs/regram/SETUP.md](docs/regram/SETUP.md).

1. Install **Visual Studio 2026** (`.NET desktop`, `C++ desktop`, `UWP`, Windows 11 SDK `10.0.26100.0`), CMake, PHP, and Rust (`rustup`).
2. Clone with submodules:
   ```powershell
   git clone --recursive https://github.com/oviron/regram.git
   ```
3. Copy `Telegram\Constants.Secret.cs.template` to `Telegram\Constants.Secret.cs` and insert your `ApiId` and `ApiHash` from [my.telegram.org/apps](https://my.telegram.org/apps).
4. Bootstrap native dependencies (TDLib, `vcpkg`, `wallet-engine`) and build:
   ```powershell
   .\Bootstrap.ps1 -Arch x64 -Target uwp
   .\bin\build.ps1 -SkipNatives
   ```
5. Run unit tests:
   ```powershell
   dotnet test Regram.Tests
   ```

## License

Regram is licensed under the **GNU General Public License v3.0** — see [LICENSE](LICENSE).  
Built on [Unigram](https://github.com/TelegramMessenger/Unigram) by Fela Ameghino and contributors.

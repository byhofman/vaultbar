# Vaultbar

A 1Password-style **Quick Access** search bar for Bitwarden, on Windows, Linux and macOS.

Press **Ctrl+Shift+Space** (macOS: **⌥⌘\\**, or **⌘⇧Space** up to macOS 26) anywhere, type a few letters, and fill or copy a credential
without leaving the app you are in.

![Search on Windows](docs/search-windows.png)

- One self-contained executable per platform. It needs no .NET runtime, no Bitwarden CLI and no browser extension.
- Works on top of the **Bitwarden desktop app**. It reads the encrypted vault the desktop app already keeps on disk, and
  unlocks it with your master password, offline.
- Auto-types into the window you came from, like 1Password's Quick Access and Bitwarden's own browser autofill.

## Install

You need the **Bitwarden desktop app**, logged in once. Vaultbar reads its local data and picks up changes as soon as
the desktop app syncs.

Each one-liner downloads the latest release for your CPU, checks its SHA-256 digest, and installs it for the current user, without admin rights or
prompts. It then turns on start-at-login and starts Vaultbar. Run the same line again to update, or let Vaultbar update
itself (see [Updates](#updates)).

**Windows** (PowerShell)

```powershell
irm https://raw.githubusercontent.com/byhofman/vaultbar/main/install/install.ps1 | iex
```

**Linux** (bash)

```bash
curl -fsSL https://raw.githubusercontent.com/byhofman/vaultbar/main/install/install.sh | bash
```

**macOS** (zsh)

```zsh
curl -fsSL https://raw.githubusercontent.com/byhofman/vaultbar/main/install/install-macos.sh | zsh
```

Then press **Ctrl+Shift+Space** (macOS: **⌥⌘\\**, or **⌘⇧Space** up to macOS 26).

> **Beta, not yet signed.** Vaultbar's Windows builds don't have a code-signing certificate yet, so antivirus can block a
> new one. If Defender stops `vaultbar.exe` (*Access is denied*, or nothing starts), allow it by running this once in
> PowerShell **as administrator**:
>
> ```pwsh
> Add-MpPreference -AttackSurfaceReductionOnlyExclusions "$env:LOCALAPPDATA\Programs\Vaultbar\vaultbar.exe"
> ```
>
> On a work device whose security is managed (Intune), a local exclusion may not count; ask your administrator.

**macOS disk image:** each release also has `vaultbar-osx-arm64.dmg` (Apple Silicon) and `vaultbar-osx-x64.dmg` (Intel).
Drag Vaultbar to Applications. From v0.6.1 the macOS builds are signed with Vaultbar's Developer ID and notarized by
Apple, so a browser download opens without a warning.

| | Windows | Linux | macOS |
| --- | --- | --- | --- |
| Installs to | `%LOCALAPPDATA%\Programs\Vaultbar\vaultbar.exe` | `~/.local/bin/vaultbar` | `/Applications/Vaultbar.app` (or `~/Applications`), CLI link in `~/.local/bin` |
| Also | Start-menu shortcut, adds itself to the user `PATH` | GNOME on Wayland: binds the shortcut | Checks the app is signed by Vaultbar's Developer ID and accepted by Gatekeeper |

**Uninstall**

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/byhofman/vaultbar/main/install/install.ps1))) -Uninstall
```

```bash
curl -fsSL https://raw.githubusercontent.com/byhofman/vaultbar/main/install/install.sh | bash -s -- --uninstall
```

```zsh
curl -fsSL https://raw.githubusercontent.com/byhofman/vaultbar/main/install/install-macos.sh | zsh -s -- --uninstall
```

Uninstalling leaves your settings folder (see Configuration) in place.

**Options:** install a specific release with `-Version v0.1.0` (PowerShell) or `--version v0.1.0` (bash/zsh). To
install from an archive you already downloaded, use `-Archive <file>` or `--archive <file>`, with `-Sha256` / `--sha256`
and the digest from the release page to have it checked. The archives are
`vaultbar-<win|linux|osx>-<x64|arm64>.zip/.tar.gz` on the releases page (plus the `.dmg` for macOS). On macOS, `--dir <folder>` installs somewhere other than `/Applications`. If the installer reports it could not read the release (GitHub allows 60 anonymous lookups an hour per
IP address, which a shared office or VPN address can use up), set `GITHUB_TOKEN` to a GitHub token and run it again.

### Platform notes

- **Linux, X11:** Vaultbar registers Ctrl+Shift+Space itself. Auto-type works out of the box, including characters
  that aren't on your keyboard layout.
- **Linux, Wayland:** apps can't grab global shortcuts or type into other windows. On GNOME the installer binds the
  shortcut for you (`vaultbar shortcut`). On KDE Plasma, add one under System Settings › Keyboard › Shortcuts ›
  Add New › Command: `vaultbar toggle`. For auto-type, install `wtype` (wlroots/KDE) or `ydotool`. Without them,
  Enter copies the password instead.
- **Linux libraries:** Vaultbar needs the standard X11 client libraries (`libX11`, `libXtst`, `libICE`, `libSM`,
  `fontconfig`). Every desktop install has them, and the installer warns if one is missing.
- **macOS:** for auto-type, allow Vaultbar under **System Settings › Privacy & Security › Accessibility**; it asks the
  first time.
- **Bitwarden from the Mac App Store:** its data sits in its app container, which macOS protects. Allow Vaultbar once
  under **System Settings › Privacy & Security › Files & Folders**, at Bitwarden's entry under Vaultbar; macOS does
  not ask. If that switch was on for a version before v0.6.1, it can turn itself off: turn it off and on again, then
  restart Vaultbar.

## Coming from 1Password

Vaultbar keeps 1Password's Quick Access habits: the same copy keys, Enter to fill, Esc to clear. To move your
items, export them from 1Password and import the file into Bitwarden ([Bitwarden's guide](https://bitwarden.com/help/import-from-1password/));
once the Bitwarden desktop app has synced, they show up in Vaultbar.

The keys below are the ones on 1Password's [keyboard shortcuts](https://support.1password.com/keyboard-shortcuts/) page
(checked 2026-11-13).

| 1Password Quick Access | Vaultbar |
| --- | --- |
| Ctrl+Shift+Space opens it (macOS: ⌥⌘\\, or ⇧⌘Space up to macOS 26) | Same, configurable |
| Esc clears the search | Same; a second Esc closes the bar |
| Ctrl+C copies the username, Ctrl+Shift+C the password, Ctrl+Alt+C the one-time code | Same (macOS ⌘C, ⌘⇧C, ⌘⌥C). Bitwarden's Ctrl+U, Ctrl+P and Ctrl+T also work |
| Alt+Enter opens the website and fills it | Alt+Enter or Ctrl+Enter opens the website. Enter types `username ⇥ password` into the app you came from, then copies the one-time code |
| → shows the item's actions | Tab or → shows the item's fields, each one copyable |
| Ctrl+Shift+O opens the item in the app | Opens it in the Bitwarden web vault |
| Ctrl+O opens the item details in a new window | Ctrl+O opens the website; Tab shows the details |

## Keys

| Key | Search list | Item details |
| --- | --- | --- |
| type | search | |
| ↑ ↓ PgUp PgDn | select | select field |
| Enter | logins: **auto-type**; notes: copy; others: details | copy field |
| Shift+Enter | auto-type password only | |
| Ctrl+Enter / Alt+Enter / Ctrl+O | open website | open website (Ctrl+Enter) |
| Ctrl+C | copy username (card number, note, public key) | copy field |
| Ctrl+Shift+C | copy password (card code, private key) | |
| Ctrl+U / Ctrl+P | copy username / password (Bitwarden's keys) | |
| Ctrl+Alt+C / Ctrl+T | copy one-time code | |
| Ctrl+Shift+U | copy website | copy website |
| Ctrl+Shift+O | open in the Bitwarden web vault | open in the Bitwarden web vault |
| Tab / → | details | |
| Space | | reveal hidden field |
| Esc | clear search, then close | back |
| Ctrl+L | lock | lock |
| F1 / Ctrl+/ | keyboard shortcuts | keyboard shortcuts |
| Ctrl+, | settings | settings |

On macOS use ⌘ instead of Ctrl, and ⌥ for Alt. Items with **master password re-prompt** ask for the master password once per opening, as in
Bitwarden (or Windows Hello / Touch ID with `repromptWithQuickUnlock`). On the unlock screen, Ctrl+H (macOS ⌘R) retries Windows Hello or Touch ID.

![Item details](docs/details.png)

## Command line

```
vaultbar              start (if needed) and open the search bar
vaultbar toggle       open/close the search bar of the running instance (for desktop shortcuts)
vaultbar settings     open the bar on its settings page
vaultbar update       look for a newer Vaultbar and offer to install it
vaultbar background   start without opening (used by autostart)
vaultbar lock | quit
vaultbar autostart on|off
vaultbar shortcut     Linux/GNOME: bind the hotkey through GNOME settings
vaultbar report       report an issue (see below)
```

## Updates

Once a day Vaultbar asks GitHub for the latest release. When there is a newer one, the bar's header says so, and
**Settings › Updates**, the tray's **Update to Vaultbar …**, a search for "update" or `vaultbar update` open the update
page with what changed. Enter downloads it and checks it as the installers do before anything is replaced: the SHA-256
digest GitHub keeps for the asset; on macOS Vaultbar's Developer ID and Gatekeeper; on Windows and Linux, which are not
signed yet, the build attestation when GitHub CLI is signed in (`gh auth login`). The new version is put in place of the
old one, which keeps running until you restart it from the update page, or until it next starts. Nothing is installed
without you pressing Enter, and **Check for updates daily** in Settings (`checkForUpdates`) turns the daily check off;
checking by hand still works. Vaultbar has to be able to write where it is installed, which the installers make sure of.

## Reporting an issue

**Report an issue…** in the tray menu, or `vaultbar report`, opens a new issue on
[github.com/byhofman/vaultbar](https://github.com/byhofman/vaultbar/issues/new?template=report.yml) with Vaultbar's
version and your system filled in; the form asks for the steps. It needs a GitHub account. Vaultbar sends nothing
itself: it only opens the page in your browser. Never paste anything from your vault into an issue.

## Configuration

Open **Settings** with Ctrl+, (macOS ⌘,) in the bar or **Settings…** in the tray menu. ↑↓ picks a setting, Enter or
Space changes it, Esc goes back; the hotkey is recorded by pressing it, and the Bitwarden data file is chosen with a
file picker (Backspace goes back to finding it by itself). The search box stays above the settings while the vault is
unlocked: ↑ from the first setting, or Backspace, goes back into it, and editing the search shows its results again, so
you can go straight on to the next search. Each change is checked, saved and applied straight away:
a hotkey that cannot be registered or has no Ctrl, Alt/Option or Cmd/Win is refused, and numbers must be within the
limits below. Changing the data file locks the vault.

The settings live in `config.json`, in `%APPDATA%\vaultbar` (Windows), `~/.config/vaultbar` (Linux) or
`~/Library/Application Support/vaultbar` (macOS). It is created on first start. Restart Vaultbar after editing it by
hand, or use Settings.

| Setting | Default | |
| --- | --- | --- |
| `hotkey` | `Ctrl+Shift+Space`; macOS `Cmd+Option+Backslash`, or `Cmd+Shift+Space` up to macOS 26 | Modifiers `Ctrl`, `Shift`, `Alt`/`Option`, `Win`/`Super`/`Cmd` + `A`–`Z`, `0`–`9`, `F1`–`F24` (macOS `F1`–`F20`), `Space`, `Backslash`. From macOS 27, ⌘⇧Space opens Visual Intelligence: Vaultbar moves a `Cmd+Shift+Space` it set itself to `Cmd+Option+Backslash` once, and says so. To keep ⌘⇧Space, turn off *Ask Siri about active window* under System Settings › Keyboard › Keyboard Shortcuts › Screenshots and set it back in Settings |
| `lockAfterMinutes` | `null` | Idle lock in minutes (up to 1440), counted while the bar is open too; `0` turns every automatic lock off, the Bitwarden timeout included. `null` follows the Bitwarden desktop vault timeout: minutes as set, "Immediately" locks when the bar closes, "On system idle" after 5 minutes without input, "On system lock" and "On sleep" lock then (both also after 15 idle minutes); "On restart" and "Never" lock after 15 idle minutes |
| `lockOnSystemLock` | `true` | Lock when the session locks or the machine sleeps |
| `clipboardClearSeconds` | `30` | `0` disables clearing; up to 600 |
| `keepSearchSeconds` | `60` | Reopening the bar within this many seconds restores the last search, selected so typing replaces it, for copying a username and then a password without searching again. `0` turns it off; up to 600. Only the search text is kept, in memory, and locking forgets it |
| `autotypeSequence` | `{USERNAME}{TAB}{PASSWORD}` | Tokens: `{USERNAME}` `{PASSWORD}` `{TOTP}` `{TAB}` `{ENTER}` `{DELAY:ms}`. Without a username, the following `{TAB}` is skipped. Settings refuses an unknown token, which would be typed out literally |
| `copyTotpAfterFill` | `true` | Copy the one-time code after auto-type, ready to paste on the next screen |
| `hideAfterCopy` | `true` | Close the bar after copying |
| `showFavicons` | `true` | Website icons from Bitwarden's icon service (also honours the desktop app's setting) |
| `dataPath` | `null` | Path to the desktop app's `data.json` if it is not in the standard place |
| `checkForUpdates` | `true` | Ask GitHub once a day whether a newer Vaultbar is released (see [Updates](#updates)); installing it is always your choice |
| `hideFromScreenCapture` | `true` | Keep the search bar out of screenshots, recordings and screen sharing (Windows, macOS) |
| `windowsHello` | `true` | Offer Windows Hello unlock after a master-password unlock. Off, Vaultbar never asks for it. Whether it is set up for the signed-in account is the *Unlock with Windows Hello* switch in Settings and the tray menu, which both turn it on and off; off forgets the key at once |
| `touchId` | `true` | The same for Touch ID on macOS |
| `repromptWithQuickUnlock` | `false` | Let Windows Hello or Touch ID confirm items with master password re-prompt, instead of the master password |
| `quickUnlockAcrossRestarts` | `false` | Keep the Windows Hello / Touch ID unlock across restarts and reboots instead of asking for the master password once per run. Turned on, the key is stored at the next Windows Hello / Touch ID unlock; turned off, the stored key is removed at once |
| `quickUnlockMaxAgeDays` | `14` | How many days (1–365) after the last master-password unlock Windows Hello / Touch ID still unlocks, stored key or not |

## How it works and security

- The Bitwarden desktop app keeps your vault on disk **encrypted** (`data.json` in its app-data folder; snap, flatpak
  and Mac App Store locations are detected too). Vaultbar derives your master key from your master password with the
  account's KDF (PBKDF2-SHA256 or Argon2id). It then unwraps the user key (HKDF-stretched master key, AES-256-CBC +
  HMAC-SHA256) and decrypts organisation and per-item keys. Accounts on Bitwarden's newer "v2" format (COSE keys with
  XChaCha20-Poly1305 or XAES-256-GCM) work too. This is the same scheme the official clients use.
- It never talks to the Bitwarden server and never writes to the vault. Its only network traffic is favicons and the
  update check against GitHub's releases ([Updates](#updates)), both of which you can turn off. Favicons come from
  Bitwarden's icon service or your self-hosted server, never another host named in `data.json`. Host names that only exist on a local network (IP addresses, `localhost`, `.local`, `.lan`,
  `.internal`, `.corp`, names without a dot) are never sent to the icon service.
  The update check sends nothing but the request for the latest release; nothing from the vault is in it. A test
  ([NetworkTests](tests/Vaultbar.Tests/NetworkTests.cs)) fails if any other code could reach the network.
- Names, usernames and websites are decrypted for search. **Passwords, codes, notes and hidden fields stay encrypted in
  memory** until you copy, fill or reveal them. Keys sit in memory the garbage collector never moves and the system
  does not page out, and locking zeroes them; Vaultbar is excluded from crash dumps. A hibernation file, or a debugger
  running as you while the vault is open, can still see them, as with Bitwarden's own apps.
- Locks on idle timeout, `vaultbar lock`, Ctrl+L, the tray menu, and on session lock or sleep (Linux: the desktop's
  screen locker over D-Bus, `loginctl lock-session` and suspend). Locking also lets go of every item the bar was showing.
- Re-prompt items require the master password again (Windows Hello or Touch ID only with `repromptWithQuickUnlock`). A password only counts if it unwraps the key the
  vault is unlocked with.
- **Quick unlock lasts until Vaultbar quits.** While it runs, locking keeps the vault's user key in memory, sealed
  under a random key held next to it, and Windows Hello or Touch ID opens it again; a memory dump taken while locked
  could recover it, as with Bitwarden's own in-memory biometric unlock. After a restart or a reboot, and at the latest
  `quickUnlockMaxAgeDays` after the last one, the master password is needed again. With `quickUnlockAcrossRestarts` on, the user key is also kept on disk,
  encrypted with a key only the device can derive, for `quickUnlockMaxAgeDays` (14) after the last master-password
  unlock. Signing out of an account in the desktop app, or removing the app's data, removes its quick unlock.
- **Windows Hello:** after the first master-password unlock Vaultbar creates its own Windows Hello key. Its signature
  over a random challenge must reproduce a verifier bound to the account and the user key, and with persistence on it
  derives the AES-256-GCM key for the copy on disk (`%LOCALAPPDATA%\vaultbar\quick-unlock.dat`, wrapped once more
  with DPAPI). Unlocking needs your face, fingerprint or PIN; if the device key or the stored key no longer matches the
  vault, Vaultbar deletes the enrollment and asks for the master password.
- **Touch ID:** after the first master-password unlock Vaultbar creates a key in the Secure Enclave that only works after
  Touch ID for the fingers enrolled at that moment. A key agreement with it does what the Windows Hello signature does
  (`~/Library/Caches/vaultbar`, readable only by you). No Keychain item is created. Adding or removing a finger voids
  the key, and Vaultbar then asks for the master password and offers to set it up again.
- **Same-user programs:** another program running as you can use the Touch ID key file, or open the Windows Hello
  key, and raise a real prompt for it. It still cannot open the vault without your touch or PIN. Once the Touch ID key
  moves into the keychain (#68), only Vaultbar can use it.
- Copied secrets are also cleared when Vaultbar locks, quits or crashes, even with `clipboardClearSeconds` at `0`.
  Copies stay out of clipboard history and off other devices where the system allows it: on Windows they skip clipboard history and cloud clipboard, on macOS they stay off
  Universal Clipboard and carry the concealed and transient markers clipboard managers honour, on KDE the password hint.
  The search bar is hidden from screen capture.
- In a browser, suggestions and auto-type go by the page's address, matched with Bitwarden's URI rules (base domain,
  host, starts with, exact, regular expression, never; your default match setting and equivalent domains), never by
  the window title, which the page writes itself. Vaultbar reads the address from the browser's accessibility tree (on
  macOS this needs the Accessibility permission auto-type already uses). When the address cannot be read, or is not one
  of the item's websites, Enter shows the host and fills only on a second Enter. Other apps are matched by their title.
- Auto-type checks before every keystroke that the window it is typing into still has focus, and stops the moment
  another window takes it (Windows, macOS, Linux X11; Wayland does not let apps see focus). It never types into the
  taskbar, desktop or Start.
- Opening a website only ever opens `http`/`https` addresses, for items and for the web vault setting alike.
- The KDF settings in `data.json` are checked against Bitwarden's own bounds before they are used.
- The single-instance channel is a named pipe (Windows) or a Unix socket in a folder only you can open, and both ends
  refuse a peer running as another user. It only carries commands (show/toggle/lock/quit), never secrets.
- Vaultbar's settings and cache folders are readable by you only. Website icons are kept in memory, not on disk, so the
  disk does not list the sites you have accounts on.
- Nothing secret is logged. The log (`vaultbar.log` in the cache folder) records errors as exception types and codes,
  never messages, names or values.
- The installers check every download against the SHA-256 digest GitHub records for the release asset and refuse a
  mismatch. That proves the file is the one in the release, not who built it. On macOS, releases from v0.6.1 are signed
  and notarized, and the installer refuses one not signed by Vaultbar's Developer ID or not accepted by Gatekeeper.
  Windows releases are not signed yet, and its installer says so ("Unsigned build"). For an unsigned build, with GitHub
  CLI signed in, the installers also check the build attestation (that the file came from this repository's release
  workflow at that tag) and refuse one that does not verify; releases before v0.4.0 have none. Once Windows releases are signed, its installer refuses anything without Vaultbar's Authenticode subject
  and stops clearing the mark of the web.
  To check a file yourself: `gh attestation verify <file> --repo byhofman/vaultbar`.

## Limitations

- **Requires the Bitwarden desktop app.** Changes made in the browser extension show up once the desktop app has synced.
- **No Linux biometrics yet.** Windows Hello and Touch ID are Vaultbar's own (see above); the desktop app's biometric
  unlock is bound to that app and cannot be shared.
- Screen-capture hiding is not available on Linux.
- Auto-type sends keystrokes as a keyboard does, so an app running as you that watches the keyboard sees them, as it
  would see your typing. When auto-type cannot run, Vaultbar does not copy the password by itself; it shows the copy key.
- Firefox on macOS does not give Vaultbar a page address it can trust, so it gets no suggestions and every fill into it
  asks for a second Enter. Firefox on Windows works.
- Linux: browser addresses are not read yet, so a browser gets no suggestions and every fill into it asks for a second Enter.
- Linux, Wayland: auto-type cannot check which window has focus, so it types into whatever has it after the bar closes.
- Accounts without a master password (SSO with trusted devices or key connector) are not supported.
- Organisation items are tested against a synthetic vault and the Bitwarden SDK's RSA test vectors, not yet against a real organisation vault. Items of provider-managed organisations are not decrypted; they count as failed and the rest of the vault opens.
- Archived and deleted items are not shown.
- Windows: auto-type cannot type into apps running as administrator unless Vaultbar does too (UIPI).
- macOS: tested on Apple Silicon with a synthetic vault. Typing into another app, the physical hotkey press, a real click on the menu bar icon and a real screen lock still need a manual check (#67).
- macOS: another app using the same hotkey is not detected; the system lets both register it.

## Build and test

Requires the .NET 10 SDK.

```powershell
./build.ps1                       # all platforms into ./dist (zip / tar.gz, macOS as Vaultbar.app)
./build.ps1 -Runtime win-x64      # one platform
```

macOS builds need a Mac, for the Touch ID library; `packaging/macos/package.sh` makes the dmg. Pushing a `v*` tag builds all
platforms on GitHub Actions and publishes them as a release (`.github/workflows/release.yml`). With the `APPLE_*` repository
secrets set, the release is signed and notarized.

```powershell
dotnet test                       # unit + vault round-trip tests
./tests/e2e-linux/run.ps1         # Linux/X11 end-to-end in an Ubuntu container (hotkey, unlock, auto-type, copy, session lock, CLI); -DockerContext <name> picks a Docker context
docker run --rm -v ${PWD}:/w $(cat tests/linux-image) bash /w/tests/install-test.sh   # installer checksum/install/update/uninstall (after ./build.ps1)
tests/e2e-macos/run.sh            # macOS end-to-end on the real backend: focus, keys, copy, locking, tray (no Accessibility needed)
tests/install-test-macos.sh dist/vaultbar-osx-arm64.tar.gz   # macOS installer install/update/uninstall (after ./build.ps1)
```

The tests build a synthetic, Bitwarden-shaped encrypted vault (`tests/Vaultbar.Tests/VaultFixture.cs`). They never touch
a real one, and the macOS scripts run in a throwaway `HOME`.

## License

MIT, see [LICENSE](LICENSE). Vaultbar is an independent project, not affiliated with or endorsed by Bitwarden Inc. or 1Password.

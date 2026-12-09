# Flarial Launcher for macOS

This repo is a fork of [flarialmc/linux](https://github.com/flarialmc/linux) (remote `upstream`). The goal is the same launcher on
macOS (Apple Silicon first): run the Windows GDK build of Minecraft Bedrock under Wine and inject the Flarial client.

## Runtime

The launcher requires Apple Silicon, Rosetta 2 and macOS 15 or later. It downloads the pinned Blockintosh 0.7.0 build 84 archive and verifies its SHA-256 before extracting the Rosetta Wine 11.22 runtime, Mullion and WineGDK components. It uses Mullion's Direct3D 12 renderer and Wine's built-in GameInput with the redistributable from the game package. The launcher updates an existing Wine prefix in place.

The launcher downloads Minecraft with `xodus-cli` from [flarialmc/xodus](https://github.com/flarialmc/xodus). It uses the player's Microsoft Store license and downloads the package from Microsoft's Xbox CDN. On launch, the wrapper mirrors the game into a private RAM disk and stages the files decrypted by Xodus there. The Xbox account in the launcher supplies WineGDK with a refresh token and a pre-authentication session.

## Releases

A `release:` commit on `main` runs `.github/workflows/macos.yml`. The workflow bumps `version.txt`, builds and signs `Flarial.app`, and submits it to Apple. The signed app and submission ID wait on a draft release while Apple processes the submission. After Apple accepts it, `macos-publish.yml` staples the app, signs and notarizes the DMG, signs the update archive, and commits the DMG, archive, signature and manifest to `flarialmc/newcdn` under `launcher/macos/`. The CDN upload publishes those artifacts to cdn.flarial.xyz.

The app reads `Flarial.Launcher.macOS15.json`, verifies size, SHA-256, signature and bundled version, moves the old bundle to `~/Library/Application Support/Flarial/macOS/launcher/previous`, and puts the new one in its place. An update that never reaches "Ready!" rolls back on the next start. The updater needs a writable `Flarial.app`, such as one installed in Applications. The previous `Flarial.Launcher.macOS.json` feed stays on the last macOS 14 release. Existing users on macOS 15 or later install the new `Flarial.dmg` once to switch to the new feed.

Signing: CI signs with the Developer ID certificate (secrets `MACOS_CERT_P12`, `MACOS_CERT_PASSWORD`) with the hardened runtime
(`packaging/macos/Flarial.entitlements`: JIT, unsigned executable memory, library validation off for the native libraries), then
notarizes and staples both the app and the DMG with an App Store Connect API key (`NOTARY_KEY_P8`, `NOTARY_KEY_ID`, `NOTARY_ISSUER_ID`).
The app is published single-file so `Contents/MacOS` holds only code (the bundle signature requires it); `version.txt` is in
`Contents/Resources`. Local builds without `MACOS_SIGN_IDENTITY` are signed ad hoc. Controllers do not work yet (the GameInput service crashes under
Wine); keyboard and mouse do.

## What carries over unchanged

| Piece | Why it works on macOS |
|---|---|
| `Flarial.Launcher` (Avalonia UI) | Avalonia is cross-platform. Swap `Avalonia.X11` + `SkiaSharp.NativeAssets.Linux` for `Avalonia.Native` + `SkiaSharp.NativeAssets.macOS`. |
| `Flarial.Runtime` (OAuth, DLL download, versions, settings) | Pure .NET, already talks to the OS only through `Platform/Platform.cs`. |
| `injector.exe`, `flarial_bcrypt_shim.dll`, `flarial_vault.dll` | Windows binaries that run inside Wine. Same on macOS. |
| Xbox device-code auth (`Xbox/`) | Plain HTTPS. |
| Prefix registry edits (`HiveEdit`), account payload | File and Wine-level operations. |

## What was replaced

`src/Flarial.Runtime.Mac` compiles the OS-neutral sources of `Flarial.Runtime.Linux` unchanged and swaps out the Linux-specific files
(see the `Exclude` list in its csproj). The public type names stay the same, so the launcher UI is shared. `src/Directory.Build.props`
selects the Mac backend when building on macOS (`FlarialMac=true`, define `MACOS`).

| Linux piece | macOS replacement | State |
|---|---|---|
| GDK-Proton + vkd3d-proton, WineGDK | Blockintosh Wine 11.22, WineGDK and Mullion Direct3D 12 | |
| `umu-run` + Steam Linux Runtime | Dropped; `wine64` runs directly | Done |
| `WINEGDK_PREAUTH_DEVICE` / registry refresh token | Same WineGDK session handoff. Existing tokens from the old shim can migrate through `Prefix/XgrAuthBridge.cs`. | |
| `xodus-cli` (BedrockOnLinux Linux build) | arm64 build of flarialmc/xodus `flarial-macos`, file keyring | Built |
| memfd + `WINE_DLL_FILE_MAP` staging | RAM-disk mirror of the game folder (`Resources/launch-wrapper.sh`) | Written, not yet verified |
| `/proc` scanning | `KERN_PROCARGS2` + `proc_listallpids`. macOS hides other processes' environment, so prefix processes are the ones running our engine's Wine, xodus-cli or the wrapper (`Launch/ProcScan.cs`) | Self-test passes |
| `/proc/pid/maps` module check | libproc region scan plus the last successful injection (`InjectorCore.cs`, `#if MACOS`) | Written |
| `xprop` window check | `CGWindowListCopyWindowInfo` owner pid (`Launch/GameWatch.cs`) | Self-test passes |
| `secret-tool` | Keychain via Security.framework (`MacCredentialStore.cs`) | Written |
| `xdg-open`, zenity, `setsid`, util-linux `script` | `open`, osascript alert, plain spawn, BSD `script` | Done |
| `~/.local/share/Flarial/Linux` | `~/Library/Application Support/Flarial/macOS` | Done |
| distro packages check | Rosetta 2 check and install via the admin prompt (`SystemDependencies.cs`) | Self-test passes |
| `install.sh` / AUR / self-updater | `Flarial.app` in `Flarial.dmg` from cdn.flarial.xyz/launcher/macos; the app swaps itself in place (`Update/LauncherUpdater.cs`) | Self-test passes |

Self-tests (use a scratch HOME. `FLARIAL_MAC_SEED_ENGINE` can point to a Blockintosh backend directory containing `runtime/wine` and `artifacts`):
`--selftest-dependencies`, `--selftest-procscan`, `--selftest-engine`, `--selftest-prefix` (`FLARIAL_GAME_DIR=<unpacked game>` also
installs GameInput), `--selftest-payload`, `--selftest-import`.

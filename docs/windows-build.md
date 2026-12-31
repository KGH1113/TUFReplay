# Build and install TUFReplay on Windows

Use **Git Bash on 64-bit Windows** for the `rewrite/rust-capture` branch. These instructions also work in an MSYS2 MINGW64 shell with the Windows tools on `PATH`. Run commands from the repository root, one line at a time.

**For an existing setup**, close ADOFAI, open Git Bash in your checkout, and run these commands. The final command rebuilds the Rust helper and installs the mod.

```bash
git switch rewrite/rust-capture
git pull --ff-only
bun install --frozen-lockfile
./scripts/run.sh build
```

For a first build, follow the steps below. If you already ran `capture-build` successfully, you can skip [the standalone helper build](#5-test-the-rust-helper).

## 1. Install the game and Unity Mod Manager

1. Install **A Dance of Fire and Ice** through Steam. Launch it once, then exit. In the Steam library, right-click the game and choose **Manage → Browse local files**. Keep this folder open.
2. Download [Unity Mod Manager (UMM)](https://www.nexusmods.com/site/mods/21). Extract the archive to a separate folder and run `UnityModManager.exe`.
3. On the **Install** tab, select **A Dance of Fire and Ice** and point UMM to the game folder containing the executable. If asked for an installation method, choose **Assembly** as shown in the [ADOFAI installation guide](https://github.com/CrackThrough/ADOFAI-Mod-Installation-Guide/blob/main/eng/use-1.md). Click **Install**.
4. Open the game's `*_Data/Managed/UnityModManager` folder and confirm it contains `UnityModManager.dll`. The C# build references this DLL and the game's managed assemblies. You don't need to install a TUFReplay release ZIP first.

Keep the game closed while installing the mod. The build replaces the existing `Mods/TUFReplay/Runtime` directory, including previous versions. Back up any local build you want to keep.

## 2. Set up the build tools

Install [Git for Windows](https://git-scm.com/install/windows) with Git Bash. Launch **Git Bash** from Start or use **Open Git Bash Here** in File Explorer. `uname -s` should start with `MINGW` or `MSYS`, for example `MINGW64_NT-…`. The scripts use Git Bash's `cygpath`, standard shell tools, and either `shasum` or `sha256sum`.

When a step says to add a folder to `PATH`, search for **Edit environment variables for your account** in Windows, select **Path → Edit → New**, and add the folder containing the executable. Keep the existing entries. Reopen Git Bash after installations or changes to `PATH`.

### Rust capture helper

1. Follow [Microsoft's Rust setup for Windows](https://learn.microsoft.com/en-us/windows/dev-environment/rust/setup). Install the Visual Studio C++ Build Tools with **Desktop development with C++**, the MSVC x64 tools, and a Windows SDK. If Visual Studio is installed, use **Modify** in Visual Studio Installer to add the workload.
2. Download and run [rustup-init.exe](https://rustup.rs/). Choose stable Rust for `x86_64-pc-windows-msvc`. Git Bash's MINGW64 prompt describes the shell. Rust still uses MSVC. If you already have rustup, select this toolchain with `rustup default stable-x86_64-pc-windows-msvc`.
3. Install [FFmpeg for Windows](https://ffmpeg.org/download.html). For example, extract the [Gyan release essentials ZIP](https://www.gyan.dev/ffmpeg/builds/) and add its `bin` directory to `PATH`. The video tests invoke `ffmpeg.exe` with the `libx264` encoder.

### C# mod and Windows native DLL

| Tool | Installation |
| --- | --- |
| .NET SDK | Install Microsoft's [SDK 10.0.203 for Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/thank-you/sdk-10.0.203-windows-x64-installer). [global.json](../global.json) disables roll-forward. A runtime alone or a different SDK version cannot satisfy the pin. Multiple SDKs can coexist. |
| Python 3 | Run a [Windows x64 Python 3 installer](https://www.python.org/downloads/windows/) and enable **Add python.exe to PATH** if offered. The scripts try `python3` then `python` and check that the interpreter runs Python 3. |
| Bun | Download `bun-windows-x64.zip` from [Bun 1.3.11](https://github.com/oven-sh/bun/releases/tag/bun-v1.3.11), the version in [package.json](../package.json). Extract it, add the folder containing `bun.exe` to Path, and reopen Git Bash. This works without Node.js or npm. |
| Node.js (optional) | The IPC generator uses `node` when available and runs under Bun otherwise. If you use [Node.js](https://nodejs.org/en/download), install version 22 or newer. |
| Zig | For a complete local install, extract the Windows x86_64 ZIP from [Zig downloads](https://ziglang.org/download/) and add the folder containing `zig.exe` to `PATH`. Keep the adjacent `lib` directory. [CI](../.github/workflows/ci.yml) uses Zig 0.17.0. Zig builds `TUFReplayNative.dll` for the keyboard hook, audio endpoint queries, and camera relay. The Rust helper builds independently. |

## 3. Get the branch and check the tools

For a new checkout, start in a writable folder under your user account. The clone command disables automatic CRLF conversion for this repository only. [The checkout rules](../.gitattributes) also require LF for scripts and generated IPC files.

```bash
git clone --config core.autocrlf=false --branch rewrite/rust-capture https://github.com/KGH1113/TUFReplay.git
cd TUFReplay
git branch --show-current
bun install --frozen-lockfile
```

For an existing checkout, use the update commands at the top through `bun install --frozen-lockfile`. This installs the versions in `bun.lock`, including the local IPC generator. If the generator is missing on a fresh clone, `build` runs the same install automatically. Keep development dependencies enabled.

Run the following from the folder containing `global.json` and `scripts/`.

```bash
rustc -vV
cargo --version
ffmpeg -hide_banner -encoders | grep -w libx264
dotnet --list-sdks
dotnet --version
python3 --version || python --version
bun --version
zig version
```

Check for `host: x86_64-pc-windows-msvc`, a `libx264` line, `10.0.203` from `dotnet --version`, and Python 3. A missing `python3` is fine when `python` works. The first build also needs network access for Cargo and NuGet packages.

## 4. Check the game and build paths

**The default Steam install needs no `.env` file.** The scripts load `.env` in the repository root as Bash. Assignments there override inherited variables. If you copied an older macOS example, comment out the `ADOFAI_DIR` and `DOTNET_ROOT` lines pointing at `$HOME/Library` or `$HOME/.dotnet`.

For another Steam library, create `.env` with `cp -n .env.example .env` and open it with `notepad.exe .env`. Set just the paths you need. Use quotes, forward slashes, and LF line endings. For example, a game on drive D needs only this line in `.env`.

```bash
ADOFAI_DIR="D:/SteamLibrary/steamapps/common/A Dance of Fire and Ice"
```

| Variable | Windows default or behavior |
| --- | --- |
| `ADOFAI_DIR` | `C:/Program Files (x86)/Steam/steamapps/common/A Dance of Fire and Ice` |
| `ADOFAI_MANAGED` | `$ADOFAI_DIR/A Dance of Fire and Ice_Data/Managed`, then the first existing `*_Data/Managed` below the game folder. Set it explicitly if multiple folders match. |
| `UNITY_MOD_MANAGER_DLL` | `$ADOFAI_MANAGED/UnityModManager/UnityModManager.dll` |
| `ADOFAI_MODS_DIR` | `$ADOFAI_DIR/Mods` |
| `TUFREPLAY_INSTALL_DIR` | `$ADOFAI_MODS_DIR/TUFReplay`. Give the full mod folder, including `TUFReplay`. |
| `DOTNET_EXE`, `DOTNET_ROOT` | An explicit `DOTNET_EXE` wins, then `$DOTNET_ROOT/dotnet.exe` if a root is set, then `dotnet` or `dotnet.exe` on `PATH`. |
| `NUGET_PACKAGES`, `SQLITE_NATIVE_LIBRARY` | The build looks for the restored SourceGear `win-x64` copy of `e_sqlite3.dll` in `NUGET_PACKAGES` or `$USERPROFILE/.nuget/packages`, falling back to `$HOME/.nuget/packages`. Override with the full path to `e_sqlite3.dll` if necessary. |
| `ADOFAI_IPC_BUNDLE` | `vendor/adofai-ipc-runtime` in the checkout. The verified bundle ships with the repo. |
| `TUFREPLAY_BUILD_FLAVOR`, `TUFREPLAY_BUILD_VERSION` | Leave these unset for a local build. The default flavor is `standard` and the version comes from the mod's `Info.json`. |

To check the resolved paths and the UMM file without changing your terminal's environment, run these lines separately.

```bash
(source scripts/lib/context.sh && printf '%s\n' "$DOTNET_EXE" "$ADOFAI_MANAGED" "$UNITY_MOD_MANAGER_DLL" "$TUFREPLAY_INSTALL_PATH")
(source scripts/lib/context.sh && ls "$ADOFAI_MANAGED/Assembly-CSharp.dll" "$UNITY_MOD_MANAGER_DLL")
```

`TUFREPLAY_INSTALL_PATH` is the resolved destination. Set `TUFREPLAY_INSTALL_DIR` to change it. The scripts use `cygpath` for paths passed to MSBuild, including paths with spaces. Leave MSYS argument conversion at its normal settings.

## 5. Test the Rust helper

```bash
./scripts/run.sh capture-build
```

The script enters `native/capture`, runs `cargo test --locked --release` and `cargo build --locked --release`, then copies `native/capture/target/release/tuf-capture.exe` to `build/capture/windows/tuf-capture.exe`. This step leaves the game folder alone.

```bash
./build/capture/windows/tuf-capture.exe --devices
```

Look for output such as `audio: Ok(1), cameras: Ok(1)`. `Ok(0)` means no device of that kind was found. Check for `Err(...)` in the text even if the command exits successfully. Launching the helper with no arguments gives `missing launch argument` because the mod normally supplies connection details.

**Optional hardware test.** The following command opens the default microphone and an available camera for about five seconds, checks the recorded media, then removes its temporary files. Use `python3` in place of `python` if needed. Append `--audio-only` or `--camera-only` to test one device.

```bash
python scripts/tests/capture-devices.py build/capture/windows/tuf-capture.exe --use-devices
```

Check the reported device counts and look for `temporary files removed True`. A run reporting `cameras 0` can still pass the microphone test. If a device is missing, check Windows **Settings → Privacy & security → Microphone** or **Camera** and the access setting for desktop apps.

## 6. Build and install the mod

Close ADOFAI, then run the full workflow.

```bash
./scripts/run.sh build
```

1. Validates the SDK command, game references, metadata and bundled IPC checksums. Checks the generated IPC files using Node.js if available or Bun if `node` is missing.
2. Runs `capture-build` again. For ordinary rebuilds, `build` alone is enough.
3. If Zig is available, builds the x64 Windows native DLL and smoke-test programs. If `llvm-objdump` or `objdump` is available, it checks the DLL's architecture, exports and dependencies. The local Windows workflow skips the Linux library and Unix host tests.
4. Builds the C# launcher, update engine and mod in Debug mode, then checks all three assemblies for Unity/Mono compatibility. The C# test suite currently uses a macOS-only native setup and is skipped on Windows.
5. Installs the launcher, versioned runtime, assets, dependencies, SQLite, IPC files and helper. It copies `TUFReplayNative.dll` if present. Look for `Installed to …` and `done: Install mod`.

Use `./scripts/run.sh mod-check` for the same build without installation. `./scripts/run.sh check` checks shell syntax and runs ShellCheck when available. It does not build the mod.

| Output relative to the repository root | Optional directory override |
| --- | --- |
| `build/capture/windows/tuf-capture.exe` | Fixed staging path |
| `build/windows-native/TUFReplayNative.dll` | `TUFREPLAY_WIN_NATIVE_BUILD_DIR` |
| `build/TUFReplay.Bootstrap/TUFReplay.SdkLauncher.dll` | `TUFREPLAY_BOOTSTRAP_BUILD_DIR` |
| `build/TUFReplay.UpdateEngine/TUFReplay.UpdateEngine.dll` | `TUFREPLAY_UPDATE_ENGINE_BUILD_DIR` |
| `build/TUFReplay/TUFReplay.dll` | `TUFREPLAY_BUILD_DIR` |

## 7. Verify the installed copy

Under `Mods/TUFReplay`, `Info.json` points UMM to `Runtime/launchers/<version>/TUFReplay.SdkLauncher.dll`. `Runtime/state.json` names the active version. By default it comes from [the mod's Info.json](../src/TUFReplay/Info.json). The runtime lives in `Runtime/versions/<version>`. Both the mod root and the versioned runtime include the bundled IPC files.

Run these lines in the same Git Bash window. They also work with a custom install location.

```bash
mod="$(source scripts/lib/context.sh && printf '%s' "$TUFREPLAY_INSTALL_PATH")"
cat "$mod/Runtime/state.json"
current="$(awk -F'"' '/"Current"/ {print $4}' "$mod/Runtime/state.json")"
runtime="$mod/Runtime/versions/$current"
ls "$mod/Info.json" "$mod/Runtime/launchers/$current/TUFReplay.SdkLauncher.dll"
ls "$runtime/TUFReplay.dll" "$runtime/TUFReplay.UpdateEngine.dll" "$runtime/e_sqlite3.dll"
ls "$runtime/Helpers/windows/tuf-capture.exe" "$runtime/TUFReplayNative.dll"
```

Start ADOFAI and check that UMM shows **TUFReplay** loaded and enabled. Open the web companion from the mod's settings, play a short custom level and check that the run appears. To test capture, enable the microphone or camera and replay a short recording. The web companion may request a separate FFmpeg download for the game's managed installation even when the build already finds FFmpeg on `PATH`.

## Troubleshooting

### A window flashes and closes, or pasted commands look wrong

- Double-clicking a `.sh` file opens a short-lived shell. Open Git Bash in the checkout, confirm `ls scripts/run.sh` succeeds, then type `./scripts/run.sh build` there. The error stays visible.
- If Ctrl+V leaves `^[[200~`, `^[[201~`, or extra commands at the prompt, press **Ctrl+C** to cancel. Use the terminal's **Paste** menu or **Shift+Insert** and paste **one line at a time**. Leave out prompt characters and Markdown fences. If the bracketed paste markers persist, reopen Git Bash and type the command by hand.
- If Bash reports `bash\r`, `$'\r'`, or the bundled manifest checksum fails, check `git ls-files --eol scripts/run.sh vendor/adofai-ipc-runtime/ipc/manifest.json`. The working files should show `w/lf`. If they show `w/crlf`, preserve your local changes and use the clone command in step 3 in another directory.

### LF checkout for seven out-of-date IPC files

If **Verify bundled IPC v2** passes the checksums but reports all seven generated files out of date, check their line endings. A clone made before `.gitattributes` was added can retain CRLF on disk after a pull. Git can still report a clean tree because it normalizes line endings, while the generator compares the files exactly.

From the repository root, check both directories, including their hidden `.adofai-ipc.generated.json` files.

```bash
git ls-files --eol -- web/vendor/tuf-replay-ipc src/TUFReplay/Shared/Ipc/Generated
git status --short -- web/vendor/tuf-replay-ipc src/TUFReplay/Shared/Ipc/Generated
```

Look for `i/lf` with `w/crlf` or `w/mixed` and `attr/text eol=lf`. If all rows already show `w/lf`, investigate the generated content instead. If the status command lists changes, save and review them before continuing.

For a clean checkout with CRLF, move the two folders into a temporary backup so Git has to recreate the files. Changing `core.autocrlf` or running `git restore` alone can leave existing files untouched. Run one line at a time in the same Git Bash window. Stop if any command fails.

```bash
backup="$(mktemp -d)"
echo "$backup"
mv web/vendor/tuf-replay-ipc "$backup"
mv src/TUFReplay/Shared/Ipc/Generated "$backup"
git restore --worktree -- web/vendor/tuf-replay-ipc src/TUFReplay/Shared/Ipc/Generated
git ls-files --eol -- web/vendor/tuf-replay-ipc src/TUFReplay/Shared/Ipc/Generated
./scripts/run.sh ipc-check
```

All seven files should now show `w/lf`, and the generator should report `0 file(s) need updating`. Close ADOFAI and rerun `./scripts/run.sh build`. If the check still fails with LF files, review the contract and generated changes. The build leaves those files untouched.

### Git Bash cannot find dotnet, or the SDK version is wrong

Try the standard installation directly. If it works, add `C:\Program Files\dotnet` to your Windows user Path and reopen Git Bash. For the current shell only, use the `export` line below.

```bash
"/c/Program Files/dotnet/dotnet.exe" --list-sdks
export PATH="/c/Program Files/dotnet:$PATH"
type -a dotnet
dotnet --version
```

If `10.0.203` is missing, install the pinned x64 SDK from step 2. If the shell finds the correct SDK but the build uses a different one, check `DOTNET_ROOT` and `DOTNET_EXE` in the environment and `.env`. To choose an executable explicitly, set `DOTNET_EXE="C:/Program Files/dotnet/dotnet.exe"` in `.env`.

### Python, FFmpeg, Rust or IPC checks fail

- **`python3` is missing or opens the Store.** Try `python -c "import sys; print(sys.executable, sys.version)"`. A working Python 3 under either command is enough. If neither works, install Python 3, put its directory on Path and reopen Git Bash.
- **`link.exe` or Windows libraries are missing.** Check the MSVC host in `rustc -vV` and the C++ workload and Windows SDK in Visual Studio Installer. Zig does not replace the MSVC tools for this Rust build.
- **FFmpeg fails during Cargo tests.** Check `type -a ffmpeg` and repeat the `libx264` check in step 3. Put the intended FFmpeg `bin` folder first on Path.
- **`node: command not found` at Verify bundled IPC v2.** Update this branch with `git pull --ff-only`. Check `bun --version` in Git Bash. Bun alone can run the check.
- **Missing IPC generator or `@adofai-ipc/typespec`.** Run `bun install --frozen-lockfile` from the repository root, then `./scripts/run.sh ipc-check`. Expect `0 file(s) need updating`. A standalone `capture-build` skips IPC verification.

### The build skipped Zig or the install is incomplete

- **`skip: Build Windows native library`.** The C# build can succeed without Zig. A clean checkout then lacks `TUFReplayNative.dll`, and an old build directory might contain a stale copy. Install Zig, reopen Git Bash, check `zig version`, and rerun `./scripts/run.sh build`. Verify the DLL in both `build/windows-native` and the active runtime. `capture-build` alone never produces this DLL.
- **`skip: Validate Windows native library`.** The DLL built, but the local workflow found no object inspection tool. Install [LLVM for Windows](https://github.com/llvm/llvm-project/releases), add its `bin` folder to Path, and check `llvm-objdump --version` if you want validation. `./scripts/run.sh windows-native` builds and validates the DLL separately and requires an inspection tool. Run `build` to install it.
- **Missing Managed or UMM DLL.** Recheck step 4 against the folder opened by Steam. Install UMM for that same copy of the game. A path ending in `.app/Contents` indicates an old macOS override.
- **Missing `e_sqlite3.dll`.** Check the NuGet package location in step 4. The expected file is under `sourcegear.sqlite3/<package-version>/runtimes/win-x64/native/`. The installer checks for it before replacing the old runtime.
- **Access denied or a locked DLL.** Exit the game and close any running helper. Confirm your account can write to the game's `Mods` directory. Use `./scripts/run.sh mod-check` to verify compilation separately while resolving the install path.

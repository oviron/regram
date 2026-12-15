## Requirements

The following tools and SDKs are mandatory for the project development:
* Visual Studio 2026, with
    * .NET desktop development
    * Desktop development with C++
        * C++ Clang Compiler for Windows
    * Universal Windows Platform deveopment
	    * Windows 11 SDK (10.0.26100.0)
* [Rust](https://rustup.rs), through rustup, with `cargo` on PATH. `Telegram.Rust` builds the libraries
  written in it: rustup installs the toolchains they pin and the build adds each platform's target,
  so the first build of a platform takes a few minutes longer.
 
## Getting started

1. First, check that you have the [necessary tools](#requirements) installed.
2. Go to <https://my.telegram.org/apps> and register a new app.
3. Clone the repository __*recursively*__ by using `git clone --recursive https://github.com/TelegramMessenger/Unigram.git`.
4. Create a new file inside `Unigram/Telegram` and name it `Constants.Secret.cs`:
```csharp
namespace Telegram
{
    public static partial class Constants
    {
        static Constants()
        {
            ApiId = your_api_id;
            ApiHash = "your_api_hash";
            
            AppChannel = "Telegram channel username used for in-app updates";
        }
    }
}
```
5. Replace `your_api_id` and `your_api_hash` with the data obtained from step 2.
6. Run `Bootstrap.ps1` from the repository root. It needs [CMake and PHP](#tdlib) and
   [Rust](https://rustup.rs) on PATH, and does everything the sections below describe: it
   initializes the submodules, finds or clones vcpkg, applies `Libraries\tdjson\tdjson.patch` to
   TDLib, builds TDLib for both the UWP and the desktop triplets, and builds
   [the WinUI app's XAML](#winui-xaml).
   ```shell
   > powershell -ExecutionPolicy ByPass -File .\Bootstrap.ps1
   ```
   It builds for this machine's architecture; pass `-Arch x64,ARM64` for both, or `-Target uwp` to
   build only what `Telegram.slnx` needs. The first run takes an hour or more, and a couple more
   with the windows target, whose XAML is the longest build of all. Running it again
   rebuilds only what changed, and `-WhatIf` shows what it would do.

## Dependencies

Unigram uses NuGet for managed dependencies and vcpkg for unmanaged ones.

If the **vcpkg package manager** component is selected in the Visual Studio installer, there is
nothing to do — the build finds the copy that ships with Visual Studio. Otherwise clone vcpkg
next to this repository, so that `vcpkg` and `Unigram` are siblings:
```shell
> git clone https://github.com/Microsoft/vcpkg.git
> cd vcpkg
> ./bootstrap-vcpkg.bat
```

The build looks for vcpkg in that order, and `VCPKG_ROOT` overrides both if you keep it
elsewhere.

Two things about that checkout matter:

- It must be **complete**. Manifest mode checks each port out of the vcpkg git history, so a
  `--depth` or `--filter` clone fails with a confusing git error.
- It must be **no older than the commit pinned in `vcpkg.json`**. vcpkg reads its version
  database from the working tree rather than from the pinned commit, so an older checkout fails
  with `no version database entry for <port> at <date>`. If you already have a vcpkg you have
  used for something else, update it and re-bootstrap:
  ```shell
  > git fetch
  > git checkout <the builtin-baseline commit from vcpkg.json>
  > ./bootstrap-vcpkg.bat
  ```
  The build checks this before doing anything and tells you the exact commands if it is behind.

That is the whole setup. **Do not** run `vcpkg integrate install`: the repository disables the
machine-wide integration so that it always builds against its own pinned commit.

Everything else comes from `vcpkg.json` in the repository root, which is a
[manifest](https://learn.microsoft.com/vcpkg/consume/manifest-mode): it pins the vcpkg commit
(`builtin-baseline`) and lists the libraries, and the build restores them on demand into
`vcpkg_installed\<triplet>\<triplet>` — one install root per architecture, the triplet repeated
because vcpkg creates its own `<triplet>` folder inside the root it is given.

ffmpeg has to be built with a specific set of decoders, so it is vendored as an
[overlay port](https://learn.microsoft.com/vcpkg/concepts/overlay-ports) in
`Libraries\vcpkg-ports\ffmpeg`, taken from the vcpkg registry with the `--enable-*` list applied
on top. It takes precedence over whichever ffmpeg version the pinned commit happens to carry.

libyuv is an overlay port too, in `Libraries\vcpkg-ports\libyuv`, because its SIMD code is GCC-style
inline assembly that MSVC cannot compile: built with MSVC it is almost entirely scalar, and has no
NEON at all on ARM64. The port builds it with the clang-cl that ships with Visual Studio, which is
why the **C++ Clang Compiler for Windows** component is required.

TDLib is built from the same manifest and into the same roots, so the zlib it links is the one the
app ships. The BoringSSL it links is the one inside `webrtc.lib`.

### TDLib
In order to communicate with Telegram servers, Unigram uses TDLib. It comes as a submodule and is
built by `Libraries\tdjson\build.ps1`, which exports `tdjson.dll`, its dependencies and
`td_api.tl` into `Libraries\tdjson\<triplet>` — `x64-uwp`, `arm64-uwp`, and with `-target windows`
the desktop `x64-windows` and `arm64-windows` — the paths the app copies from.

Two extra tools are needed for the code generation step:

- **CMake** 4.4 or later, on PATH. Earlier versions have no Visual Studio 18 generator and will
  silently fall back to an older toolset.
- **PHP**, with `php.exe` on PATH.

TDLib also needs **gperf**, but there is nothing to install: it is a host tool in the manifest, and
`build.ps1` installs it with the rest before the step that runs it.

Then, from `Libraries\tdjson`:

```shell
> powershell -ExecutionPolicy ByPass ./build.ps1
```

The script finds vcpkg exactly as the rest of the build does — it asks MSBuild to evaluate
`Directory.Build.props` — and builds against the manifest in the repository root, so zlib
and WebRTC's BoringSSL are the same builds the app links. Both architectures are built by default; pass
`-arch x64` or `-arch ARM64` for one of them.

### WebRTC

WebRTC backs calls and video chats. It arrives as a prebuilt binary through the same manifest as
everything else, as an overlay port in `Libraries\vcpkg-ports`. The build downloads an archive for
the architecture it is building, verifies it against a SHA512 recorded in the port, and caches it
— so there is nothing to install or configure.

It is built from [UnigramDev/webrtc-uwp](https://github.com/UnigramDev/webrtc-uwp), which follows
[WinRTC](https://github.com/microsoft/winrtc/tree/master/patches_for_WebRTC_org/m84). Each
release names the commit it was built from.

To change it, see [UnigramDev/deps](https://github.com/UnigramDev/deps), which holds the build
scripts, the patches and the packaging, and documents how to publish a new archive.

### WinUI XAML

The WinUI app (`Telegram.WinUI.slnx`) does not run on the Windows App SDK's `Microsoft.ui.xaml.dll`:
text and 3D scenes draw from a per-element render callback that only our build of XAML has. With
the stock one the app starts and draws no text, so the build refuses to go ahead without ours.

It comes from [UnigramDev/microsoft-ui-xaml](https://github.com/UnigramDev/microsoft-ui-xaml), the
`unigram` branch: the Windows App SDK 2.7.0 release of XAML with our changes on top. `Bootstrap.ps1`
pins a commit of it (`$WinUICommit`), fetches only that commit into `..\winui` next to this
repository (`-WinUIRoot` for elsewhere), builds it for each architecture with its own `init.cmd`
and `Build.cmd`, and copies `Microsoft.ui.xaml.dll`, its symbols and its
`<language>\Microsoft.ui.xaml.dll.mui` files into `Libraries\winui\<architecture>`. The app's build
puts those in place of the Windows App SDK's, packaged or not, which makes every WinUI build
self-contained.

The `.mui` files belong to the DLL. Windows only loads one whose checksum matches the DLL's, and one
left over from another build makes the first localized string a crash, so `Libraries\winui` is
emptied every time it is filled.

About that build:

- From cold it takes a couple of hours. Its `init.cmd` installs the .NET SDK it builds with into the
  clone, and checks the rest of what it needs.
- It is built without profile-guided optimization, whose training data is not public.
- `Build.cmd` exits 0 even when a project fails, so `Bootstrap.ps1` reads its log instead:
  `bootstrap-<flavour>.log` in the clone.
- `init.cmd` would make a test signing certificate in your certificate store, for packages nothing
  here builds. `Bootstrap.ps1` writes it to `src\build\WinUITest.pfx` first, which `init.cmd` keeps.

If you work on XAML itself, build it in your own clone and point the app at its output instead:
`-SkipWinUI` leaves `Libraries\winui` alone, and `TelegramXaml` in
`Telegram\Telegram.WinUI.csproj.user` names the folder to take it from:
```xml
<Project>
  <PropertyGroup Condition="'$(TelegramXaml)' == ''">
    <TelegramXaml>D:\source\winui\src\BuildOutput\bin\amd64fre\Product\</TelegramXaml>
  </PropertyGroup>
</Project>
```
`Build.WinUI.ps1 -Xaml <folder>` does the same for a release build.

### Code fails to build?

If the code fails to build make sure to create a [new issue](https://github.com/TelegramMessenger/Unigram/issues/new?labels=needs-triage) or to open a [pull request](https://github.com/TelegramMessenger/Unigram/compare).

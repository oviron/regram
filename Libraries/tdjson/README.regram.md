# Regram TDLib patches

Following [AGENTS.md](../../AGENTS.md) and the [roadmap](../../docs/regram/ROADMAP.md),
implement Regram behavior in C# through `Telegram/Services/ClientService.Tau.cs`
whenever it can intercept cleanly. Add C++ TDLib changes only when that gateway
cannot implement the behavior. Keep all such changes in `Libraries/tdjson/regram.patch`,
on top of the upstream integration patch `Libraries/tdjson/tdjson.patch`.
Do not commit Regram changes directly to the `Libraries/tdlib` submodule or mix them
into `tdjson.patch`.

## Current pipeline

- `Bootstrap.ps1` normalizes `tdjson.patch` to LF, checks whether it is already
  applied with `git apply --reverse --check`, and otherwise checks and applies it
  to `Libraries/tdlib` before building TDLib.
- `Libraries/tdjson/build.ps1` configures, builds, and exports TDLib; it does not
  apply patches itself.
- `regram.patch` is currently a header-only placeholder with no diff hunks.
  It changes no TDLib sources. Bootstrap does not currently apply this second
  patch; there is no native rebuild needed for this placeholder.

An empty or header-only patch is a no-op. Plain `git apply --check` rejects a
patch without hunks, so skip the placeholder or explicitly allow an empty patch.
From the repository root, this read-only check succeeds while it is empty:

```powershell
git apply --allow-empty --check Libraries/tdjson/regram.patch
```

## When C++ changes become necessary

1. Start from the pinned TDLib revision with `tdjson.patch` already applied.
2. Record only the additional Regram changes in `regram.patch`, using unified diff
   paths relative to the TDLib repository root (`a/td/...`, `b/td/...`).
3. Before enabling a nonempty patch, extend Bootstrap in a separate task to apply
   `regram.patch` after `tdjson.patch` and before source generation/building. Use
   the same LF normalization and reverse/check/apply handling, and skip the
   placeholder or allow empty input explicitly. Nonempty patches must still fail
   the build on conflicts.
4. Validate the patch against that post-`tdjson.patch` state, then rebuild TDLib
   through the shared `heavy` slot as required by the pipeline rules.

## Fast managed smoke tests

From the repository root, after activating the isolated toolchain:

```powershell
.\bin\slot.ps1 test -- dotnet test Regram.Tests
```

`Regram.Tests` targets plain `net11.0` and has no UWP/XAML project reference.
The SQLite smoke test uses `SQLitePCLRaw.bundle_winsqlite3` 2.1.11, matching
`Telegram.Modern.csproj`; its native `winsqlite3` dependency requires Windows
even though the target framework itself is platform-neutral.

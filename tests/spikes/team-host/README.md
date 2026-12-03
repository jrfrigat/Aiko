# Team host compatibility spike

A minimal project that puts the uncertain parts of the EPIC-10 team host into one compilation:
`net11.0`, `PublishAot=true`, reflection JSON disabled, a source-generated `JsonSerializerContext`,
cookie + OpenID Connect authentication, and Npgsql.

It is **not** part of `Aiko.slnx` and never ships with the product. The solution keeps building the
local server without Npgsql or the OIDC handler; this directory is a check to run when the team slice
starts.

## Files

- `TeamHostSpike.csproj` — the settings and the two packages under test.
- `Program.cs` — slim host, cookie + OIDC, a typed DTO through source-gen JSON, and an Npgsql connection.
- `README.md` — this note.

The OIDC authority is intentionally unreachable (`issuer.example.invalid`): the spike is compiled, not
run against a real issuer.

## Commands and measured results

Measured on 2026-12-03, Windows 11, .NET SDK 11.0.100.

```text
dotnet build tests/spikes/team-host/TeamHostSpike.csproj -c Release
```

Result: **build succeeded, 0 warnings, 0 errors**. The AOT and trim analyzers see the OIDC handler,
Npgsql and the source-generated JSON context together and report nothing in this slice.

```text
dotnet publish tests/spikes/team-host/TeamHostSpike.csproj -c Release -r win-x64
```

Result: fails before linking with:

```text
error : vswhere.exe failed to locate Visual Studio with Microsoft.VisualStudio.Component.VC.Tools.x86.x64.
Ensure you have all the required prerequisites documented at https://aka.ms/nativeaot-prerequisites,
in particular the Desktop Development for C++ workload in Visual Studio.
```

That is an **environment limitation of this machine**, not evidence that the API combination is
incompatible with Native AOT. The same project builds and runs in the default (JIT) configuration.

## Decision

- The team host ships as a **JIT process** with the same Application layer. EPIC-10 allows this fallback.
- Native AOT remains an optimisation to validate in CI (or on a machine with the C++ workload). Until that
  publish succeeds and the result is exercised against a real issuer and database, AOT is not claimed.
- AOT analyzers passing is necessary but not sufficient: the OIDC handler and Npgsql may still use
  dynamic code at runtime. The acceptance drill is to run the published host, complete one login and one
  query, then record the result in this README.

## Why it is outside the solution

Adding the project to `Aiko.slnx` would pull Npgsql and the OIDC handler into every local build and into
the shipped dependency graph before the team slice decides to adopt them. Keep it excluded until
STORY-46/EPIC-10 move from contracts to implementation; at that point the project either becomes part of
the team host or is removed.

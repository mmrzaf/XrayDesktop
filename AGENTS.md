# Xray Desktop

Portable Windows x64 controller for a bundled, verified Xray-core and raw Xray JSON configs. C#, .NET 10, WinForms. `SDD.md` is the design authority; `docs/ci-release.md` and `docs/acceptance-checklist.md` cover release and manual acceptance.

## Do not

- Do not install .NET or any Windows tooling on this machine. Building and testing happen through the repo scripts and CI, not locally. If something can't be built or run here, say so and give the command or the CI step.

## Principles from the SDD

- Xray owns protocols, transport, routing and DNS; the GUI never reimplements them or silently rewrites the user's config.
- Core process state, local listener readiness, system proxy ownership and remote connectivity are four separate facts. Windows proxy settings are changed only after the connection is proven, and always left recoverable.
- No accounts, telemetry, ads, embedded web frontend or admin rights in normal use. The release bundle is the official Xray-core, verified.
- Written for ordinary people to install and use without calling the owner: error messages explain what happened and what to do.

## Release

Scripts in `scripts/` (`Build.ps1`, `New-PortablePackage.ps1`, `Publish-Release.sh`, `Test-Release.sh`) drive it. Branch is `main`; Conventional Commits. A release is pending manual Windows acceptance per `docs/acceptance-checklist.md`; don't call it done without that.

# Contributing to ANDREMU

Use Windows x64, PowerShell 7 and the SDK in global.json. Install the Android toolchain only for live tests. The native build has no NuGet feed requirements. Keep checks isolated under temporary folders and keep the original dist folder intact.

1. Read docs/architecture.md and docs/runtime.md. Choose the smallest affected subsystem.
2. Add a regression test under Checks. Use a test process or command fixture for negative paths. Production UI and backend must only reflect actual state.
3. Run dotnet build Native and dotnet run --project Checks -c Release. Format with dotnet format whitespace on the changed project.
4. For a runtime change, run the disposable guest test described in README.md on hardware with virtualization enabled. Keep APKs, keys, screenshots, SDKs and private logs out of the source tree.
5. Record hardware, image revisions, scenario and measurement method for performance claims. Use scripts/Compare.ps1 with comparable JSON files.
6. Run scripts/Release.ps1 -Measure from a clean checkout. Test on a second Windows user profile using Installer/README.md. Verify SHA-256 against a trusted release channel. No publisher signing key or upload is part of this repository.

For the optional companion, keep the renderer sandboxed and restrict IPC to named operations. Do not pass shell commands or arbitrary write destinations from the renderer. Report security issues privately to the project maintainer.

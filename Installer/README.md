# Windows setup

The setup program and ANDREMU both require the .NET 8 Desktop Runtime for Windows x64.
The installer runs per user with the caller's permissions. It never requests elevation.
Build it with the .NET 8 SDK from the repository root, after publishing the application.
Use a clean, flat input directory containing the published application, notices and docs.
All files at its top level except PDBs become installer resources.

```powershell
$payload = (Resolve-Path .\release\portable).Path
dotnet publish Installer/Setup.csproj -c Release "-p:Payload=$payload" -o release/setup
if ($LASTEXITCODE) { throw "Setup build failed" }
$test = Start-Process -FilePath .\release\setup\AndremuSetup.exe -ArgumentList '--verify' -WindowStyle Hidden -PassThru -Wait
if ($test.ExitCode) { throw "Setup verification failed with code $($test.ExitCode)" }
```

The verification mode uses a new temporary directory and no registry or Start menu writes.
It exercises file extraction, upgrade, registration failure, modified-file protection,
repair, removal failure and removal with an unrelated file in the application folder.
For a complete release check, also test the following in a disposable Windows user profile.

1. Verify the release SHA-256 from a trusted source, start setup, confirm the destination,
   then open ANDREMU from the Start menu.
2. Save an instance, quit ANDREMU and reinstall. Confirm the settings remain and the
   Programs and Features entry appears once.
3. Use Installed apps to uninstall. Confirm only ANDREMU program files and its own
   shortcut and uninstall entry are gone. Reinstall and confirm the instance remains.

## What changes

- The application lives in `%LOCALAPPDATA%\Programs\Andremu`. User data, SDKs and
  images are outside the installer inventory. Never place guest data in the application folder.
- Setup adds `ANDREMU.lnk` in the current user's Start menu Programs directory and
  `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\Andremu`.
- Upgrades stage files before replacing the old version. Modified managed files block an
  upgrade or removal. Back up the affected file and move it out of the installation folder
  before retrying. Earlier versions cannot replace a newer install.
- A failed file swap or registration callback triggers restoration of the previous managed
  files. A power loss can interrupt this operation. Preserve any adjacent backup folder
  until the installation has been recovered.
- Windows keeps a running executable locked. Removal relocates that one file to user
  temporary storage as `Andremu-<GUID>.tmp`. It can be reclaimed after the process exits.

Internal hashes detect damaged copies and changes to installed files. They cannot establish
publisher identity. Verify the distributed executable separately before running setup.

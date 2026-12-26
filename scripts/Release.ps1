param([switch]$Measure)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot\..").Path
Push-Location $root
try {
    function Assert-NativeExit([string]$step) {
        if ($LASTEXITCODE -ne 0) { throw "$step failed with exit code $LASTEXITCODE" }
    }
    $version=([xml](Get-Content -Raw Native/Andremu.csproj)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
    $stem="Andremu-$version-win-x64"
    $dest=New-Item -ItemType Directory -Force -Path release
    $stage=New-Item -ItemType Directory -Path (Join-Path $dest.FullName ([guid]::NewGuid().ToString('N')))
    $payload=Join-Path $stage.FullName 'portable'
    $setup=Join-Path $stage.FullName 'setup'
    $env:CARGO_TARGET_DIR=Join-Path $root 'Native/obj/core'
    $env:RUSTFLAGS='-C target-feature=+crt-static'
    cargo test --release --locked --manifest-path rust/Cargo.toml
    Assert-NativeExit 'Rust tests'
    dotnet build Native -c Debug
    Assert-NativeExit 'Debug'
    dotnet build Checks -c Release
    Assert-NativeExit 'Release'
    & .\Checks\bin\Release\net8.0-windows\Checks.exe
    Assert-NativeExit 'Test suite'
    dotnet publish Native/Andremu.csproj -c Release -o $payload -p:DebugType=None
    Assert-NativeExit 'Portable build'
    Copy-Item -LiteralPath 'LICENSE','README.md','CHANGELOG.md','SECURITY.md','CONTRIBUTING.md','docs/studio.png','docs/player.md','docs/drawer.md','THIRD_PARTY.md','DEVELOPMENT_STATUS.md','docs/setup.md','docs/runtime.md','docs/dotnet-license.txt','docs/dotnet-notices.txt','docs/verification.md','docs/manager-staged.json','docs/manager-extracted.json' -Destination $payload
    $readme = Join-Path $payload 'README.md'
    $content = (Get-Content -Raw -LiteralPath $readme).Replace('](docs/','](')
    Set-Content -Encoding utf8NoBOM -LiteralPath $readme -Value $content
    dotnet publish Installer/Setup.csproj -c Release "-p:Payload=$payload" -o $setup --force
    Assert-NativeExit 'Setup build'
    $exe=Join-Path $setup 'AndremuSetup.exe'
    $test=Start-Process -FilePath $exe -ArgumentList '--verify' -PassThru -WindowStyle Hidden -Wait
    if ($test.ExitCode) { throw "Installer verification failed with code $($test.ExitCode)" }
    $installer=Join-Path $dest.FullName "$stem-setup.exe"
    Copy-Item -LiteralPath $exe -Destination $installer -Force
    $zip=Join-Path $dest.FullName "$stem-portable.zip"
    Compress-Archive -Path "$payload\*" -DestinationPath $zip -Force
    $portable=New-Item -ItemType Directory -Path release/portable -Force
    Copy-Item -Path "$payload\*" -Destination $portable.FullName -Force
    $source=Join-Path $dest.FullName "$stem-source.zip"
    $src=New-Item -ItemType Directory -Path "$stage\source"
    foreach ($directory in 'Native','Checks','Installer','docs','guest','scripts','.github','src','rust') {
        foreach ($file in Get-ChildItem -LiteralPath $directory -File -Recurse -Force) {
            $relative=$file.FullName.Substring($root.Length+1)
            if ($relative -match '\\(bin|obj|target)\\') { continue }
            $to=Join-Path $src.FullName $relative
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $to) | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $to
        }
    }
    Copy-Item -LiteralPath 'LICENSE','README.md','SECURITY.md','CHANGELOG.md','DEVELOPMENT_STATUS.md','THIRD_PARTY.md','CONTRIBUTING.md','global.json','NuGet.Config','.gitignore','package.json','package-lock.json','main.cjs','preload.cjs' -Destination $src.FullName
    [System.IO.Compression.ZipFile]::CreateFromDirectory($src.FullName,$source+'.tmp')
    Move-Item -LiteralPath ($source+'.tmp') -Destination $source -Force
    Get-FileHash -Algorithm SHA256 -LiteralPath $installer,$zip,$source | ForEach-Object {
        $_.Hash.ToLowerInvariant()+'  '+(Split-Path -Leaf $_.Path)
    } | Set-Content -Encoding ascii release/SHA256SUMS-$version.txt
    if ($Measure) {
        $path=Join-Path $dest.FullName 'measurements'
        $run=Start-Process -FilePath "$payload\Andremu.exe" -ArgumentList "--benchmark ""$path""" -PassThru -WindowStyle Hidden
        if (!$run.WaitForExit(35000) -or $run.ExitCode -ne 0) { throw 'Packaged startup benchmark failed.' }
        $json=Get-ChildItem -LiteralPath $path -Filter 'sample-*.json' | Sort-Object LastWriteTime | Select-Object -Last 1
        $metrics=Get-Content -Raw -LiteralPath $json.FullName | ConvertFrom-Json
        if ($metrics.samples.Count -ne 16 -or !$metrics.avgWorkingSetMiB) { throw 'Invalid measurement output.' }
        $metrics | Select-Object -ExcludeProperty samples
    }
    if ($stage.Parent.FullName -eq $dest.FullName -and $stage.Name -match '^[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $stage.FullName -Recurse -Force
    }
    Get-Content release/SHA256SUMS-$version.txt
} finally { Pop-Location }



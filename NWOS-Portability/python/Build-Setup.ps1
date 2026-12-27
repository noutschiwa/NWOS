param(
    [string]$Python = "python"
)

$ErrorActionPreference = "Stop"
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet -or -not (& $dotnet --list-sdks 2>$null)) {
    $fallbackDotnet = "C:\Program Files (x86)\dotnet\dotnet.exe"
    if (Test-Path -LiteralPath $fallbackDotnet) {
        $dotnet = $fallbackDotnet
    }
}
if (-not $dotnet) {
    throw "No .NET SDK was found."
}
$sourceRoot = $PSScriptRoot
$repositoryRoot = Split-Path -Parent (Split-Path -Parent $sourceRoot)
$requirements = Join-Path $sourceRoot "requirements-build.txt"
$entryPoint = Join-Path $sourceRoot "setup_exe.py"
$package = Join-Path $sourceRoot "nwos_portable"
$package = [System.IO.Path]::GetFullPath($package)
$buildDirectory = Join-Path $sourceRoot "build\pyinstaller"
$fullDesktopDirectory = Join-Path $sourceRoot "build\full-desktop"
$payloadArchive = Join-Path $fullDesktopDirectory "NWOS-Full-Desktop.zip"
$applicationDirectory = Join-Path $fullDesktopDirectory "Application"
$portableDesktopExecutable = Join-Path $repositoryRoot "NWOS-Portable-Desktop.exe"
$obsoleteDesktopExecutable = Join-Path $repositoryRoot "NWOS-Desktop.exe"

New-Item -ItemType Directory -Force -Path $fullDesktopDirectory | Out-Null
if (Test-Path $applicationDirectory) {
    Remove-Item -LiteralPath $applicationDirectory -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $applicationDirectory | Out-Null
$intermediateRoot = Join-Path $env:TEMP ("NWOS\Build\" + [guid]::NewGuid().ToString("N"))
try {
    foreach ($component in @(
        @{ Project = "src\NWOS.Bootstrap.Windows\NWOS.Bootstrap.Windows.csproj"; Name = "Cardinal" },
        @{ Project = "src\NWOS.DesktopShell.Ui\NWOS.DesktopShell.Ui.csproj"; Name = "Ui" }
    )) {
        $projectPath = Join-Path $repositoryRoot $component.Project
        & $dotnet publish $projectPath `
            --configuration Release `
            --runtime win-x64 `
            --self-contained true `
            --output $applicationDirectory `
            --nologo `
            --verbosity quiet `
            "-p:NWOS_IntermediateRoot=$intermediateRoot" `
            "-p:PublishAot=false" `
            "-p:PublishReadyToRun=false" `
            "-p:PublishTrimmed=false"
        if ($LASTEXITCODE -ne 0) {
            throw "Publishing the full NWOS desktop component failed: $($component.Name)"
        }
    }
}
finally {
    if (Test-Path $intermediateRoot) {
        Remove-Item -LiteralPath $intermediateRoot -Recurse -Force
    }
}

$versionSource = Join-Path $repositoryRoot "version.txt"
if (-not (Test-Path -LiteralPath $versionSource)) {
    throw "The local NWOS version file is missing: $versionSource"
}
$payloadVersionFile = Join-Path $fullDesktopDirectory "version.txt"
Copy-Item -LiteralPath $versionSource -Destination $payloadVersionFile -Force

$payloadArchiveBuilder = Join-Path $sourceRoot "build_payload_archive.py"
& $Python $payloadArchiveBuilder $applicationDirectory $payloadVersionFile $payloadArchive
if ($LASTEXITCODE -ne 0) {
    throw "Compressing the full NWOS desktop payload failed."
}

& $Python -m pip install -r $requirements
if ($LASTEXITCODE -ne 0) {
    throw "Installing the pinned PyInstaller build dependency failed."
}

& $Python -m PyInstaller `
    --noconfirm `
    --clean `
    --onefile `
    --windowed `
    --name NWOS-Portable-Desktop `
    --distpath $repositoryRoot `
    --workpath $buildDirectory `
    --specpath $buildDirectory `
    --add-data "$package;nwos_portable" `
    $entryPoint
if ($LASTEXITCODE -ne 0) {
    throw "Building the optional Python-only desktop launcher failed."
}
if (Test-Path $obsoleteDesktopExecutable) {
    Remove-Item -LiteralPath $obsoleteDesktopExecutable -Force
}

& $Python -m PyInstaller `
    --noconfirm `
    --clean `
    --onefile `
    --console `
    --name Setup `
    --distpath $repositoryRoot `
    --workpath $buildDirectory `
    --specpath $buildDirectory `
    --add-data "$package;nwos_portable" `
    --add-data "$payloadArchive;." `
    --add-binary "$portableDesktopExecutable;." `
    $entryPoint
if ($LASTEXITCODE -ne 0) {
    throw "Building Setup.exe failed."
}

Write-Output "Created the NWOS installer with the full Windows taskbar: $(Join-Path $repositoryRoot 'Setup.exe')"
Write-Output "Created optional Python-only desktop launcher: $portableDesktopExecutable"
Write-Output "The full desktop runtime is bundled; users do not need to install .NET."

param(
    [string]$Version = "0.1.0",
    [switch]$SkipPublish
)

$ErrorActionPreference = "Stop"
$installer = $PSScriptRoot
$desktop = Split-Path -Parent $installer
$root = Split-Path -Parent $desktop

if (-not $SkipPublish) {
    Write-Host "==> Publishing the self-contained app"
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $desktop "build.ps1")
    if ($LASTEXITCODE -ne 0) { throw "Publish failed." }
}

$appExe = Join-Path $desktop "dist\OpenHC.Desktop.exe"
if (-not (Test-Path $appExe)) {
    throw "desktop\dist\OpenHC.Desktop.exe not found. Run without -SkipPublish."
}

$iscc = $null
$command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
if ($command) { $iscc = $command.Source }
if (-not $iscc) {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe"
    )
    foreach ($candidate in $candidates) {
        if (Test-Path $candidate) { $iscc = $candidate; break }
    }
}
if (-not $iscc) {
    throw "Inno Setup 6 not found. Install it with: winget install --id JRSoftware.InnoSetup -e"
}

$output = Join-Path $installer "output"
New-Item -ItemType Directory -Force -Path $output | Out-Null

Write-Host "==> Compiling the installer with $iscc"
& $iscc "/DAppVersion=$Version" (Join-Path $installer "OpenHC2Windows.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE." }

$exe = Join-Path $output ("OpenHC2Windows-Setup-$Version-x64.exe")
if (-not (Test-Path $exe)) { throw "Installer not found: $exe" }

$hash = (Get-FileHash -Path $exe -Algorithm SHA256).Hash.ToLowerInvariant()
$checksum = $hash + "  " + [IO.Path]::GetFileName($exe) + "`n"
[IO.File]::WriteAllText("$exe.sha256", $checksum, [Text.Encoding]::ASCII)

$size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host ("Done: {0} ({1} MB)" -f $exe, $size)
Write-Host ("SHA256: {0}" -f $hash)

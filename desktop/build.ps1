<#
.SYNOPSIS
  Build OpenHC Desktop: compile the Kotlin protocol core, then publish the self-contained WinUI 3 app.

.DESCRIPTION
  Requires JDK 17 (to build the core) and the .NET 8 SDK. The published app does not need Java.
  Default output: desktop\dist

.PARAMETER Run
  Start the app after publishing.

.PARAMETER SkipPublish
  Build only; do not publish.
#>
param(
    [switch]$Run,
    [switch]$SkipPublish
)

$ErrorActionPreference = "Stop"
$desktop = $PSScriptRoot
$root = Split-Path -Parent $desktop
$appProject = Join-Path $desktop "app\OpenHC.Desktop\OpenHC.Desktop.csproj"
$output = Join-Path $desktop "dist"

function Require-Command($name, $hint) {
    $command = Get-Command $name -ErrorAction SilentlyContinue
    if (-not $command) {
        throw "Cannot find '$name'. $hint"
    }
    return $command
}

# JDK 17 is needed by Gradle. If JAVA_HOME is unset, try the registry and common install folders.
if (-not $env:JAVA_HOME) {
    $env:JAVA_HOME = [Environment]::GetEnvironmentVariable("JAVA_HOME", "Machine")
    if (-not $env:JAVA_HOME) {
        $env:JAVA_HOME = [Environment]::GetEnvironmentVariable("JAVA_HOME", "User")
    }
}
if (-not $env:JAVA_HOME) {
    $java = Get-Command java -ErrorAction SilentlyContinue
    if ($java) {
        $env:JAVA_HOME = Split-Path (Split-Path $java.Source)
    }
}
if (-not $env:JAVA_HOME) {
    $adoptium = Join-Path $env:ProgramFiles "Eclipse Adoptium"
    if (Test-Path $adoptium) {
        $candidate = Get-ChildItem $adoptium -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -like "jdk-17*" } |
            Sort-Object Name -Descending |
            Select-Object -First 1
        if ($candidate) { $env:JAVA_HOME = $candidate.FullName }
    }
}
if (-not $env:JAVA_HOME -or -not (Test-Path (Join-Path $env:JAVA_HOME "bin\java.exe"))) {
    throw "JDK 17 is required: set JAVA_HOME or put java on PATH."
}
Write-Host "JAVA_HOME=$env:JAVA_HOME"

$dotnet = Require-Command "dotnet" "The .NET 8 SDK is required: https://dotnet.microsoft.com/download"
Write-Host "dotnet=$($dotnet.Source)"

$gradlew = Join-Path $root "gradlew.bat"
if (-not (Test-Path $gradlew)) {
    throw "Cannot find $gradlew. Run this script from the repository checkout."
}

Write-Host ""
Write-Host "==> 1/2 Building the Kotlin protocol core"
Push-Location $root
try {
    & $gradlew -p (Join-Path $desktop "jvm") fatJar
    if ($LASTEXITCODE -ne 0) { throw "Protocol core build failed (Gradle exit code $LASTEXITCODE)." }
} finally {
    Pop-Location
}

Write-Host ""
if ($SkipPublish) {
    Write-Host "==> 2/2 Building the WinUI 3 app"
    & $dotnet.Source build $appProject -c Release -p:Platform=x64
    if ($LASTEXITCODE -ne 0) { throw "WinUI build failed (dotnet exit code $LASTEXITCODE)." }
    Write-Host "Done. See the bin folder next to $appProject"
} else {
    Write-Host "==> 2/2 Publishing the self-contained WinUI 3 app"
    if (Test-Path $output) { Remove-Item $output -Recurse -Force }
    & $dotnet.Source publish $appProject -c Release -r win-x64 -p:Platform=x64 --self-contained true -o $output
    if ($LASTEXITCODE -ne 0) { throw "Publish failed (dotnet exit code $LASTEXITCODE)." }
    $exe = Join-Path $output "OpenHC.Desktop.exe"
    Write-Host ""
    Write-Host "Done: $exe"
    if ($Run) {
        Start-Process $exe
    }
}

#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $BasisRoot,
    [Parameter(Mandatory)] [string] $PackageManagerRoot,
    [string] $ResultsDirectory
)

$ErrorActionPreference = 'Stop'
$packageRoot = Split-Path $PSScriptRoot -Parent
$BasisRoot = (Resolve-Path -LiteralPath $BasisRoot).Path
$PackageManagerRoot = (Resolve-Path -LiteralPath $PackageManagerRoot).Path
if (-not $ResultsDirectory) {
    $ResultsDirectory = Join-Path $packageRoot 'Artifacts~/test-results'
}
$ResultsDirectory = [IO.Path]::GetFullPath($ResultsDirectory)
$serverRoot = Join-Path $BasisRoot 'Basis Server'
$targets = Join-Path $serverRoot 'Directory.Build.targets'
if (-not (Test-Path -LiteralPath $targets)) {
    throw 'This Basis checkout lacks server package support. Use developer from October 16, 2026 or later.'
}

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet failed with exit code $LASTEXITCODE"
    }
}

# The CLI locates the server through a Unity project. An otherwise sparse checkout only needs
# an empty Assets directory and the real ProjectSettings for this server-only validation.
$unityRoot = Join-Path $BasisRoot 'Basis'
if (-not (Test-Path -LiteralPath (Join-Path $unityRoot 'ProjectSettings/ProjectVersion.txt'))) {
    throw 'Include Basis/ProjectSettings in the Basis checkout.'
}
New-Item -ItemType Directory -Path (Join-Path $unityRoot 'Assets') -Force | Out-Null

$cliProject = Join-Path $PackageManagerRoot 'src/BasisPM.Cli/BasisPM.Cli.csproj'
Invoke-Dotnet build $cliProject -c Release --nologo -v minimal
$cli = Join-Path $PackageManagerRoot 'src/BasisPM.Cli/bin/Release/net9.0/basispm.dll'
$manifestPath = Join-Path $serverRoot 'Packages/manifest.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
if ($manifest.dependencies.ContainsKey('com.basis.landiscovery')) {
    # Allow reruns only when the installed source resolves to this same local package.
    $source = $manifest.dependencies['com.basis.landiscovery']
    if (-not $source.StartsWith('file:')) {
        throw 'LAN Discovery is already installed from Git. Use a fresh Basis development checkout.'
    }
    $installed = [IO.Path]::GetFullPath((Join-Path (Split-Path $manifestPath) $source.Substring(5)))
    if ($installed.TrimEnd('/', '\') -ne $packageRoot.TrimEnd('/', '\')) {
        throw 'A different local LAN Discovery checkout is installed. Use a fresh Basis checkout.'
    }
    Invoke-Dotnet $cli --project $BasisRoot server-restore
} else {
    Invoke-Dotnet $cli --project $BasisRoot server-install $packageRoot
}

Invoke-Dotnet build (Join-Path $serverRoot 'BasisNetworkServer/BasisNetworkServer.csproj') `
    -f netstandard2.1 --nologo -v minimal
Invoke-Dotnet test (Join-Path $serverRoot 'BasisServerTests/BasisServerTests.csproj') `
    --filter 'FullyQualifiedName~BasisLanDiscoveryTests' `
    --logger 'trx;LogFileName=lan-discovery.trx' --results-directory $ResultsDirectory --nologo -v minimal

[xml] $results = Get-Content -LiteralPath (Join-Path $ResultsDirectory 'lan-discovery.trx') -Raw
$counters = $results.TestRun.ResultSummary.Counters
if ([int] $counters.executed -eq 0 -or [int] $counters.failed -ne 0 -or
    [int] $counters.passed -ne [int] $counters.total) {
    throw 'The LAN discovery tests must be discovered, executed and all pass.'
}
Write-Host "LAN discovery: $($counters.passed) tests passed; netstandard2.1 build passed."

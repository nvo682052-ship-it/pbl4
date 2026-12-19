param(
    [Parameter(Mandatory = $true, ParameterSetName = "Url", Position = 0)]
    [string] $Url,

    [Parameter(Mandatory = $true, ParameterSetName = "Demo")]
    [ValidateSet("150MB", "2GB")]
    [string] $DemoSize,

    [Parameter(Position = 1)]
    [string] $OutputDir,
    [ValidateRange(1,100)][int] $Runs = 5,
    [string] $Methods = "A,B,C,D",
    [string] $Workers = "1,2,4,8",
    [long] $PerRequest = 8000000,
    [long] $Total = 36000000,
    [switch] $Unlimited,
    [switch] $Keep,
    [ValidateRange(1,8)][int] $Depth = 8,
    [ValidateSet("windows","managed")][string] $Pool = "windows",
    [string] $Sha256
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $PSScriptRoot
Push-Location $Root
try {
    [string[]] $benchmarkArgs = if ($DemoSize) { "--demo", $DemoSize.ToUpperInvariant() } else { $Url }
    if ($OutputDir) { $benchmarkArgs += $OutputDir }
    $benchmarkArgs += @("--runs", $Runs, "--methods", $Methods, "--workers", $Workers, "--depth", $Depth, "--pool", $Pool)
    if ($DemoSize) { $benchmarkArgs += @("--per-request", $PerRequest, "--total", $Total) }
    if ($Unlimited) { $benchmarkArgs += "--unlimited" }
    if ($Keep) { $benchmarkArgs += "--keep" }
    if ($Sha256) { $benchmarkArgs += @("--sha256", $Sha256) }
    dotnet run -c Release --property:BuildInParallel=false --project .\src\Benchmark\pbl4.Benchmark.csproj -- @benchmarkArgs
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}

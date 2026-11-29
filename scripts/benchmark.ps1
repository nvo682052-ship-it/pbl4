param(
    [Parameter(Mandatory = $true, ParameterSetName = "Url", Position = 0)]
    [string] $Url,

    [Parameter(Mandatory = $true, ParameterSetName = "Demo")]
    [ValidateSet("150MB", "2GB")]
    [string] $DemoSize,

    [Parameter(Position = 1)]
    [string] $OutputDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $PSScriptRoot
Push-Location $Root
try {
    [string[]] $benchmarkArgs = if ($DemoSize) { "--demo", $DemoSize.ToUpperInvariant() } else { $Url }
    if ($OutputDir) { $benchmarkArgs += $OutputDir }
    dotnet run --property:BuildInParallel=false --project .\src\Benchmark\pbl4.Benchmark.csproj -- @benchmarkArgs
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}

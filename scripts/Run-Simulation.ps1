<#
.SYNOPSIS
    Runs one or many headless games and returns the simulator's exit code.
.EXAMPLE
    .\scripts\Run-Simulation.ps1 -Seed 12345
.EXAMPLE
    .\scripts\Run-Simulation.ps1 -Seed 1000 -Games 100 -OutputDirectory .\Data\experiments
#>
[CmdletBinding()]
param(
    [ulong] $Seed = 1000,
    [ValidateRange(1, 100000)] [int] $Games = 1,
    [ValidateRange(8, 60)] [int] $Rounds = 20,
    [ValidateRange(2, 8)] [int] $Players = 4,
    [string[]] $StrategyMix = @('balanced', 'industrialist', 'conservative', 'random'),
    [string] $OutputDirectory,
    [switch] $Paired,
    [switch] $NoPersist
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/IridiumFrontier.Simulator'

$command = if ($Games -gt 1 -or $Paired) { 'batch' } else { 'run' }
$arguments = @($command, '--seed', $Seed, '--players', $Players, '--rounds', $Rounds, '--strategies', ($StrategyMix -join ','))
if ($command -eq 'batch') { $arguments += @('--games', $Games) }
if ($Paired) { $arguments += '--paired' }
if ($NoPersist) { $arguments += '--no-persist' }
if ($OutputDirectory) {
    $arguments += @('--output', $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory))
}

dotnet build $project --configuration Release --nologo --verbosity quiet
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

dotnet (Join-Path $project 'bin/Release/net10.0/IridiumFrontier.Simulator.dll') @arguments
exit $LASTEXITCODE

<#
.SYNOPSIS
    Builds and starts the Iridium Frontier web app on a loopback port.
.DESCRIPTION
    Installs nothing and changes no firewall settings. The app applies pending database
    migrations on start. Press Ctrl+C to stop it.
.EXAMPLE
    .\scripts\Start-Frontier.ps1
.EXAMPLE
    .\scripts\Start-Frontier.ps1 -Port 5200 -NoBrowser
#>
[CmdletBinding()]
param(
    [ValidateRange(1024, 65535)] [int] $Port = 5150,
    [ValidateSet('Debug', 'Release')] [string] $Configuration = 'Release',
    [string] $Database,
    [switch] $NoBrowser,
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/IridiumFrontier.Web'
$url = "http://127.0.0.1:$Port"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'The .NET SDK was not found. Install the .NET 10 SDK and try again.'
}
if (-not (dotnet --list-runtimes | Select-String -Pattern '^Microsoft\.AspNetCore\.App 10\.')) {
    throw 'The ASP.NET Core 10 runtime was not found. Install the .NET 10 SDK and try again.'
}

$listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $Port)
try { $listener.Start(); $listener.Stop() }
catch { throw "Port $Port is already in use. Is the app already running? Try -Port with another number." }

New-Item -ItemType Directory -Force -Path (Join-Path $root 'Data') | Out-Null

if (-not $NoBuild) {
    dotnet build $project --configuration $Configuration --nologo --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
}

$previousDatabase = $env:IRIDIUM_DB
if ($Database) { $env:IRIDIUM_DB = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Database) }

$server = $null
try {
    # The project folder is the content root, so wwwroot and appsettings are found.
    $server = Start-Process dotnet -PassThru -NoNewWindow -WorkingDirectory $project -ArgumentList @(
        "bin/$Configuration/net10.0/IridiumFrontier.Web.dll", '--urls', $url)

    $ready = $false
    for ($i = 0; $i -lt 120 -and -not $server.HasExited; $i++) {
        try {
            if ((Invoke-WebRequest "$url/health" -TimeoutSec 2 -UseBasicParsing).StatusCode -eq 200) { $ready = $true; break }
        }
        catch { Start-Sleep -Milliseconds 500 }
    }
    if (-not $ready) { throw 'The app did not become ready. See the messages above.' }

    Write-Host ''
    Write-Host "Iridium Frontier is running at $url  (Ctrl+C to stop)" -ForegroundColor Yellow
    if (-not $NoBrowser) { Start-Process $url }
    Wait-Process -Id $server.Id
}
finally {
    # Ctrl+C reaches the server too; give it a moment to shut down cleanly before forcing it.
    if ($server -and -not $server.WaitForExit(5000)) {
        Stop-Process -Id $server.Id -Force -Confirm:$false
    }
    $env:IRIDIUM_DB = $previousDatabase
}

# Optional publish, for running without the source tree:
#   dotnet publish src/IridiumFrontier.Web -c Release -o publish/web
#   then, from publish/web:  dotnet IridiumFrontier.Web.dll

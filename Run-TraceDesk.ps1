<#
.SYNOPSIS
Incrementally builds and runs TraceDesk Avalonia with the .NET SDK.
.DESCRIPTION
Build output and the default development profile are stored under .tools.
Close the development window before rebuilding. Use Build-TraceDesk.ps1 to
update the installed Windows bundle.
.PARAMETER ProfileDirectory
TraceDesk profile to open. Defaults to .tools\dev-profile in this checkout.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$Dotnet,
    [string[]]$Source,
    [string]$ProfileDirectory = (Join-Path $PSScriptRoot '.tools\dev-profile')
)

$ErrorActionPreference = 'Stop'
$tools = Join-Path $PSScriptRoot '.tools'
$localDotnet = Join-Path $tools 'dotnet\dotnet.exe'
$localFeed = Join-Path $tools 'feed'
$localPackages = Join-Path $tools 'packages'
if (-not $Dotnet) {
    $Dotnet = if (Test-Path -LiteralPath $localDotnet -PathType Leaf) { $localDotnet } else { 'dotnet' }
}
$dotnetExe = Get-Command $Dotnet -CommandType Application | Select-Object -First 1 -ExpandProperty Source
if (-not $Source -and (Test-Path -LiteralPath $localFeed -PathType Container)) {
    $Source = @($localFeed)
}

$project = Join-Path $PSScriptRoot 'src\TraceDesk.Avalonia\TraceDesk.Avalonia.csproj'
$buildDirectory = Join-Path $tools 'dev-build'
$buildArgs = @('build', $project, '-c', $Configuration, '--artifacts-path', $buildDirectory,
    '-m:1', '-nr:false', '-p:UseSharedCompilation=false', '-p:UseAppHost=false')
foreach ($feed in $Source) { $buildArgs += @('--source', $feed) }

$savedCliHome = $env:DOTNET_CLI_HOME
$savedPackages = $env:NUGET_PACKAGES
try {
    [IO.Directory]::CreateDirectory($tools) | Out-Null
    if (-not $env:DOTNET_CLI_HOME) { $env:DOTNET_CLI_HOME = $tools }
    if (-not $env:NUGET_PACKAGES -and (Test-Path -LiteralPath $localPackages -PathType Container)) {
        $env:NUGET_PACKAGES = $localPackages
    }
    & $dotnetExe @buildArgs
    if ($LASTEXITCODE -ne 0) { throw "Avalonia build failed (exit code $LASTEXITCODE)." }
}
finally {
    $env:DOTNET_CLI_HOME = $savedCliHome
    $env:NUGET_PACKAGES = $savedPackages
}

$configurationFolder = $Configuration.ToLowerInvariant()
$assembly = Join-Path $buildDirectory "bin\TraceDesk.Avalonia\$configurationFolder\TraceDesk.Avalonia.dll"
if (!(Test-Path -LiteralPath $assembly -PathType Leaf)) { throw "Missing application assembly: $assembly" }

$profilePath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ProfileDirectory)
$profile = [IO.Directory]::CreateDirectory($profilePath)
$launch = [Diagnostics.ProcessStartInfo]::new($dotnetExe)
$launch.Arguments = '"' + $assembly + '"'
$launch.WorkingDirectory = [IO.Path]::GetDirectoryName($assembly)
$launch.UseShellExecute = $false
$launch.CreateNoWindow = $true
$launch.EnvironmentVariables['TRACEDESK_UPDATE_PROFILE'] = $profile.FullName
$process = [Diagnostics.Process]::Start($launch)
if (!$process) { throw 'TraceDesk failed to start.' }
try {
    Write-Host "TraceDesk started (PID $($process.Id))."
    Write-Host "Development profile: $($profile.FullName)"
}
finally { $process.Dispose() }

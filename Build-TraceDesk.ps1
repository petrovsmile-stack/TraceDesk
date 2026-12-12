<#
.SYNOPSIS
Builds and installs the self-contained TraceDesk Windows x64 bundle.
.DESCRIPTION
Requires PowerShell, Python 3.11+ and the .NET 10 SDK. By default the bundle
is installed in artifacts\TraceDesk-win-x64 relative to this script.
An existing bundle is replaced after the new package has been built and checked.
Use -Verbose to include the full .NET build log.
.PARAMETER Incremental
Reuses MSBuild outputs and intermediate files from .tools\avc.
.PARAMETER StopRunningTraceDesk
Closes the TraceDesk window gracefully and stops its MCP helper before
replacing the bundle. Applies only to processes running from the destination.
#>
[CmdletBinding()]
param(
    [string]$ArtifactsDirectory = (Join-Path $PSScriptRoot 'artifacts'),
    [string]$Dotnet,
    [string]$Python = 'python',
    [string[]]$Source,
    [switch]$Incremental,
    [switch]$StopRunningTraceDesk
)

$ErrorActionPreference = 'Stop'
$timer = [Diagnostics.Stopwatch]::StartNew()
$mode = if ($Incremental) { 'Incremental' } else { 'Full' }
Write-Host "TraceDesk | Windows x64 | $mode build"
Write-Host '[1/4] Prepare build tools and folders'

function Stop-TraceDeskInBundle([string]$Directory) {
    $applications = @((Join-Path $Directory 'TraceDesk.exe'), (Join-Path $Directory 'TraceDesk.Avalonia.exe'))
    $mcpArgument = '(?:^|\s)(?:"--mcp"|--mcp)(?=\s|$)'
    $instances = Get-CimInstance Win32_Process -Filter "Name = 'TraceDesk.exe' OR Name = 'TraceDesk.Avalonia.exe'" |
        Where-Object { $_.ExecutablePath -in $applications } |
        Sort-Object { $_.CommandLine -cmatch $mcpArgument }

    foreach ($instance in $instances) {
        $process = Get-Process -Id $instance.ProcessId -ErrorAction SilentlyContinue
        if (!$process) { continue }
        try {
            # Recheck the process before touching it in case the original PID has been reused.
            if ($process.HasExited -or $process.Path -ne $instance.ExecutablePath -or
                [Math]::Abs(($process.StartTime - $instance.CreationDate).TotalMilliseconds) -ge 1) { continue }

            if (!$process.CloseMainWindow()) {
                if ($process.HasExited) { continue }
                if ($instance.CommandLine -cnotmatch $mcpArgument) {
                    throw "TraceDesk (PID $($instance.ProcessId)) has no window to close. Close that instance and retry."
                }
                $process.Kill()
            }
            if (!$process.WaitForExit(20000)) {
                throw "TraceDesk (PID $($instance.ProcessId)) did not exit. Close that instance and retry."
            }
        }
        finally {
            $process.Dispose()
        }
    }
}

$name = 'TraceDesk-win-x64'
$tools = Join-Path $PSScriptRoot '.tools'
$localDotnet = Join-Path $tools 'dotnet\dotnet.exe'
$localFeed = Join-Path $tools 'feed'
$localPackages = Join-Path $tools 'packages'
if (-not $Dotnet) {
    $Dotnet = if (Test-Path -LiteralPath $localDotnet -PathType Leaf) { $localDotnet } else { 'dotnet' }
}
$dotnetExe = Get-Command $Dotnet -CommandType Application | Select-Object -First 1 -ExpandProperty Source
$pythonExe = Get-Command $Python -CommandType Application | Select-Object -First 1 -ExpandProperty Source
if (-not $Source -and (Test-Path -LiteralPath $localFeed -PathType Container)) {
    $Source = @($localFeed)
}

$artifactsPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactsDirectory)
$artifacts = [IO.Directory]::CreateDirectory($artifactsPath)
$toolsDirectory = [IO.Directory]::CreateDirectory($tools)
foreach ($directory in @($artifacts, $toolsDirectory)) {
    if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "The build directory is a link: $($directory.FullName)"
    }
}
$target = Join-Path $artifacts.FullName $name
$id = [guid]::NewGuid().ToString('N').Substring(0, 12)
# Keep the publisher's nested MSBuild paths short, regardless of the destination.
$publishStage = Join-Path $toolsDirectory.FullName "avp-$id"
$installStage = Join-Path $artifacts.FullName ".avi-$id"
$rollbackPath = Join-Path $installStage 'rollback'
$restorePending = $false
$lock = [IO.File]::Open((Join-Path $artifacts.FullName ".$name.lock"), 'OpenOrCreate', 'ReadWrite', 'None')
$cacheLock = $null
$savedCliHome = $env:DOTNET_CLI_HOME
$savedPackages = $env:NUGET_PACKAGES
$savedNodeReuse = $env:MSBUILDDISABLENODEREUSE
$savedSharedCompilation = $env:UseSharedCompilation

try {
    $previous = Get-Item -LiteralPath $target -ErrorAction SilentlyContinue
    if ($previous -and (!$previous.PSIsContainer -or
            ($previous.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $previous.FullName -ne $target)) {
        throw "The bundle destination is not a regular directory: $target"
    }

    [IO.Directory]::CreateDirectory($publishStage) | Out-Null
    $installation = [IO.Directory]::CreateDirectory($installStage)
    if (($installation.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $installation.FullName -ne $installStage) {
        throw 'The installation staging directory is invalid.'
    }
    $bundlePath = Join-Path $installation.FullName $name
    if (-not $env:DOTNET_CLI_HOME) { $env:DOTNET_CLI_HOME = $tools }
    if (-not $env:NUGET_PACKAGES -and (Test-Path -LiteralPath $localPackages -PathType Container)) {
        $env:NUGET_PACKAGES = $localPackages
    }
    $env:MSBUILDDISABLENODEREUSE = '1'
    $env:UseSharedCompilation = 'false'
    $publishArgs = @((Join-Path $PSScriptRoot 'Publish-TraceDesk.Avalonia.py'),
        '--rid', 'win-x64', '--dotnet', $dotnetExe, '--output', $publishStage, '--bundle-directory', $bundlePath)
    if ($Incremental) {
        $cacheLock = [IO.File]::Open((Join-Path $toolsDirectory.FullName 'avc.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
        $publishArgs += @('--build-cache', (Join-Path $toolsDirectory.FullName 'avc'))
    }
    foreach ($feed in $Source) { $publishArgs += @('--source', $feed) }
    $buildLog = if ($VerbosePreference -eq 'Continue') { 'detailed' } else { 'compact' }
    $publishArgs += @('--build-log', $buildLog)
    Write-Host '[2/4] Build TraceDesk and its updater'
    & $pythonExe @publishArgs | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) { throw "TraceDesk build failed (exit code $LASTEXITCODE). See the error above." }

    Write-Host '[3/4] Check required files and calculate the TraceDesk.exe checksum'
    $bundle = Get-Item -LiteralPath $bundlePath
    if (!$bundle.PSIsContainer -or ($bundle.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $bundle.FullName -ne $bundlePath) {
        throw 'The published application directory is invalid.'
    }
    $executableName = 'TraceDesk.exe'
    foreach ($file in @($executableName, 'TraceDesk.dll', 'TraceDesk.Updater.exe', 'coreclr.dll', 'jq.exe',
            '.tracedesk-install-files', 'licenses\THIRD-PARTY-NOTICES.txt')) {
        if (!(Test-Path -LiteralPath (Join-Path $bundle.FullName $file) -PathType Leaf)) {
            throw "Missing application file: $file"
        }
    }
    $hash = (Get-FileHash -LiteralPath (Join-Path $bundle.FullName $executableName)).Hash
    $executable = Join-Path $target $executableName
    Write-Host '[4/4] Install and verify the new build'
    if ($previous) {
        if ($StopRunningTraceDesk) {
            Write-Host '      Closing TraceDesk and its MCP helper if running...'
            Stop-TraceDeskInBundle $target
        }
        $previous.Refresh()
        if (!$previous.Exists -or ($previous.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "The bundle destination changed during the build: $target"
        }
        try {
            Write-Host '      Moving the previous build aside for rollback...'
            [IO.Directory]::Move($target, $rollbackPath)
            $restorePending = $true
        }
        catch [IO.IOException] {
            $code = $_.Exception.GetBaseException().HResult -band 0xffff
            if (!$StopRunningTraceDesk -and $code -in 32, 33) {
                throw "The build directory is in use. Rerun with -StopRunningTraceDesk to close the TraceDesk processes in $target."
            }
            throw
        }
    }
    $installed = $false
    try {
        [IO.Directory]::Move($bundle.FullName, $target)
        $installed = $true
        if ((Get-FileHash -LiteralPath $executable).Hash -ne $hash) { throw 'The installed executable hash differs from the package.' }
        $restorePending = $false
    }
    catch {
        if ($installed) { [IO.Directory]::Move($target, $bundle.FullName) }
        if ($restorePending) {
            [IO.Directory]::Move($rollbackPath, $target)
            $restorePending = $false
            Write-Host 'Installation failed. Restored the previous build.' -ForegroundColor Yellow
        }
        throw
    }
}
finally {
    $env:DOTNET_CLI_HOME = $savedCliHome
    $env:NUGET_PACKAGES = $savedPackages
    $env:MSBUILDDISABLENODEREUSE = $savedNodeReuse
    $env:UseSharedCompilation = $savedSharedCompilation
    if ($cacheLock) { $cacheLock.Dispose() }
    $lock.Dispose()
    foreach ($path in @($publishStage, $installStage)) {
        if ($path -eq $installStage -and $restorePending) {
            Write-Warning "Could not restore the previous build. It is still available at $rollbackPath"
            continue
        }
        $stageDirectory = Get-Item -LiteralPath $path -ErrorAction SilentlyContinue
        if ($stageDirectory -and $stageDirectory.PSIsContainer -and $stageDirectory.FullName -eq $path -and
                $stageDirectory.Parent.FullName -eq [IO.Path]::GetDirectoryName($path) -and
                !($stageDirectory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            Remove-Item -LiteralPath $stageDirectory.FullName -Recurse -Force -Verbose:$false
        }
    }
}
Write-Host ('Build and installation completed in {0:N1} s.' -f $timer.Elapsed.TotalSeconds) -ForegroundColor Green
Write-Host 'Run TraceDesk:'
Write-Output $executable

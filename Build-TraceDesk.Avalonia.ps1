<#
.SYNOPSIS
Builds and installs the self-contained TraceDesk Avalonia Windows x64 bundle.
.DESCRIPTION
Requires PowerShell, Python 3.11+ and the .NET 10 SDK. By default the bundle
is installed in artifacts\TraceDesk-Avalonia-win-x64 relative to this script.
An existing bundle is kept as a backup beside the new one.
#>
[CmdletBinding()]
param(
    [string]$ArtifactsDirectory = (Join-Path $PSScriptRoot 'artifacts'),
    [string]$Dotnet,
    [string]$Python = 'python',
    [string[]]$Source
)

$ErrorActionPreference = 'Stop'
$name = 'TraceDesk-Avalonia-win-x64'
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
$extractStage = Join-Path $artifacts.FullName ".avx-$id"
$backup = Join-Path $artifacts.FullName ".$name.previous-$id"
$lock = [IO.File]::Open((Join-Path $artifacts.FullName ".$name.lock"), 'OpenOrCreate', 'ReadWrite', 'None')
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
    if (-not $env:DOTNET_CLI_HOME) { $env:DOTNET_CLI_HOME = $tools }
    if (-not $env:NUGET_PACKAGES -and (Test-Path -LiteralPath $localPackages -PathType Container)) {
        $env:NUGET_PACKAGES = $localPackages
    }
    $env:MSBUILDDISABLENODEREUSE = '1'
    $env:UseSharedCompilation = 'false'
    $publishArgs = @((Join-Path $PSScriptRoot 'Publish-TraceDesk.Avalonia.py'),
        '--rid', 'win-x64', '--dotnet', $dotnetExe, '--output', $publishStage)
    foreach ($feed in $Source) { $publishArgs += @('--source', $feed) }
    & $pythonExe @publishArgs
    if ($LASTEXITCODE -ne 0) { throw "Avalonia publish failed (exit code $LASTEXITCODE)." }

    $archives = @(Get-ChildItem -LiteralPath $publishStage -File -Filter 'TraceDesk-Avalonia-*-win-x64.zip')
    if ($archives.Count -ne 1) { throw 'Expected one Windows x64 archive from the publisher.' }
    Expand-Archive -LiteralPath $archives[0].FullName -DestinationPath $extractStage
    $bundle = Get-Item -LiteralPath (Join-Path $extractStage $name)
    if (!$bundle.PSIsContainer -or ($bundle.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $bundle.FullName -ne (Join-Path $extractStage $name)) {
        throw 'The extracted application directory is invalid.'
    }
    $executableName = 'TraceDesk.Avalonia.exe'
    foreach ($file in @($executableName, 'TraceDesk.Avalonia.dll', 'coreclr.dll', 'jq.exe', 'licenses\THIRD-PARTY-NOTICES.txt')) {
        if (!(Test-Path -LiteralPath (Join-Path $bundle.FullName $file) -PathType Leaf)) {
            throw "Missing application file: $file"
        }
    }
    $hash = (Get-FileHash -LiteralPath (Join-Path $bundle.FullName $executableName)).Hash
    $executable = Join-Path $target $executableName
    if ($previous) { [IO.Directory]::Move($target, $backup) }
    $installed = $false
    try {
        [IO.Directory]::Move($bundle.FullName, $target)
        $installed = $true
        if ((Get-FileHash -LiteralPath $executable).Hash -ne $hash) { throw 'The installed executable hash differs from the package.' }
    }
    catch {
        if ($installed) { [IO.Directory]::Move($target, $bundle.FullName) }
        if ($previous) { [IO.Directory]::Move($backup, $target) }
        throw
    }
    if ($previous) { Write-Host "Previous build: $backup" }
    Write-Output $executable
}
finally {
    $env:DOTNET_CLI_HOME = $savedCliHome
    $env:NUGET_PACKAGES = $savedPackages
    $env:MSBUILDDISABLENODEREUSE = $savedNodeReuse
    $env:UseSharedCompilation = $savedSharedCompilation
    $lock.Dispose()
    foreach ($path in @($publishStage, $extractStage)) {
        $stageDirectory = Get-Item -LiteralPath $path -ErrorAction SilentlyContinue
        if ($stageDirectory -and $stageDirectory.PSIsContainer -and $stageDirectory.FullName -eq $path -and
                $stageDirectory.Parent.FullName -eq [IO.Path]::GetDirectoryName($path) -and
                !($stageDirectory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            Remove-Item -LiteralPath $stageDirectory.FullName -Recurse -Force
        }
    }
}

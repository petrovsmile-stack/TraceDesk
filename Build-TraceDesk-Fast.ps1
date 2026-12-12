<#
.SYNOPSIS
Incrementally builds and installs the self-contained TraceDesk Windows x64 bundle.
.DESCRIPTION
Uses the same destination and installer as Build-TraceDesk.ps1. The first run
populates the build cache. Later runs reuse the previous compilation.
Use -Verbose to include the full .NET build log.
#>
[CmdletBinding()]
param(
    [string]$ArtifactsDirectory = (Join-Path $PSScriptRoot 'artifacts'),
    [string]$Dotnet,
    [string]$Python,
    [string[]]$Source,
    [switch]$StopRunningTraceDesk
)

& (Join-Path $PSScriptRoot 'Build-TraceDesk.ps1') -Incremental @PSBoundParameters

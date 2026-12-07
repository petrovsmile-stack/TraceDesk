[CmdletBinding()]
param([string]$Dotnet = 'dotnet', [switch]$NoRestore)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $dotnetExe = (Get-Command $Dotnet).Source
    $publishDir = Join-Path $PSScriptRoot 'artifacts\TraceDesk-WPF-win-x64'
    if (-not (Test-Path -LiteralPath '.tools\jq.exe')) {
        New-Item -ItemType Directory -Force .tools | Out-Null
        Invoke-WebRequest 'https://github.com/jqlang/jq/releases/download/jq-1.8.2/jq-windows-amd64.exe' -OutFile '.tools\jq.exe'
    }
    $expectedJq = 'A6FC67FEDAF9128A3309A1E2EBB8B986AECCF70122EE46D2CB4849E423F0C627'
    if ((Get-FileHash .tools\jq.exe).Hash -ne $expectedJq) { throw 'Incorrect jq binary hash.' }
    $publishArgs = @('publish','src\TraceDesk.Desktop','-c','Release','-o',$publishDir,
        '-p:AppHostRelativeDotNet=runtime','-m:1','-p:UseSharedCompilation=false')
    if ($NoRestore) { $publishArgs += '--no-restore' }
    & $dotnetExe @publishArgs
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    # Bundle the servicing version present in the selected x64 SDK.
    $root = Split-Path $dotnetExe
    $runtimeDir = Join-Path $publishDir 'runtime'
    foreach ($component in @('host\fxr','shared\Microsoft.NETCore.App','shared\Microsoft.WindowsDesktop.App')) {
        $source = Get-ChildItem -Directory (Join-Path $root $component) | Where-Object Name -match '^10\.0\.\d+$' |
            Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
        if (-not $source) { throw "Missing .NET 10 x64 component $component in $root" }
        $target = Join-Path $runtimeDir $component
        New-Item -ItemType Directory -Force $target | Out-Null
        $componentDir = Join-Path $target $source.Name
        robocopy $source.FullName $componentDir /E /R:0 /W:0 /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Failed to publish runtime component $component (robocopy $LASTEXITCODE)." }
    }
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE.txt'),(Join-Path $root 'ThirdPartyNotices.txt') -Destination $runtimeDir -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'licenses') -Destination $publishDir -Recurse -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $publishDir -Force
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archivePath = "$publishDir.zip"
    $pendingArchive = "$archivePath.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [System.IO.Compression.ZipFile]::CreateFromDirectory(
            $publishDir, $pendingArchive, [System.IO.Compression.CompressionLevel]::Fastest, $true)
        Move-Item -LiteralPath $pendingArchive -Destination $archivePath -Force
    }
    finally {
        if (Test-Path -LiteralPath $pendingArchive) { Remove-Item -LiteralPath $pendingArchive }
    }
    Write-Output (Join-Path $publishDir 'TraceDesk.exe')
}
finally { Pop-Location }

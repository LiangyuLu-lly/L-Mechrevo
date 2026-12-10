param(
    [Parameter(Mandatory = $true)]
    [string]$Dump,
    [string]$SymbolPath = "",
    [string]$Out = "",
    [switch]$Upload,
    [switch]$MicrosoftSymbols
)

$ErrorActionPreference = "Stop"
$repo = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$dumpPath = (Resolve-Path $Dump).Path
if (-not $Out) {
    $Out = [System.IO.Path]::ChangeExtension($dumpPath, ".symbolized.txt")
}
if (-not (Get-Command dotnet-dump -ErrorAction SilentlyContinue)) {
    throw "dotnet-dump is not installed. Run: dotnet tool install -g dotnet-dump"
}

$symbolDirs = New-Object System.Collections.Generic.List[string]
function Add-SymbolDir([string]$path) {
    if ($path -and (Test-Path $path)) {
        $full = (Resolve-Path $path).Path
        if (-not $symbolDirs.Contains($full)) {
            $symbolDirs.Add($full)
        }
    }
}
Add-SymbolDir $SymbolPath
Add-SymbolDir (Join-Path $repo "installer-src\files")
Add-SymbolDir (Join-Path $repo "ci-publish")
Add-SymbolDir (Join-Path $repo "tools\dev\wpf-p0\bin\Release\net10.0-windows10.0.19041.0")
Add-SymbolDir (Join-Path $repo "source\bin\MechrevoLite.Core\Release\net10.0-windows10.0.19041.0")

$commands = New-Object System.Collections.Generic.List[string]
foreach ($dir in $symbolDirs) {
    $commands.Add("setsymbolserver -directory `"$dir`"")
}
if ($MicrosoftSymbols) {
    $commands.Add("setsymbolserver -ms")
    $commands.Add("loadsymbols")
}
$commands.Add("clrstack -a")
$commands.Add("pe")
$commands.Add("clrmodules")
$commands.Add("threads")
$commands.Add("exit")

$arguments = @("analyze", $dumpPath)
foreach ($command in $commands) {
    $arguments += "-c"
    $arguments += $command
}

Write-Host "Analyzing $dumpPath"
Write-Host ("Symbol directories: " + ($(if ($symbolDirs.Count -eq 0) { "(none)" } else { $symbolDirs -join "; " })))
& dotnet-dump @arguments 2>&1 | Tee-Object -FilePath $Out
if ($LASTEXITCODE -ne 0) {
    throw "dotnet-dump exited with code $LASTEXITCODE"
}
Write-Host "Report: $Out"

if ($Upload) {
    $sha = (Get-FileHash -Path $dumpPath -Algorithm SHA256).Hash
    $cred = Get-Credential -UserName "lmadmin" -Message "stats.l-mechrevo.cn admin"
    $text = Get-Content -Path $Out -Raw
    $response = Invoke-RestMethod -Uri "https://stats.l-mechrevo.cn/admin/crash-report-upload.php" `
        -Method Post -Credential $cred -Body @{ sha = $sha; report = $text }
    if (-not $response.ok) {
        throw "Report upload failed: $($response.error)"
    }
    Write-Host "Report uploaded for $sha"
}

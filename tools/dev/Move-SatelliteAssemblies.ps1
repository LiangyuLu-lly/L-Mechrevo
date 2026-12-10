param(
    [Parameter(Mandatory = $true)]
    [string]$Root
)

$ErrorActionPreference = 'Stop'
$rootPath = [System.IO.Path]::GetFullPath($Root)
if (-not [System.IO.Directory]::Exists($rootPath)) {
    throw "Satellite output directory does not exist: $rootPath"
}
$languageRoot = Join-Path $rootPath 'Language'
$appAssemblies = @(Get-ChildItem -LiteralPath $rootPath -File -Filter '*.dll' |
    Where-Object { $_.Name -notlike '*.resources.dll' } |
    ForEach-Object { $_.BaseName })

foreach ($cultureDir in Get-ChildItem -LiteralPath $rootPath -Directory) {
    if ($cultureDir.Name -eq 'Language') { continue }
    try {
        $culture = [System.Globalization.CultureInfo]::GetCultureInfo($cultureDir.Name)
    }
    catch {
        continue
    }
    if ([string]::IsNullOrWhiteSpace($culture.Name)) { continue }

    $satellites = @(Get-ChildItem -LiteralPath $cultureDir.FullName -File -Filter '*.resources.dll')
    $applicationSatellites = @($satellites | Where-Object {
        $satelliteName = $_.Name -replace '\.resources\.dll$', ''
        $appAssemblies -contains $satelliteName
    })
    if ($applicationSatellites.Count -eq 0) { continue }

    $destination = Join-Path $languageRoot $culture.Name
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    foreach ($satellite in $satellites) {
        Move-Item -LiteralPath $satellite.FullName -Destination (Join-Path $destination $satellite.Name) -Force
    }
    if (-not (Get-ChildItem -LiteralPath $cultureDir.FullName -Force)) {
        Remove-Item -LiteralPath $cultureDir.FullName -Force
    }
}

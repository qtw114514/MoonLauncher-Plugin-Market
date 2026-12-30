param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'
$buildDir = Join-Path $Root 'artifacts/build'
$payloadDir = Join-Path $Root 'artifacts/payload'
New-Item -ItemType Directory -Force -Path $payloadDir | Out-Null

$dllSource = Join-Path $buildDir 'MoonLauncher.BedrockExtension.dll'
$manifestSource = Join-Path $Root 'manifest.template.json'
if (-not (Test-Path $dllSource)) { throw "Missing build output: $dllSource" }

Copy-Item -LiteralPath $dllSource -Destination (Join-Path $payloadDir 'MoonLauncher.BedrockExtension.dll') -Force
Copy-Item -LiteralPath $manifestSource -Destination (Join-Path $payloadDir 'manifest.json') -Force

$items = @(Get-ChildItem -LiteralPath $payloadDir -Force)
$names = @($items | ForEach-Object { $_.Name } | Sort-Object)
$expected = @('manifest.json', 'MoonLauncher.BedrockExtension.dll') | Sort-Object
if ($items.Count -ne 2 -or ($names -join '|') -ne ($expected -join '|')) {
    throw "Unexpected files in payload: $($names -join ', ')"
}

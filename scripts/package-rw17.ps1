param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$RimWorldDir = '',
    [string]$HarmonyDir = '',
    [string]$DotNet = '',
    [switch]$SkipBuild
)

# RCLE - build and copy the RimWorld 1.7 assemblies into rimworld-mods/AI_TranslationCore/1.7/Assemblies.
# The 1.5/1.6 legacy assemblies are left untouched.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $SkipBuild) {
    $argsList = @('-Configuration', $Configuration, '-ErrorAction', 'Stop')
    if ($RimWorldDir) { $argsList += @('-RimWorldDir', $RimWorldDir) }
    if ($HarmonyDir) { $argsList += @('-HarmonyDir', $HarmonyDir) }
    if ($DotNet) { $argsList += @('-DotNet', $DotNet) }
    & (Join-Path $PSScriptRoot 'build-rw17.ps1') @argsList
    if ($LASTEXITCODE -ne 0) { throw "build failed with exit code $LASTEXITCODE" }
}
$binDir = Join-Path $root "RimWorld-Auto-AI-Translation_Core\bin\$Configuration-RW17"
$target = Join-Path $root 'rimworld-mods\AI_TranslationCore\1.7\Assemblies'
New-Item -ItemType Directory -Force -Path $target | Out-Null

$dll = Join-Path $binDir 'RimWorld_Auto_AI_Translation_Core.dll'
if (-not (Test-Path $dll)) { throw "built assembly not found: $dll (run build-rw17.ps1 first)" }
Copy-Item $dll (Join-Path $target 'RimWorld_Auto_AI_Translation_Core.dll') -Force

$newtonsoft = Join-Path $binDir 'Newtonsoft.Json.dll'
if (-not (Test-Path $newtonsoft)) {
    $candidates = @(
        (Join-Path $env:USERPROFILE '.nuget\packages\newtonsoft.json\13.0.4\lib\net6.0\Newtonsoft.Json.dll'),
        (Join-Path $env:USERPROFILE '.nuget\packages\newtonsoft.json\13.0.4\lib\netstandard2.0\Newtonsoft.Json.dll')
    ) | Where-Object { Test-Path $_ }
    if ($candidates.Count -eq 0) { throw 'Newtonsoft.Json.dll 13.0.4 not found (run dotnet restore on the RW17/test project).' }
    $newtonsoft = $candidates[0]
}
Copy-Item $newtonsoft (Join-Path $target 'Newtonsoft.Json.dll') -Force
Write-Host "Packaged RW1.7 assemblies -> $target"
Get-ChildItem $target | Select-Object Name, Length | Format-Table -AutoSize

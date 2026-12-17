param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$RimWorldDir = '',
    [string]$HarmonyDir = '',
    [string]$DotNet = ''
)

# RCLE - build RimWorld 1.7 target (net10.0).
# Overrides (all optional): -RimWorldDir, -HarmonyDir, -DotNet, or env RCLE_RIMWORLD_DIR / RCLE_HARMONY_DIR / RCLE_DOTNET.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if (-not $DotNet) {
    $candidates = @($env:RCLE_DOTNET, (Join-Path $root '..\.dotnet\dotnet.exe'), 'C:\Program Files\dotnet\dotnet.exe') | Where-Object { $_ -and (Test-Path $_) }
    if ($candidates.Count -eq 0) { throw 'dotnet SDK 10 not found. Pass -DotNet <path-to-dotnet.exe> (RimWorld 1.7 needs the .NET 10 SDK).' }
    $DotNet = $candidates[0]
}
if (-not $RimWorldDir) {
    $candidates = @($env:RCLE_RIMWORLD_DIR, 'F:\SteamLibrary\steamapps\common\RimWorld') | Where-Object { $_ -and (Test-Path (Join-Path $_ 'Assembly-CSharp.dll')) }
    if ($candidates.Count -eq 0) { throw 'RimWorld 1.7 folder not found. Pass -RimWorldDir <game root containing Assembly-CSharp.dll>.' }
    $RimWorldDir = $candidates[0]
}
if (-not $HarmonyDir) {
    $candidates = @($env:RCLE_HARMONY_DIR, (Join-Path $env:USERPROFILE '..\..\..\..\..\SteamLibrary'), '')
    $harmonyCandidates = @()
    if ($env:RCLE_HARMONY_DIR) { $harmonyCandidates += $env:RCLE_HARMONY_DIR }
    $steamRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $RimWorldDir))
    $harmonyCandidates += (Join-Path $steamRoot 'workshop\content\294100\2009463077\1.7\Assemblies')
    $harmonyCandidates += 'F:\SteamLibrary\steamapps\workshop\content\294100\2009463077\1.7\Assemblies'
    $found = $harmonyCandidates | Where-Object { $_ -and (Test-Path (Join-Path $_ '0Harmony.dll')) } | Select-Object -First 1
    if (-not $found) { throw 'Harmony 1.7 assemblies not found. Pass -HarmonyDir <folder containing 0Harmony.dll of the Harmony mod 1.7 build>.' }
    $HarmonyDir = $found
}

$proj = Join-Path $root 'RimWorld-Auto-AI-Translation_Core\RimWorld-Auto-AI-Translation_Core.RW17.csproj'
Write-Host "RCLE build: $proj"
Write-Host "  Configuration : $Configuration"
Write-Host "  RimWorld      : $RimWorldDir"
Write-Host "  Harmony 1.7   : $HarmonyDir"
Write-Host "  dotnet        : $DotNet"

& $DotNet build $proj -c $Configuration -v:minimal -nologo "-p:RimWorld17Dir=$RimWorldDir" "-pHarmony17Dir=$HarmonyDir"
exit $LASTEXITCODE

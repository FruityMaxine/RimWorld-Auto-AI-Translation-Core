param(
    [string]$Filter = '',
    [switch]$NoBuild,
    [string]$DotNet = '',
    [string]$Logger = ''
)

# RCLE - run the xUnit test suite (net10.0). Examples:
#   .\scripts\run-tests.ps1
#   .\scripts\run-tests.ps1 -Filter FullyQualifiedName~Glossary
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $DotNet) {
    $candidates = @($env:RCLE_DOTNET, (Join-Path $root '..\.dotnet\dotnet.exe'), 'C:\Program Files\dotnet\dotnet.exe') | Where-Object { $_ -and (Test-Path $_) }
    if ($candidates.Count -eq 0) { throw 'dotnet SDK 10 not found. Pass -DotNet <path>.' }
    $DotNet = $candidates[0]
}
$proj = Join-Path $root 'tests\RCLE.Tests\RCLE.Tests.csproj'
$argsList = @('test', $proj, '-c', 'Release', '-v:minimal', '-nologo')
if ($Filter) { $argsList += @('--filter', $Filter) }
if ($NoBuild) { $argsList += '--no-build' }
if ($Logger) { $argsList += @('--logger', $Logger) }
& $DotNet @argsList
exit $LASTEXITCODE

# Builds from scratch and runs every scenario with and without WhyNull.
#   .\test.ps1                 .NET Framework 4.8 and .NET 10
#   .\test.ps1 -Net11          .NET 11 (uses the SDK in the local .dotnet folder)
#   .\test.ps1 -RuntimeAsync   .NET 11 with the new runtime async
param([switch]$Net11, [switch]$RuntimeAsync, [string]$Configuration = 'Release')

$env:MSBUILDDISABLENODEREUSE = '1'
$dotnet = 'dotnet'
$options = @('-c', $Configuration, '--nologo', '-v', 'q')
if ($Net11 -or $RuntimeAsync) {
    $dotnet = Join-Path $PSScriptRoot '.dotnet\dotnet.exe'
    $env:DOTNET_ROOT = Join-Path $PSScriptRoot '.dotnet'
    $options += @('-p:Net11=true', '-f', 'net11.0')
}
if ($RuntimeAsync) { $options += '-p:RuntimeAsync=true' }

$tests = Join-Path $PSScriptRoot 'tests\WhyNull.Tests'
$output = @(& $dotnet build $tests --no-incremental @options 2>&1 | ForEach-Object { "$_" })
if ($LASTEXITCODE -eq 0) {
    $output += @(& $dotnet test $tests --no-build --logger 'console;verbosity=normal' @options 2>&1 | ForEach-Object { "$_" })
}
$failed = $LASTEXITCODE
if ($Net11 -or $RuntimeAsync) { Remove-Item Env:\DOTNET_ROOT }

$output | Where-Object { $_ -match 'error |warning WhyNull|DIFF |^\s+Failed |System\.\w*Exception|^\s+(Passed|Failed): |^Test run for' -and $_ -notmatch '^\[xUnit' } |
    ForEach-Object { $_ -replace 'WhyNull\.Tests\.ScenarioTests\.Behaves_the_same_and_names_the_null', '' }
exit $failed

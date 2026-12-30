# Processes the real C# compiler (Roslyn) and Newtonsoft.Json with WhyNull and checks that:
#   1. their output is byte-for-byte identical to the original libraries
#   2. ILVerify finds no new problems in the changed DLLs
# It also measures how much slower they become.
param([int]$Rounds = 16, [int]$Repeats = 3, [switch]$SkipVerify)

$env:MSBUILDDISABLENODEREUSE = '1'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$work = Join-Path $root 'artifacts\real-libraries'
$plain = Join-Path $work 'plain'
$woven = Join-Path $work 'woven'
$weaver = Join-Path $work 'weaver'
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue

dotnet publish (Join-Path $PSScriptRoot 'Workload') -c Release -o $plain --nologo -v q
if ($LASTEXITCODE) { exit 1 }
dotnet publish (Join-Path $PSScriptRoot 'WeaveFiles') -c Release -o $weaver --nologo -v q
if ($LASTEXITCODE) { exit 1 }
Copy-Item $plain $woven -Recurse

$libraries = 'Microsoft.CodeAnalysis.dll', 'Microsoft.CodeAnalysis.CSharp.dll', 'Newtonsoft.Json.dll'
$runtime = Split-Path (dotnet --list-runtimes | Where-Object { $_ -match '^Microsoft\.NETCore\.App 10\.' } | Select-Object -Last 1 | ForEach-Object { $_ -replace '^Microsoft\.NETCore\.App (\S+) \[(.+)\]$', '$2\$1\x' })

Write-Output '--- weaving'
dotnet (Join-Path $weaver 'WeaveFiles.dll') "$plain;$runtime" @($libraries | ForEach-Object { Join-Path $woven $_ })

if (-not $SkipVerify) {
    Write-Output '--- ILVerify'
    $tools = Join-Path $work 'tools'
    dotnet tool install dotnet-ilverify --version 10.0.16 --tool-path $tools | Out-Null
    foreach ($library in $libraries) {
        $errors = foreach ($folder in $plain, $woven) {
            $lines = & (Join-Path $tools 'ilverify.exe') (Join-Path $folder $library) -r "$runtime\*.dll" -r "$folder\*.dll" 2>&1 | ForEach-Object { "$_" }
            # Offsets move when code is added, so compare only the kind of error and the method.
            , @($lines | Where-Object { $_ -match '^\[IL\]' } | ForEach-Object { $_ -replace '\[offset 0x[0-9A-F]+\]', '' -replace [regex]::Escape($folder), '' })
        }
        $new = @(Compare-Object @($errors[0] | Sort-Object -Unique) @($errors[1] | Sort-Object -Unique) | Where-Object SideIndicator -eq '=>')
        Write-Output ("{0}: {1} messages before, {2} after, {3} new" -f $library, $errors[0].Count, $errors[1].Count, $new.Count)
        $new | Select-Object -First 5 | ForEach-Object { '   ' + $_.InputObject }
    }
}

Write-Output '--- running (name | output hash | first round ms | steady round ms)'
$sources = Join-Path $root 'tests\TestCases'
$results = for ($i = 0; $i -lt $Repeats; $i++) {
    foreach ($folder in 'plain', 'woven') {
        dotnet (Join-Path (Join-Path $work $folder) 'Workload.dll') $sources $Rounds | ForEach-Object {
            $p = $_ -split '\|'
            Write-Host "$folder  $_"
            [pscustomobject]@{ Folder = $folder; Name = $p[0]; Hash = $p[1]; First = [double]$p[2]; Steady = [double]$p[3] }
        }
    }
}
foreach ($group in $results | Group-Object Name) {
    $median = { param($folder, $column) $v = @($group.Group | Where-Object Folder -eq $folder | ForEach-Object $column | Sort-Object); $v[[int][math]::Floor($v.Count / 2)] }
    $same = @($group.Group.Hash | Select-Object -Unique).Count -eq 1
    $first = 100 * ((& $median 'woven' 'First') / (& $median 'plain' 'First') - 1)
    $steady = 100 * ((& $median 'woven' 'Steady') / (& $median 'plain' 'Steady') - 1)
    Write-Output ("{0}: identical output = {1}, first round {2:+0.0;-0.0}%, steady {3:+0.0;-0.0}%" -f $group.Name, $same, $first, $steady)
}

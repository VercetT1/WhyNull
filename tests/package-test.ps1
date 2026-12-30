# Packs WhyNull and installs it the way a user would, in new projects outside this repository.
$ErrorActionPreference = 'Continue'
$env:MSBUILDDISABLENODEREUSE = '1'
$root = Split-Path $PSScriptRoot
$work = Join-Path $env:TEMP 'WhyNull-package-test'
$script:problems = 0

function Check([string]$what, [bool]$ok, [string]$details = '') {
    if ($ok) { Write-Output "PASS  $what" } else { Write-Output "FAIL  $what  $details"; $script:problems++ }
}

Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $work | Out-Null
dotnet pack (Join-Path $root 'src\WhyNull') -c Release --nologo -v q
$package = Get-Item (Join-Path $root 'artifacts\WhyNull.*.nupkg') | Sort-Object LastWriteTime | Select-Object -Last 1
$version = $package.BaseName -replace '^WhyNull\.', ''

# A private package cache, so that an older build of the same version is never used by mistake.
$env:NUGET_PACKAGES = Join-Path $work 'packages'
Set-Content (Join-Path $work 'nuget.config') @"
<configuration><packageSources><clear />
  <add key="local" value="$($package.DirectoryName)" />
  <add key="nuget" value="https://api.nuget.org/v3/index.json" />
</packageSources></configuration>
"@

$code = @'
using System;
public class Order { public Customer Customer { get; set; } }
public class Customer { public Address Address { get; set; } }
public class Address { public string City { get; set; } }
public static class Program
{
    static string GetCity(Order order) => order.Customer.Address.City.ToUpper();
    public static void Main()
    {
        try { GetCity(new Order { Customer = new Customer() }); }
        catch (NullReferenceException ex) { Console.WriteLine(ex.Message); }
    }
}
'@
$expected = 'order.Customer.Address was null when reading City'

# ---- modern project files
foreach ($framework in 'net48', 'net10.0') {
    foreach ($debugType in 'portable', 'embedded', 'none') {
        $folder = Join-Path $work "$framework-$debugType"
        New-Item -ItemType Directory $folder | Out-Null
        Set-Content (Join-Path $folder 'Program.cs') $code
        Set-Content (Join-Path $folder 'App.csproj') @"
<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>$framework</TargetFramework><DebugType>$debugType</DebugType></PropertyGroup>
<ItemGroup><PackageReference Include="WhyNull" Version="$version" /></ItemGroup></Project>
"@
        $build = dotnet build $folder -c Release --nologo -v m 2>&1 | Out-String
        $exe = Join-Path $folder "bin\Release\$framework\App.exe"
        $result = if (Test-Path $exe) { & $exe } else { $build }
        Check "$framework, $debugType PDB" ($result -eq $expected) "$result"
    }
}

$folder = Join-Path $work 'net10.0-portable'
Check 'no extra DLL in the output' (@(Get-ChildItem (Join-Path $folder 'bin\Release\net10.0') -Filter *.dll).Count -eq 1)

$again = dotnet build $folder -c Release --nologo -v n 2>&1 | Out-String
Check 'second build does not process the DLL twice' ($again -match 'already processed' -and (& (Join-Path $folder 'bin\Release\net10.0\App.exe')) -eq $expected)

dotnet publish $folder -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:PublishReadyToRun=true -o (Join-Path $folder 'pub') --nologo -v q 2>&1 | Out-Null
$result = & (Join-Path $folder 'pub\App.exe')
Check 'single file + ReadyToRun publish' ($result -eq $expected) "$result"

dotnet build $folder -c Release --nologo -v q -p:WhyNullEnabled=false 2>&1 | Out-Null
$result = & (Join-Path $folder 'bin\Release\net10.0\App.exe')
Check 'WhyNullEnabled=false turns it off' ($result -like 'Object reference*') "$result"

# ---- old Visual Studio project file: .NET Framework 4.8, packages.config, Windows PDB, strong name
$folder = Join-Path $work 'OldStyle'
New-Item -ItemType Directory $folder | Out-Null
Set-Content (Join-Path $folder 'Program.cs') $code
$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider 2048
[IO.File]::WriteAllBytes((Join-Path $folder 'key.snk'), $rsa.ExportCspBlob($true))
Set-Content (Join-Path $folder 'packages.config') "<packages><package id=`"WhyNull`" version=`"$version`" targetFramework=`"net48`" developmentDependency=`"true`" /></packages>"
$targets = Join-Path $env:NUGET_PACKAGES "whynull\$version\build\WhyNull.targets"
Set-Content (Join-Path $folder 'OldStyle.csproj') @"
<?xml version="1.0" encoding="utf-8"?>
<Project ToolsVersion="15.0" DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
  <PropertyGroup>
    <Configuration>Release</Configuration><Platform>AnyCPU</Platform><OutputType>Exe</OutputType>
    <AssemblyName>OldStyle</AssemblyName><RootNamespace>OldStyle</RootNamespace><TargetFrameworkVersion>v4.8</TargetFrameworkVersion>
    <OutputPath>bin\</OutputPath><DebugType>full</DebugType><DebugSymbols>true</DebugSymbols><Optimize>true</Optimize>
    <SignAssembly>true</SignAssembly><AssemblyOriginatorKeyFile>key.snk</AssemblyOriginatorKeyFile>
  </PropertyGroup>
  <ItemGroup><Reference Include="System" /></ItemGroup>
  <ItemGroup><Compile Include="Program.cs" /><None Include="packages.config" /></ItemGroup>
  <Import Project="`$(MSBuildToolsPath)\Microsoft.CSharp.targets" />
  <Import Project="$targets" />
</Project>
"@
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuilds = @(& $vswhere -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe')
foreach ($msbuild in $msbuilds) {
    Remove-Item (Join-Path $folder 'bin'), (Join-Path $folder 'obj') -Recurse -Force -ErrorAction SilentlyContinue
    $build = & $msbuild (Join-Path $folder 'OldStyle.csproj') /nologo /v:m /nr:false 2>&1 | Out-String
    $exe = Join-Path $folder 'bin\OldStyle.exe'
    $result = if (Test-Path $exe) { & $exe } else { $build }
    $name = ($msbuild -split '\\')[3]
    Check "old project file, Visual Studio $name MSBuild" ($result -eq $expected) "$result"
    $sn = Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft SDKs\Windows" -Recurse -Filter sn.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($sn -and (Test-Path $exe)) {
        $verify = & $sn.FullName -q -vf $exe 2>&1 | Out-String
        Check "   strong name is still valid" ($LASTEXITCODE -eq 0) $verify
    }
}

Remove-Item Env:\NUGET_PACKAGES
Write-Output "$($package.Name), $([math]::Round($package.Length / 1KB)) KB, $script:problems problems"
exit $script:problems

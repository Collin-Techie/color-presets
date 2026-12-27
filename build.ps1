# Builds dist\ColorPresets.exe and dist\ColorPresetsSetup.exe with the compiler that ships with Windows.
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot 'src'; $dist = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$common = '/nologo','/optimize','/platform:x64','/target:winexe',"/win32icon:$src\app.ico","/lib:$fw\WPF",'/r:PresentationFramework.dll','/r:PresentationCore.dll','/r:WindowsBase.dll','/r:System.Xaml.dll','/r:UIAutomationProvider.dll','/r:UIAutomationTypes.dll'
& "$fw\csc.exe" $common "/out:$dist\ColorPresets.exe" "/resource:$src\ui.xaml,ui.xaml" "$src\App.cs"
if ($LASTEXITCODE) { exit 1 }
& "$fw\csc.exe" $common "/out:$dist\ColorPresetsSetup.exe" "/resource:$src\setup.xaml,setup.xaml" "/resource:$dist\ColorPresets.exe,ColorPresets.exe" "$src\Setup.cs"
if ($LASTEXITCODE) { exit 1 }
Get-ChildItem $dist | Select-Object Name, Length

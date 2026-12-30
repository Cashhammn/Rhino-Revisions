[CmdletBinding()]
param(
    [switch]$TestHost,
    [switch]$TestView,
    [string]$RhinoSystem = "$env:ProgramFiles\Rhino 9\System"
)
$ErrorActionPreference = 'Stop'
$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $framework 'csc.exe'
$common = Join-Path $RhinoSystem 'RhinoCommon.dll'
if (!(Test-Path -LiteralPath $common)) { throw "Missing Rhino 9 SDK at $common." }
if ([Reflection.AssemblyName]::GetAssemblyName($common).Version.Major -ne 9) { throw 'This plug-in targets Rhino 9 only.' }
$out = Join-Path $PSScriptRoot 'dist'
if ($TestView -or $TestHost) { $out = Join-Path $PSScriptRoot 'build' }
[void][IO.Directory]::CreateDirectory($out)
$file = Join-Path $out 'RhinoTimeMachine.rhp'
$opts = @('/nologo','/optimize+','/codepage:65001','/langversion:5',"/reference:$common",
    "/reference:$framework\WPF\WindowsBase.dll", "/reference:$framework\WPF\PresentationFramework.dll",
    "/reference:$framework\WPF\PresentationCore.dll", '/reference:System.Xaml.dll','/reference:System.Drawing.dll',
    '/reference:System.Xml.Linq.dll','/reference:System.Windows.Forms.dll','/reference:System.Runtime.dll')
$files = @(Get-ChildItem -LiteralPath "$PSScriptRoot\src" -Filter '*.cs' | ForEach-Object FullName)
foreach ($resource in (Get-ChildItem -LiteralPath "$PSScriptRoot\src" -Filter '*.xaml')) {
    $opts += "/resource:$($resource.FullName),$($resource.Name)"
}
if ($TestHost) {
    $opts += "/reference:$RhinoSystem\RhinoWindows.dll"
    $files += "$PSScriptRoot\tests\PluginSmoke.cs"
    $files += "$PSScriptRoot\tests\ComparisonTests.cs"
    $files += "$PSScriptRoot\tests\FaceTests.cs"
    $files += "$PSScriptRoot\tests\SampleDesign.cs"
    $files += "$PSScriptRoot\tests\ViewSmoke.cs"
    $file = Join-Path $out 'TimeMachineTests.rhp'
}
if ($TestView) {
    $files += "$PSScriptRoot\tests\ViewSmoke.cs"
    $file = Join-Path $out 'ViewSmoke.exe'
    $opts += @('/target:exe','/main:ViewSmoke')
} else { $opts += '/target:library' }
& $csc @opts "/out:$file" @files
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
Write-Host "Built $file"
if (!$TestView -and !$TestHost) {
    $staging = Join-Path $PSScriptRoot ("build\yak-" + [guid]::NewGuid().ToString("N"))
    [void][IO.Directory]::CreateDirectory($staging)
    Copy-Item -LiteralPath $file,"$PSScriptRoot\manifest.yml" -Destination $staging
    Push-Location -LiteralPath $staging
    try {
        & "$RhinoSystem\Yak.exe" build --platform win
        if ($LASTEXITCODE -ne 0) { throw 'Yak build failed.' }
        $yak = Get-ChildItem -LiteralPath $staging -Filter '*-rh9*-win.yak'
        if (!$yak) { throw 'Expected a Rhino 9 Windows package.' }
        Copy-Item -LiteralPath $yak.FullName -Destination $out
    } finally { Pop-Location }
}

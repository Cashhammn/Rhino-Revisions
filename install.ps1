# Current user's Rhino 9 only. Only migrate cached .rhp paths for known releases.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$version = '1.0.1'
$previous = @('0.1.0', '0.2.0', '0.2.1', '0.2.2', '0.3.0', '0.3.1', '0.4.0', '0.4.1', '0.4.2', '0.4.3', '0.4.4', '0.4.5', '0.4.6', '0.4.7', '0.4.8', '0.5.0', '0.5.1', '1.0.0')
$yak = Join-Path $env:ProgramFiles 'Rhino 9\System\Yak.exe'
$root = Join-Path $env:APPDATA 'McNeel\Rhinoceros\packages\9.0\RhinoTimeMachine'
$target = Join-Path $root "$version\RhinoTimeMachine.rhp"
$old = $previous | ForEach-Object { Join-Path $root "$_\RhinoTimeMachine.rhp" }
$key = 'HKCU:\Software\McNeel\Rhinoceros\9.0\Plug-Ins\43eb1dd0-1447-48be-9d53-b6839c8ea22c\PlugIn'
$file = Join-Path $PSScriptRoot "dist\rhinotimemachine-$version-rh9_0-win.yak"
$expected = (Get-FileHash -LiteralPath "$PSScriptRoot\dist\RhinoTimeMachine.rhp").Hash
if (Get-Process -Name Rhino -ErrorAction SilentlyContinue) {
    Write-Warning 'The active Rhino session is unchanged. Load the update on the next start.'
}
$active = if (Test-Path -LiteralPath "$root\manifest.txt") { (Get-Content -LiteralPath "$root\manifest.txt" -Raw).Trim() }
if ($active -and $active -ne $version -and $active -notin $previous) { throw "Another installed version is active: $active" }
if ($active -ne $version -or !(Test-Path -LiteralPath $target)) {
    & $yak install $file
    if ($LASTEXITCODE) { throw 'Yak installation failed.' }
}
if ((Get-FileHash -LiteralPath $target).Hash -ne $expected) { throw 'Package content does not match the local release.' }
if (Test-Path -LiteralPath $key) {
    $registered = Get-ItemPropertyValue -LiteralPath $key -Name FileName -ErrorAction SilentlyContinue
    if ($registered -in $old) {
        Set-ItemProperty -LiteralPath $key -Name FileName -Value $target
        if ((Get-ItemPropertyValue -LiteralPath $key -Name FileName) -ne $target) { throw 'Plugin path update failed.' }
        Write-Output "Updated Rhino Revisions from $registered"
    } elseif ($registered -and $registered -ne $target) {
        throw "Another manual installation is registered at $registered"
    }
}
Write-Output "Rhino Revisions installed for Rhino 9: $target"

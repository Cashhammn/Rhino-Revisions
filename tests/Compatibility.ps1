# Check the production RHP without registering a plug-in or starting Rhino.
[CmdletBinding()]
param([string]$RhinoSystem = "$env:ProgramFiles\Rhino 9\System")
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
$rhp = Join-Path $root 'dist\RhinoTimeMachine.rhp'
$compat = Join-Path $RhinoSystem 'Compat.exe'
$mscorlib = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\mscorlib.dll"
$version = [Reflection.AssemblyName]::GetAssemblyName($rhp).Version.ToString(3)
$package = Join-Path $root "dist\rhinotimemachine-$version-rh9_0-win.yak"
$zip = [IO.Compression.ZipFile]::OpenRead($package)
try {
    if ($zip.Entries.Count -ne 2 -or !$zip.GetEntry('manifest.yml')) { throw "Unexpected files in $package" }
    $stream = $zip.GetEntry('RhinoTimeMachine.rhp').Open()
    try {
        if ((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath $rhp).Hash) {
            throw 'Packaged RHP differs from the binary under test.'
        }
    } finally { $stream.Dispose() }
} finally { $zip.Dispose() }
Write-Output "PASS $version package contents and minimum Rhino 9.0 Windows tag"

function Test-RhinoReference([string]$reference, [string]$target) {
    $sdk = [Reflection.AssemblyName]::GetAssemblyName($reference).Version
    if ($sdk.Major -ne 9) { throw "Expected Rhino 9, found $sdk" }
    & $compat -q --check-access $rhp $reference $mscorlib
    if ($LASTEXITCODE -ne 0) { throw "RhinoCommon API mismatch: $sdk $target" }

    # A separate context is needed for each RhinoCommon version. Only run
    # managed method binding here. Native rendering is covered by HostSmoke.
    $context = [Runtime.Loader.AssemblyLoadContext]::new("Rhino $sdk $target", $true)
    try {
        $api = $context.LoadFromAssemblyPath($reference)
        $plugin = $context.LoadFromAssemblyPath($rhp)
        $dependency = $plugin.GetReferencedAssemblies() | Where-Object Name -eq 'RhinoCommon'
        if ($dependency.Version -ne [version]'9.0.26300.9401') { throw "Unexpected RhinoCommon reference: $dependency" }
        $model = $plugin.GetType('RhinoTimeMachine.ModelComparison', $true)
        $reader = $model.GetField('FileColor', [Reflection.BindingFlags]'Static,NonPublic').GetValue($null)
        $expected = if ($sdk.Minor -eq 0) { 'FileColor90' } else { 'DrawColor' }
        if ($reader.Method.Name -ne $expected -or $reader.Method.GetParameters()[-1].ParameterType.Assembly -ne $api) {
            throw "Wrong file color binding for RhinoCommon $sdk"
        }
        Write-Output "PASS RhinoCommon $sdk $target API and $expected binding"
    } finally { $context.Unload() }
}

foreach ($release in '9.0','9.1') {
    foreach ($framework in 'net48','net8.0') {
        $ref = & "$root\tools\Get-RhinoSdk.ps1" -Release $release -Framework $framework
        Test-RhinoReference $ref $framework
    }
}
Test-RhinoReference (Resolve-Path "$RhinoSystem\RhinoCommon.dll").Path 'installed Framework'
Test-RhinoReference (Resolve-Path "$RhinoSystem\netcore\RhinoCommon.dll").Path 'installed .NET'

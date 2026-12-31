# Pin the first public Rhino 9 SDK so an installed service release cannot
# silently raise the minimum version of our .rhp or its Yak distribution.
[CmdletBinding()]
param(
    [ValidateSet('RhinoCommon','RhinoWindows')][string]$Assembly = 'RhinoCommon',
    [ValidateSet('9.0','9.1')][string]$Release = '9.0',
    [ValidateSet('net48','net8.0')][string]$Framework = 'net48'
)
$ErrorActionPreference = 'Stop'
if ($Assembly -eq 'RhinoWindows') {
    if ($Release -ne '9.0' -or $Framework -ne 'net48') { throw 'RhinoWindows is only needed for the 9.0 test host.' }
    $version = '9.0.26300.9401'
    $sha = 'E58E8B3E97C0E01105F916B44C536357B12D33944692B951615085E35FCEC232'
} elseif ($Release -eq '9.0') {
    $version = '9.0.26300.9401'
    $sha = 'B05144AF5CA52FAB255AC4F2A42AE1FA5BA355D6A9B745823D9213013B9F50ED'
} else {
    $version = '9.1.26315.13001'
    $sha = '7067C49023F472DE93C11C04673AF424A762B3D966E40F5434C5726025E2C76F'
}
$cache = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\build\sdk'))
$id = $Assembly.ToLowerInvariant()
$name = "$id.$version"
$package = Join-Path $cache "$name.nupkg"
$directory = Join-Path $cache "$name\$Framework"
[void][IO.Directory]::CreateDirectory($directory)
if (!(Test-Path -LiteralPath $package)) {
    $tmp = Join-Path $cache ([IO.Path]::GetRandomFileName())
    try {
        Invoke-WebRequest -Uri "https://api.nuget.org/v3-flatcontainer/$id/$version/$name.nupkg" -OutFile $tmp -TimeoutSec 180
        if ((Get-FileHash -LiteralPath $tmp).Hash -ne $sha) { throw "Invalid SDK download: $name" }
        Move-Item -LiteralPath $tmp -Destination $package
    } finally {
        if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp }
    }
}
if ((Get-FileHash -LiteralPath $package).Hash -ne $sha) { throw "Invalid SDK cache. Remove $package and retry." }
$file = Join-Path $directory "$Assembly.dll"
$zip = [IO.Compression.ZipFile]::OpenRead($package)
try {
    $entry = $zip.GetEntry("lib/$Framework/$Assembly.dll")
    $source = $entry.Open()
    try { $expected = (Get-FileHash -InputStream $source).Hash } finally { $source.Dispose() }
    if (!(Test-Path -LiteralPath $file) -or (Get-FileHash -LiteralPath $file).Hash -ne $expected) {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $file, $true)
    }
} finally { $zip.Dispose() }
if ([Reflection.AssemblyName]::GetAssemblyName($file).Version -ne [version]$version) { throw "Unexpected $Assembly assembly." }
$file

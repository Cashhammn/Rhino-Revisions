$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$temp = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\')
$name = 'rtm-' + [guid]::NewGuid().ToString('N').Substring(0, 16)
$stage = Join-Path $temp $name
$exe = Join-Path $stage 'tests.exe'
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    & $compiler /nologo /langversion:5 /codepage:65001 /define:ARCHIVE_TEST "/out:$exe" (Join-Path $PSScriptRoot '..\src\Archive.cs') (Join-Path $PSScriptRoot '..\src\ArchiveHistory.cs') (Join-Path $PSScriptRoot 'ArchiveTests.cs')
    if ($LASTEXITCODE) { throw 'Archive test compilation failed.' }
    & $exe $stage
    if ($LASTEXITCODE) { throw 'Archive tests failed.' }
}
finally {
    $actual = (Resolve-Path -LiteralPath $stage).Path
    if ((Split-Path -Parent $actual) -eq $temp -and (Split-Path -Leaf $actual) -eq $name) {
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}

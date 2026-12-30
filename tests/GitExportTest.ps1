param([switch]$WithoutGitOnPath)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$root = (Resolve-Path -LiteralPath $PSScriptRoot).Path
$stage = Join-Path $root ('GitTest-' + [guid]::NewGuid().ToString('N'))
$repo = Join-Path $stage 'history'
$exe = Join-Path $stage 'GitExportTest.exe'
$name = '-测试 [A] & B.3DM'
function Invoke-ExportTestGit {
    $output = & git -C $repo @args
    if ($LASTEXITCODE) { throw "Failed 'git $args'" }
    return $output
}
New-Item -Type Directory -Path $stage | Out-Null
try {
    & $compiler /nologo /codepage:65001 /langversion:5 /define:GIT_EXPORT_TEST "/out:$exe" (Join-Path $root '..\src\GitExport.cs') (Join-Path $root '..\src\Archive.cs') (Join-Path $root '..\src\ArchiveHistory.cs') (Join-Path $root 'GitExportTest.cs')
    if ($LASTEXITCODE) { throw 'Compilation failed.' }
    if ($WithoutGitOnPath) { & $exe $stage $name fallback }
    else { & $exe $stage $name }
    if ($LASTEXITCODE) { throw 'Export failed.' }
    if (Test-Path -LiteralPath (Join-Path $repo '.git\hooks\pre-push')) { throw 'Unexpected hook.' }
    Invoke-ExportTestGit fsck --full
    Invoke-ExportTestGit lfs fsck --objects main~2..main
    if (Invoke-ExportTestGit status --porcelain) { throw 'Dirty working copy.' }
    if (Invoke-ExportTestGit remote) { throw 'Unexpected remote.' }
    $log = Invoke-ExportTestGit log --reverse --format=%s
    if ($log.Count -ne 3 -or $log[0] -ne 'V01 初始模型' -or $log[1] -ne 'V03 改动 [A] & "B"' -or $log[2] -ne 'V04 重要节点') {
        throw "Unexpected log $log"
    }
    $date = Invoke-ExportTestGit log -1 --format=%aI
    if ([DateTimeOffset]::Parse($date).UtcDateTime -ne [DateTimeOffset]::Parse('2026-07-04T04:05:06Z').UtcDateTime) {
        throw "Timestamp mismatch $date"
    }
    foreach ($commit in 'main', 'main~2') {
        $source = if ($commit -eq 'main') { 'source4.3dm' } else { 'source1.3dm' }
        $expected = (Get-FileHash -LiteralPath (Join-Path $stage $source)).Hash
        $pointer = Invoke-ExportTestGit show ("${commit}:" + $name)
        if ($pointer[1] -ne "oid sha256:$expected") { throw 'LFS pointer mismatch.' }
        Invoke-ExportTestGit checkout --quiet --detach $commit
        if ((Get-FileHash -LiteralPath (Join-Path $repo $name)).Hash -ne $expected) { throw 'Model mismatch.' }
    }
    Write-Output 'PASS Git LFS export, commit history, checksum guard, isolation and local checkout.'
    $repo = Join-Path $stage 'graph'
    Invoke-ExportTestGit fsck --full
    if ((Invoke-ExportTestGit branch --show-current) -ne 'design/V05-方案-B') { throw 'Wrong active branch.' }
    if ((Invoke-ExportTestGit merge-base main HEAD) -ne (Invoke-ExportTestGit rev-parse 'main~3')) { throw 'Fork does not start at V01.' }
    if ((Invoke-ExportTestGit rev-parse 'design/V08-方案-C~1') -ne (Invoke-ExportTestGit rev-parse HEAD)) { throw 'Nested branch parent lost.' }
    if ((Invoke-ExportTestGit rev-list --all --count) -ne 7) { throw 'Wrong revision count.' }
    if (Invoke-ExportTestGit status --porcelain) { throw 'Dirty working copy.' }
    if ((Get-FileHash -LiteralPath (Join-Path $repo $name)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $stage 'source6.3dm')).Hash) { throw 'Incorrect branch bytes.' }
    Invoke-ExportTestGit checkout --quiet main
    if ((Get-FileHash -LiteralPath (Join-Path $repo $name)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $stage 'source7.3dm')).Hash) { throw 'Incorrect main bytes.' }
    Write-Output 'PASS multiple branches, fork ancestry, active selection, main and branch work files.'
    $repo = Join-Path $stage 'returned'
    Invoke-ExportTestGit fsck --full
    if ((Invoke-ExportTestGit rev-list --all --count) -ne 4) { throw 'Lost a path after returning to an earlier revision.' }
    if ((Invoke-ExportTestGit log -1 --format=%s) -notlike 'V03 *') { throw 'Current restored base was not exported.' }
    if ((Invoke-ExportTestGit rev-parse 'history/V09~1') -ne (Invoke-ExportTestGit rev-parse 'main~1')) { throw 'New edit attached to the wrong base.' }
    if ((Invoke-ExportTestGit rev-parse 'history/V04~1') -ne (Invoke-ExportTestGit rev-parse 'main')) { throw 'Earlier path was lost.' }
    if (Invoke-ExportTestGit status --porcelain) { throw 'Returned working copy was dirty.' }
    if ((Get-FileHash -LiteralPath (Join-Path $repo $name)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $stage 'source3.3dm')).Hash) { throw 'Wrong restored model bytes.' }
    Write-Output 'PASS different paths in one branch, retained tips and restored working base.'
}
finally {
    $actual = (Resolve-Path -LiteralPath $stage).Path
    if ((Split-Path -Parent $actual) -eq $root -and (Split-Path -Leaf $actual) -match '^GitTest-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $actual -Force -Recurse
    }
}

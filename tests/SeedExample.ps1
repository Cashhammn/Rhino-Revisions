# Import the two synthetic lamp work files and seven checkpoints from tests/PluginSmoke.cs.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$TestRun)
$ErrorActionPreference = 'Stop'
$TestRun = (Resolve-Path -LiteralPath $TestRun).Path
if (!(Test-Path -LiteralPath "$TestRun\passed.txt")) { throw 'Use a passing HostSmoke test run.' }
$root = (Resolve-Path -LiteralPath "$PSScriptRoot\..").Path
$example = Join-Path $root '示例\分支演示'
$model = Join-Path $example '折臂台灯.3dm'
$projectRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'RhinoTimeMachine\Projects'
function Get-ProjectName([string]$modelPath) {
    $utf8 = [System.Text.Encoding]::UTF8.GetBytes($modelPath.ToUpperInvariant())
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        return [BitConverter]::ToString($sha.ComputeHash($utf8)).Replace('-','').ToLowerInvariant().Substring(0,32)
    } finally { $sha.Dispose() }
}
$original = Join-Path $TestRun '折臂台灯.3dm'
$source = Join-Path "$TestRun\Projects" (Get-ProjectName $original)
$target = Join-Path $projectRoot (Get-ProjectName $model)
$clip = Join-Path $TestRun '折臂台灯 - 桌夹款.3dm'
$clipDest = Join-Path $example '折臂台灯 - 桌夹款.3dm'
$clipSource = Join-Path "$TestRun\Projects" (Get-ProjectName $clip)
$clipLink = Join-Path $projectRoot (Get-ProjectName $clipDest)
if ((Test-Path -LiteralPath $target) -or (Test-Path -LiteralPath $model) -or
    (Test-Path -LiteralPath $clipDest) -or (Test-Path -LiteralPath $clipLink)) {
    throw 'The example or its archive already exists. No files were changed.'
}
foreach($n in 1..7) {
    $version = Join-Path $source ('v{0:D6}' -f $n)
    $xml = [xml](Get-Content -LiteralPath "$version\version.xml" -Raw)
    if ((Get-FileHash -LiteralPath "$version\model.3dm").Hash -ne $xml.version.sha256) { throw "Invalid snapshot $n." }
    if ($n -eq 5 -and (Get-FileHash -LiteralPath $original).Hash -ne $xml.version.sha256) { throw 'Main file does not match V05.' }
    if ($n -eq 6 -and ($xml.version.kind -ne 'Fork' -or $xml.version.parent -ne '3')) { throw 'Wrong fork.' }
    if ($n -eq 7 -and (Get-FileHash -LiteralPath $clip).Hash -ne $xml.version.sha256) { throw 'Branch file does not match V07.' }
}
[xml]$link = Get-Content -LiteralPath "$clipSource\branch.xml" -Raw
if ($link.branch.name -ne '桌夹款' -or $link.branch.project -ne '折臂台灯.3dm') { throw 'Incorrect demo branch.' }
[void][IO.Directory]::CreateDirectory($example)
[void][IO.Directory]::CreateDirectory($target)
foreach ($n in 1..7) {
    $folder = 'v{0:D6}' -f $n
    [void][IO.Directory]::CreateDirectory("$target\$folder")
    foreach ($name in 'model.3dm','preview.png','version.xml') {
        [IO.File]::Copy("$source\$folder\$name","$target\$folder\$name", $false)
    }
}
[IO.File]::WriteAllText("$target\project.txt", $model)
[void][IO.Directory]::CreateDirectory($clipLink)
[IO.File]::Copy("$clipSource\branch.xml","$clipLink\branch.xml", $false)
[IO.File]::Copy($original, $model, $false)
[IO.File]::Copy($clip, $clipDest, $false)
if (!(Test-Path -LiteralPath "$example\侧栏预览.png")) {
    [IO.File]::Copy("$TestRun\TreePanel.png", "$example\侧栏预览.png", $false)
}
if (!(Test-Path -LiteralPath "$example\版本树.png")) {
    [IO.File]::Copy("$TestRun\Tree.png", "$example\版本树.png", $false)
}
Write-Output "Created $model, $clipDest and seven local versions at $target"

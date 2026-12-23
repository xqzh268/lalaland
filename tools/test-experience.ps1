param([switch]$SkipBuild)
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (!$SkipBuild) {
    & dotnet build (Join-Path $projectRoot 'src\LaLaLand\LaLaLand.csproj') -c Debug -p:Platform=x64 --no-restore -v:minimal
    if ($LASTEXITCODE -ne 0) { throw 'Debug build failed.' }
}
$testDirectory = Join-Path $projectRoot ('output\experience-acceptance\' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $testDirectory -Force | Out-Null
$hotkeys = @{}
foreach ($action in @('PlayPause','Next','Previous','ToggleFavorite','ToggleLyrics','ToggleIsland','VolumeUp','VolumeDown','ToggleMute')) { $hotkeys[$action] = $null }
@{ IsIslandVisible = $false; LyricsEnabled = $true; Hotkeys = $hotkeys } |
    ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $testDirectory 'settings.json') -Encoding utf8
$exe = Join-Path $projectRoot 'src\LaLaLand\bin\x64\Debug\net10.0-windows10.0.22621.0\win-x64\LaLaLand.exe'
$info = New-Object Diagnostics.ProcessStartInfo
$info.FileName = $exe
$info.WorkingDirectory = Split-Path -Path $exe -Parent
$info.UseShellExecute = $false
$info.CreateNoWindow = $true
$info.EnvironmentVariables['LALALAND_PANEL_ACCEPTANCE_DIR'] = $testDirectory
$info.EnvironmentVariables['LALALAND_EXPERIENCE_TEST'] = '1'
$process = [Diagnostics.Process]::Start($info)
try {
    if (!$process.WaitForExit(90000)) { throw 'Experience acceptance timed out.' }
    $reportPath = Join-Path $testDirectory 'experience-acceptance.json'
    $report = Get-Content -LiteralPath $reportPath -Raw -Encoding utf8 | ConvertFrom-Json
    [PSCustomObject]@{ Passed=$report.passed; CheckCount=$report.checks.Count; ComparedChanges=$report.comparedChanges; Report=$reportPath; Error=$report.error } | ConvertTo-Json -Depth 4
    if (!$report.passed) { throw 'Experience acceptance failed; inspect the report.' }
} finally {
    if (!$process.HasExited) { $process.Kill() }
    $process.Dispose()
}

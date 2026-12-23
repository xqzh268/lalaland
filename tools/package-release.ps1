# Builds an installable Velopack release (Setup.exe + update packages) from the current source.
# Pack id is LaLaLandApp so the install root (%LOCALAPPDATA%\LaLaLandApp) never overlaps the user data folder
# (%LOCALAPPDATA%\LaLaLand holds imported lyrics, which an uninstall would otherwise delete).
# Usage: ./tools/package-release.ps1 [-Upload] [-Notes path\to\notes.md]
#   Output: output/velopack/releases/ (git-ignored). -Upload publishes to GitHub Releases (needs `gh auth login`
#   or GITHUB_TOKEN). Install the CLI once with: dotnet tool install -g vpk
param([switch]$Upload, [string]$Notes)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$project = 'src/LaLaLand/LaLaLand.csproj'
$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$repo = 'https://github.com/xqzh268/lalaland'
$publish = "output/velopack/publish-$version"
$releases = "output/velopack/releases"
# vpk itself targets .NET 8; let it run on the installed .NET 10.
$env:DOTNET_ROLL_FORWARD = 'Major'

dotnet publish $project -c Release -p:Platform=x64 -r win-x64 --self-contained false -o $publish
if ($LASTEXITCODE) { throw 'publish failed' }

# Start clean: stale packages of this version would make vpk refuse to pack.
if (Test-Path $releases) { Remove-Item $releases -Recurse -Force }
New-Item -ItemType Directory -Path $releases -Force | Out-Null
# Fetch the previous package so vpk can generate a delta update. Without it everyone downloads the full package, so a
# failure stops here. The token avoids GitHub's low anonymous rate limit.
$token = if ($env:GITHUB_TOKEN) { $env:GITHUB_TOKEN } else { (gh auth token) }
$download = @('download', 'github', '--repoUrl', $repo, '--outputDir', $releases)
if ($token) { $download += @('--token', $token) }
vpk @download
if ($LASTEXITCODE -or !(Get-ChildItem $releases -Filter '*-full.nupkg')) { throw 'downloading the previous release failed' }

$pack = @('pack', '--packId', 'LaLaLandApp', '--packVersion', $version, '--packDir', $publish, '--mainExe', 'LaLaLand.exe',
    '--packTitle', 'LaLaLand', '--packAuthors', 'LaLaLand', '--icon', 'src/LaLaLand/Assets/LaLaLand-v2.ico',
    '--framework', 'net10.0-x64-desktop', '--outputDir', $releases)
if ($Notes) { $pack += @('--releaseNotes', $Notes) }
vpk @pack
if ($LASTEXITCODE) { throw 'vpk pack failed' }

if ($Upload) {
    vpk upload github --repoUrl $repo --token $token --outputDir $releases --publish --releaseName "LaLaLand v$version" --tag "v$version" --targetCommitish main
    if ($LASTEXITCODE) { throw 'vpk upload failed' }
}
Get-ChildItem $releases | Format-Table Name, Length

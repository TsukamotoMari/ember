# Builds dist/Ember-Setup.exe: publishes Ember (Release, ReadyToRun), zips it, and embeds the zip in the
# per-user installer. Run from anywhere:  powershell -ExecutionPolicy Bypass -File tools/build-setup.ps1 [-Version 1.2.3]
# The version is stamped into Ember.exe; auto-update compares it with the GitHub release tag (v1.2.3).
param([string]$Version = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root '.tmp/setup'
$app = Join-Path $work 'app'
$zip = Join-Path $work 'payload.zip'
$dist = Join-Path $root 'dist'

if (Test-Path $app) { Remove-Item $app -Recurse -Force }
New-Item -ItemType Directory -Force -Path $work, $dist | Out-Null

$versionArgs = @()
if ($Version) {
    if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$') { throw "Version must look like 1.2.3 or 1.2.3-alpha (got '$Version')" }
    $versionArgs = @("-p:Version=$Version")
}

dotnet publish (Join-Path $root 'src/Ember') -c Release -o $app --nologo -v q @versionArgs
if ($LASTEXITCODE -ne 0) { throw 'Publishing Ember failed' }

if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

dotnet publish (Join-Path $root 'src/Ember.Setup') -c Release -o $dist --nologo -v q "-p:EmberPayload=$zip" @versionArgs
if ($LASTEXITCODE -ne 0) { throw 'Building the installer failed' }

$setup = Get-Item (Join-Path $dist 'Ember-Setup.exe')
"Built $($setup.FullName) ($([math]::Round($setup.Length / 1MB, 1)) MB)"

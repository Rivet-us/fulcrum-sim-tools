param([switch]$Off)
# Turns voiceCommandsEnabled on (or -Off) in the desktop simulator's settings.json. The app reads it
# at start. Voice still listens only in a session whose procedure declares the voice feature.
$ErrorActionPreference = 'Stop'
$path = Join-Path $env:TEMP 'workbench-operator\settings.json'
if (-not (Test-Path $path)) { "no simulator settings yet at $path; start the app once first"; return }
$settings = Get-Content -Raw $path | ConvertFrom-Json
$settings | Add-Member -NotePropertyName voiceCommandsEnabled -NotePropertyValue (-not $Off) -Force
$settings | ConvertTo-Json -Depth 10 | Set-Content -Encoding utf8 $path
"voiceCommandsEnabled = $(-not $Off) in $path"

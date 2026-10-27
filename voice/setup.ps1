param(
    # The Vosk model to copy in. The voice command package ships the small English one.
    [string]$Model = (Join-Path $env:USERPROFILE 'Downloads\rivet-voice-command\rivet-voice-command\voice-models\models\vosk\vosk-model-small-en-us-0.15')
)
$ErrorActionPreference = 'Stop'

$venv = Join-Path $PSScriptRoot '.venv'
$python = Join-Path $venv 'Scripts\python.exe'
if (-not (Test-Path $python)) {
    py -3.12 -m venv $venv
    if ($LASTEXITCODE) { throw 'could not create the venv with py -3.12' }
}
& $python -m pip install --quiet --upgrade pip
& $python -m pip install --quiet -r (Join-Path $PSScriptRoot 'requirements.txt')
if ($LASTEXITCODE) { throw 'pip install failed' }
"venv ready: $python"

$target = Join-Path $PSScriptRoot ('models\' + (Split-Path $Model -Leaf))
if (Test-Path $target) {
    "model already in place: $target"
} elseif (Test-Path $Model) {
    New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
    Copy-Item -Recurse $Model $target
    "copied model to $target"
} else {
    throw "no Vosk model at ${Model}: pass -Model <folder>"
}

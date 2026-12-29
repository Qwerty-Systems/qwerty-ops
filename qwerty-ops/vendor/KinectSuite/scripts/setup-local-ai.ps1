<#
.SYNOPSIS
  One-shot setup of the local AI stack for Kinect Suite: Ollama + small models, and (optionally)
  local speech: a Whisper server (ears) and Piper (voice).

.PARAMETER Profile
  Lean     4-8 GB RAM, no GPU   (qwen3:0.6b + qwen3:1.7b + moondream + all-minilm + qwen2.5-coder:1.5b)
  Balanced 8-16 GB RAM          (qwen3.5:0.8b + qwen3.5:4b + nomic-embed-text + qwen2.5-coder:3b)   [default]
  Strong   16+ GB RAM or a GPU  (qwen3.5:2b + qwen3.5:9b + embeddinggemma + qwen2.5-coder:7b)

.PARAMETER SkipVoice
  Do not download Whisper / Piper.

.PARAMETER ToolsDir
  Where Whisper and Piper are unpacked. Default: %LOCALAPPDATA%\KinectSuite\tools

.EXAMPLE
  .\scripts\setup-local-ai.ps1 -Profile Lean
  .\scripts\setup-local-ai.ps1 -Profile Balanced -SkipVoice

NOTES
  - Nothing here needs admin rights except `winget install Ollama.Ollama` (it will prompt).
  - The model list mirrors Core/Ai/Runtime/ModelCatalog.cs (HardwarePreset). The app's Agent > Models tab
    can do the same downloads with a progress bar; this script is for headless / first-time setup.
  - Download URLs for Whisper/Piper are resolved from GitHub's release API at run time and the script
    stops with a clear message if an asset has been renamed - then follow docs/LOCAL_AI.md by hand.
  - This script was written without access to a Windows machine: read it before you run it.
#>
[CmdletBinding()]
param(
    [ValidateSet('Lean', 'Balanced', 'Strong')] [string] $Profile = 'Balanced',
    [switch] $SkipVoice,
    [string] $ToolsDir = (Join-Path $env:LOCALAPPDATA 'KinectSuite\tools'),
    [int] $WhisperPort = 8080
)

$ErrorActionPreference = 'Stop'
function Step($t) { Write-Host "`n==> $t" -ForegroundColor Cyan }
function Ok($t)   { Write-Host "    $t" -ForegroundColor Green }
function Warn($t) { Write-Host "    $t" -ForegroundColor Yellow }

$profiles = @{
    Lean     = @{ Fast = 'qwen3:0.6b';     Brain = 'qwen3:1.7b'; Vision = 'moondream';  Coder = 'qwen2.5-coder:1.5b'; Embed = 'all-minilm' }
    Balanced = @{ Fast = 'qwen3.5:0.8b';   Brain = 'qwen3.5:4b'; Vision = 'qwen3.5:4b'; Coder = 'qwen2.5-coder:3b';   Embed = 'nomic-embed-text' }
    Strong   = @{ Fast = 'qwen3.5:2b';     Brain = 'qwen3.5:9b'; Vision = 'qwen3.5:9b'; Coder = 'qwen2.5-coder:7b';   Embed = 'embeddinggemma' }
}
$roles = $profiles[$Profile]

$configDir  = Join-Path $env:APPDATA 'KinectSuite'
$configFile = Join-Path $configDir 'config.ini'

function Set-Config([string] $key, [string] $value) {
    if (-not (Test-Path $configDir)) { New-Item -ItemType Directory -Path $configDir | Out-Null }
    $lines = @(); if (Test-Path $configFile) { $lines = Get-Content $configFile }
    $found = $false
    $lines = $lines | ForEach-Object { if ($_ -match "^\s*$([regex]::Escape($key))\s*=") { $found = $true; "$key=$value" } else { $_ } }
    if (-not $found) { $lines += "$key=$value" }
    Set-Content -Path $configFile -Value $lines -Encoding UTF8
}

# ---------------------------------------------------------------------------------------------- Ollama
Step "Ollama"
if (-not (Get-Command ollama -ErrorAction SilentlyContinue)) {
    if (Get-Command winget -ErrorAction SilentlyContinue) {
        Warn "Ollama not found - installing with winget (accept the prompt)."
        winget install -e --id Ollama.Ollama
        $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
    } else {
        throw "Ollama is not installed. Install it from https://ollama.com/download and re-run this script."
    }
}
Ok ("found: " + (Get-Command ollama).Source)

Step "Tuning Ollama for a small always-on machine (user-level environment variables)"
$env_vars = @{
    OLLAMA_CONTEXT_LENGTH     = '8192'    # tool prompts + memory need more than the old 4096 default
    OLLAMA_KEEP_ALIVE         = '10m'     # the big model unloads after 10 idle minutes; the app keeps the tiny one warm
    OLLAMA_MAX_LOADED_MODELS  = '2'       # tiny router + one brain
    OLLAMA_FLASH_ATTENTION    = '1'
    OLLAMA_KV_CACHE_TYPE      = 'q8_0'    # halves context memory
}
foreach ($k in $env_vars.Keys) { [Environment]::SetEnvironmentVariable($k, $env_vars[$k], 'User'); Ok "$k=$($env_vars[$k])" }
Warn "Quit and restart Ollama (tray icon > Quit) so it picks these up."

Step "Starting the Ollama server if it is not running"
try { Invoke-RestMethod 'http://127.0.0.1:11434/api/version' -TimeoutSec 2 | Out-Null; Ok "already running" }
catch {
    Start-Process ollama -ArgumentList 'serve' -WindowStyle Hidden
    Start-Sleep -Seconds 4
}

Step "Pulling models for the '$Profile' profile"
foreach ($m in ($roles.Values | Select-Object -Unique)) {
    Write-Host "    ollama pull $m"
    ollama pull $m
    if ($LASTEXITCODE -ne 0) { throw "ollama pull $m failed" }
}

Step "Writing Kinect Suite settings"
Set-Config 'AiBaseUrl' 'http://127.0.0.1:11434/v1'
Set-Config 'AiModel' $roles.Brain
Set-Config 'AiRole.Fast.Model'   $roles.Fast
Set-Config 'AiRole.Vision.Model' $roles.Vision
Set-Config 'AiRole.Coder.Model'  $roles.Coder
Set-Config 'AiRole.Embed.Model'  $roles.Embed
Set-Config 'AiProviderPreset' 'Ollama (local)'
Ok "wrote $configFile"

# ---------------------------------------------------------------------------------------------- voice
if (-not $SkipVoice) {
    New-Item -ItemType Directory -Force -Path $ToolsDir | Out-Null
    $headers = @{ 'User-Agent' = 'KinectSuite-setup' }

    function Get-ReleaseAsset([string] $repo, [string] $pattern) {
        $rel = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/latest" -Headers $headers
        $asset = $rel.assets | Where-Object { $_.name -match $pattern } | Select-Object -First 1
        if (-not $asset) { throw "No asset matching '$pattern' in $repo $($rel.tag_name). Assets: $($rel.assets.name -join ', ')" }
        return $asset.browser_download_url
    }

    # ---- Whisper (speech to text) -------------------------------------------------------------
    Step "Whisper server (speech to text)"
    $whisperDir = Join-Path $ToolsDir 'whisper'
    $whisperModel = Join-Path $whisperDir 'ggml-base.en.bin'
    New-Item -ItemType Directory -Force -Path $whisperDir | Out-Null
    try {
        $server = Get-ChildItem $whisperDir -Recurse -Filter 'whisper-server.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $server) {
            $url = Get-ReleaseAsset 'ggml-org/whisper.cpp' '^whisper-bin-x64\.zip$'
            $zip = Join-Path $whisperDir 'whisper.zip'
            Invoke-WebRequest $url -OutFile $zip; Expand-Archive $zip -DestinationPath $whisperDir -Force; Remove-Item $zip
            $server = Get-ChildItem $whisperDir -Recurse -Filter 'whisper-server.exe' | Select-Object -First 1
        }
        if (-not $server) { throw "whisper-server.exe not found in the download (older releases ship only main.exe)." }

        if (-not (Test-Path $whisperModel)) {
            Invoke-WebRequest 'https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.en.bin' -OutFile $whisperModel
        }

        $cmd = Join-Path $whisperDir 'start-whisper.cmd'
        "@echo off`r`n""$($server.FullName)"" -m ""$whisperModel"" --host 127.0.0.1 --port $WhisperPort`r`n" | Set-Content $cmd -Encoding ASCII
        Set-Config 'WhisperEndpoint' "http://127.0.0.1:$WhisperPort/inference"
        Ok "ready. Start it with: $cmd   (leave the window open; add it to Startup to make it permanent)"
    } catch { Warn "Whisper setup skipped: $($_.Exception.Message)`n    See docs/LOCAL_AI.md for the manual steps." }

    # ---- Piper (text to speech) --------------------------------------------------------------------
    Step "Piper (text to speech)"
    $piperDir = Join-Path $ToolsDir 'piper'
    New-Item -ItemType Directory -Force -Path $piperDir | Out-Null
    try {
        $piperExe = Get-ChildItem $piperDir -Recurse -Filter 'piper.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $piperExe) {
            $url = Get-ReleaseAsset 'rhasspy/piper' '^piper_windows_amd64\.zip$'
            $zip = Join-Path $piperDir 'piper.zip'
            Invoke-WebRequest $url -OutFile $zip; Expand-Archive $zip -DestinationPath $piperDir -Force; Remove-Item $zip
            $piperExe = Get-ChildItem $piperDir -Recurse -Filter 'piper.exe' | Select-Object -First 1
        }
        if (-not $piperExe) { throw "piper.exe not found in the download." }

        $voice = Join-Path $piperDir 'en_US-lessac-medium.onnx'
        $base  = 'https://huggingface.co/rhasspy/piper-voices/resolve/main/en/en_US/lessac/medium/en_US-lessac-medium'
        if (-not (Test-Path $voice)) {
            Invoke-WebRequest "$base.onnx" -OutFile $voice
            Invoke-WebRequest "$base.onnx.json" -OutFile "$voice.json"
        }
        Set-Config 'PiperExe' $piperExe.FullName
        Set-Config 'PiperModel' $voice
        Ok "ready: $($piperExe.FullName)"
    } catch { Warn "Piper setup skipped: $($_.Exception.Message)`n    The Windows voice will be used instead. See docs/LOCAL_AI.md." }
}

Step "Done"
Write-Host @"

Next:
  1. Restart Ollama (tray icon > Quit, then start it again) so the tuning variables apply.
  2. Start Kinect Suite > AI Agent > tick 'Enable the AI agent'.
  3. Say hello. If you installed Whisper, start start-whisper.cmd, then tick 'Hands-free voice'.
"@

param([string]$InstallRoot = 'D:\AI\MadokaVoice', [switch]$Check)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($InstallRoot)
$env:HF_HOME = Join-Path $root 'cache\huggingface'
$env:TORCH_HOME = Join-Path $root 'cache\torch'
$env:MODELSCOPE_CACHE = Join-Path $root 'cache\modelscope'
$env:TEMP = $env:TMP = Join-Path $root 'temp'
$env:NLTK_DATA = Join-Path $root 'cache\nltk'
$env:HF_HUB_OFFLINE = '1'
$env:TRANSFORMERS_OFFLINE = '1'
$env:PYTHONNOUSERSITE = '1'
$env:PYTHONUTF8 = '1'
$checkScript = Join-Path $PSScriptRoot 'check-local-voice.py'
Set-Location -LiteralPath (Join-Path $root 'GPT-SoVITS')
$env:PATH = (Get-Location).Path + ';' + $env:PATH
if ($Check) {
    & (Join-Path $root 'environment\Scripts\python.exe') $checkScript --root $root
    exit $LASTEXITCODE
}
& (Join-Path $root 'environment\Scripts\python.exe') api_v2.py -a 127.0.0.1 -p 9880 -c (Join-Path $root 'tts-madoka.yaml')
exit $LASTEXITCODE

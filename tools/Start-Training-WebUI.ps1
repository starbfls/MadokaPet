param([string]$InstallRoot = 'D:\AI\MadokaVoice')
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($InstallRoot)
$env:HF_HOME = Join-Path $root 'cache\huggingface'
$env:TORCH_HOME = Join-Path $root 'cache\torch'
$env:MODELSCOPE_CACHE = Join-Path $root 'cache\modelscope'
$env:NLTK_DATA = Join-Path $root 'cache\nltk'
$env:TEMP = $env:TMP = Join-Path $root 'temp'
$env:PYTHONUTF8 = '1'
$env:PYTHONNOUSERSITE = '1'
$env:is_share = 'False'
$env:GRADIO_ANALYTICS_ENABLED = 'False'
$env:HF_HUB_DISABLE_TELEMETRY = '1'
$env:GSV_SKIP_G2PW_DOWNLOAD = '1'
Set-Location -LiteralPath (Join-Path $root 'GPT-SoVITS')
$env:PATH = (Get-Location).Path + ';' + $env:PATH
& (Join-Path $root 'environment\Scripts\python.exe') webui.py zh_CN
exit $LASTEXITCODE

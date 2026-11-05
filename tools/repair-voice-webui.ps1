param([string]$InstallRoot = 'D:\AI\MadokaVoice')
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($InstallRoot)
if (-not $root.StartsWith('D:\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Voice environment must stay on D:.' }
$env:UV_CACHE_DIR = Join-Path $root 'cache\uv'
$env:TEMP = $env:TMP = Join-Path $root 'temp'
$env:HF_HOME = Join-Path $root 'cache\huggingface'
$env:PIP_CACHE_DIR = Join-Path $root 'cache\pip'
$python = Join-Path $root 'environment\Scripts\python.exe'
$uv = Join-Path $root 'bin\uv.exe'
$constraints = Join-Path $root 'constraints.txt'
$backup = Join-Path $root 'logs\constraints-before-webui-fix.txt'
if (-not (Test-Path -LiteralPath $backup)) { Copy-Item -LiteralPath $constraints -Destination $backup }
$lines = @(Get-Content -LiteralPath $constraints | Where-Object { $_ -notmatch '^(gradio|gradio-client|huggingface-hub|fastapi|starlette)([<=>!~]|$)' })
Set-Content -LiteralPath $constraints -Encoding utf8 -Value ($lines + @('gradio==4.44.1','gradio-client==1.3.0','huggingface-hub<1','fastapi==0.115.2','starlette==0.40.0'))
& $uv pip install --python $python --no-cache -c $constraints 'gradio==4.44.1' 'gradio-client==1.3.0' 'fastapi==0.115.2' 'starlette==0.40.0' 'numpy<2' 'pydantic<=2.10.6'
if ($LASTEXITCODE -ne 0) { throw 'WebUI dependency repair failed.' }
& $python -c "import gradio,gradio_client; print('Gradio:',gradio.__version__); print('Client:',gradio_client.__version__)"
if ($LASTEXITCODE -ne 0) { throw 'Gradio import check failed.' }
& $python (Join-Path $PSScriptRoot 'prepare-japanese-webui.py') --root $root
if ($LASTEXITCODE -ne 0) { throw 'Japanese WebUI launcher preparation failed.' }
& $uv pip freeze --python $python | Set-Content -LiteralPath (Join-Path $root 'installed-packages.txt') -Encoding utf8
Write-Output 'Repaired the D: voice environment. Training has not been started.'

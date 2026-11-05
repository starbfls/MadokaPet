param([string]$InstallRoot = 'D:\AI\MadokaVoice')
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($InstallRoot)
if (-not $root.StartsWith('D:\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Voice installation must stay on D:.' }
New-Item -ItemType Directory -Force -Path $root | Out-Null
foreach ($folder in @('downloads','cache','temp','python','input','references','output','logs')) { New-Item -ItemType Directory -Force -Path (Join-Path $root $folder) | Out-Null }
$env:UV_CACHE_DIR = Join-Path $root 'cache\uv'
$env:UV_PYTHON_INSTALL_DIR = Join-Path $root 'python'
$env:UV_PYTHON_BIN_DIR = Join-Path $root 'bin'
$env:TEMP = $env:TMP = Join-Path $root 'temp'
$env:HF_HOME = Join-Path $root 'cache\huggingface'
$env:TORCH_HOME = Join-Path $root 'cache\torch'
$env:MODELSCOPE_CACHE = Join-Path $root 'cache\modelscope'
$env:PIP_CACHE_DIR = Join-Path $root 'cache\pip'
$env:UV_LINK_MODE = 'copy'
$env:PYTHONNOUSERSITE = '1'
$uv = Join-Path $root 'bin\uv.exe'
if (-not (Test-Path -LiteralPath $uv)) {
    $release = Invoke-RestMethod 'https://api.github.com/repos/astral-sh/uv/releases/latest'
    $asset = $release.assets | Where-Object name -eq 'uv-x86_64-pc-windows-msvc.zip'
    $archive = Join-Path $root 'downloads\uv.zip'
    Invoke-WebRequest $asset.browser_download_url -OutFile $archive
    if ($asset.digest -and $asset.digest.StartsWith('sha256:') -and (Get-FileHash $archive).Hash.ToLowerInvariant() -ne $asset.digest.Substring(7)) { throw 'uv archive checksum mismatch.' }
    Expand-Archive -LiteralPath $archive -DestinationPath (Join-Path $root 'bin') -Force
}
if (-not (Test-Path -LiteralPath (Join-Path $root 'GPT-SoVITS\.git'))) {
    git clone --depth 1 https://github.com/RVC-Boss/GPT-SoVITS.git (Join-Path $root 'GPT-SoVITS')
    if ($LASTEXITCODE -ne 0) { throw 'Official repository download failed.' }
}
& $uv python install 3.10
if ($LASTEXITCODE -ne 0) { throw 'Python installation failed.' }
$venv = Join-Path $root 'environment'
if (-not (Test-Path -LiteralPath (Join-Path $venv 'Scripts\python.exe'))) { & $uv venv --python 3.10 $venv }
$python = Join-Path $venv 'Scripts\python.exe'
# Release this installer's older CUDA packages first to fit the upgrade on D:.
$torchVersion = & $python -c "import importlib.metadata as m; print(m.version('torch') if any(d.metadata['Name']=='torch' for d in m.distributions()) else '')"
if ($torchVersion -eq '2.5.1+cu124') {
    & $uv pip uninstall --python $python torch torchaudio
    if ($LASTEXITCODE -ne 0) { throw 'Could not replace the initial CUDA packages.' }
}
& $uv pip install --python $python --no-cache torch==2.6.0 torchaudio==2.6.0 --index-url https://download.pytorch.org/whl/cu124
if ($LASTEXITCODE -ne 0) { throw 'CUDA PyTorch installation failed.' }
# Pin torch to avoid a second larger CUDA download. Use Windows wheels for OpenJTalk;
# replace the optional Chinese jieba C extension with the same pure Python API.
$constraints = Join-Path $root 'constraints.txt'
Set-Content -LiteralPath $constraints -Encoding utf8 -Value "torch==2.6.0`ntorchaudio==2.6.0`ngradio==4.44.1`ngradio-client==1.3.0`nhuggingface-hub<1`nfastapi==0.115.2`nstarlette==0.40.0"
$requirements = Join-Path $root 'requirements-windows.txt'
$lines = Get-Content -LiteralPath (Join-Path $root 'GPT-SoVITS\requirements.txt') | Where-Object { $_ -ne '--no-binary=opencc' -and $_ -ne 'jieba_fast' } | ForEach-Object { if ($_ -match '^pyopenjtalk') { 'pyopenjtalk-plus==0.4.1.post10' } else { $_ } }
Set-Content -LiteralPath $requirements -Encoding utf8 -Value ($lines + @('resampy>=0.4.3'))
& $uv pip install --python $python --no-cache -c $constraints -r $requirements -r (Join-Path $root 'GPT-SoVITS\extra-req.txt')
if ($LASTEXITCODE -ne 0) { throw 'GPT-SoVITS dependencies installation failed.' }
foreach ($relative in @('GPT_SoVITS\text\chinese.py','GPT_SoVITS\text\chinese2.py','GPT_SoVITS\text\tone_sandhi.py')) {
    $source = Join-Path $root ('GPT-SoVITS\' + $relative)
    $text = [IO.File]::ReadAllText($source)
    $text = $text.Replace('import jieba_fast as jieba','import jieba').Replace('import jieba_fast.posseg as psg','import jieba.posseg as psg').Replace('import jieba_fast','import jieba as jieba_fast')
    [IO.File]::WriteAllText($source, $text, [Text.UTF8Encoding]::new($false))
}
& $python (Join-Path $PSScriptRoot 'prepare-japanese-webui.py') --root $root
if ($LASTEXITCODE -ne 0) { throw 'Japanese WebUI launcher preparation failed.' }
Write-Output "Environment ready: $python"

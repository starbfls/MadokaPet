param([ValidateSet('madoka','rinze')][string]$Character = 'madoka')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$output = Join-Path $projectRoot 'qa\AssembleBlink.exe'
New-Item -ItemType Directory -Path (Join-Path $projectRoot 'qa') -Force | Out-Null
$compileArgs = @('/nologo', '/utf8output', '/target:exe', ('/out:' + $output))
foreach ($reference in @('System.dll','System.Core.dll','System.Xaml.dll','System.Web.Extensions.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll')) {
    $compileArgs += '/reference:' + (Join-Path $framework $reference)
}
$compileArgs += Join-Path $PSScriptRoot 'AssembleBlink.cs'
& $compiler @compileArgs
if ($LASTEXITCODE -ne 0) { throw 'Blink compositor build failed.' }
& $output $projectRoot $Character
if ($LASTEXITCODE -ne 0) { throw 'Blink artwork registration failed.' }

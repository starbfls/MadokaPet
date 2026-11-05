param([string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase
$directory = Join-Path $ProjectRoot 'voices\madoka'
$manifest = Get-Content -LiteralPath (Join-Path $directory 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$results = @()
foreach ($line in $manifest.lines) {
    $file = Join-Path $directory $line.audio
    $player = New-Object System.Windows.Media.MediaPlayer
    $player.Volume = 0
    $frame = New-Object System.Windows.Threading.DispatcherFrame
    $timer = New-Object System.Windows.Threading.DispatcherTimer
    $timer.Interval = [TimeSpan]::FromMilliseconds(20)
    $state = @{ Deadline = [DateTime]::UtcNow.AddSeconds(5); Seconds = $null }
    $handler = [EventHandler]({
        if ($player.NaturalDuration.HasTimeSpan) {
            $state.Seconds = $player.NaturalDuration.TimeSpan.TotalSeconds
            $timer.Stop()
            $frame.Continue = $false
        } elseif ([DateTime]::UtcNow -gt $state.Deadline) {
            $timer.Stop()
            $frame.Continue = $false
        }
    }.GetNewClosure())
    try {
        $timer.add_Tick($handler)
        $player.Open([Uri][IO.Path]::GetFullPath($file))
        $player.Play()
        $timer.Start()
        [System.Windows.Threading.Dispatcher]::PushFrame($frame)
        if ($null -eq $state.Seconds -or $state.Seconds -le 0) { throw "WPF could not decode $file" }
        $results += [ordered]@{ id = $line.id; seconds = $state.Seconds; nativeDecoded = $true }
    } finally {
        $timer.Stop()
        $timer.remove_Tick($handler)
        $player.Stop()
        $player.Close()
    }
}
$qa = Join-Path $ProjectRoot 'qa'
[void](New-Item -ItemType Directory -Path $qa -Force)
[ordered]@{ ok = $true; count = $results.Count; muted = $true; audio = $results } |
    ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $qa 'voice-e4-native.json') -Encoding UTF8
Write-Output "Native WPF decoded all $($results.Count) installed voice files at zero volume."

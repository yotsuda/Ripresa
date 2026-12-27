# What the mixer plays in the scene `stems`, as one file: the camera films no sound.
# The parts are the ones Orecchiante wrote. Which of them sound when is read from the take: the storyboard's
# gestures of that scene and the times they were done at. Where the recording is at each moment is read from
# the film itself: the preview shows the bar that plays, and the take's .orecchiante.json says when each bar
# begins. (The preview stops for a quarter of a second whenever the mixer changes what sounds, so one
# distance between the film's time and the recording's does not hold for the whole scene.)
# The file begins when Play is pressed: the storyboard plays it with `play "stems.mp3"` before that click.
#   Make-StemsSound.ps1 -Take <dir given to record --out> [-Out stems.mp3]
param(
    [Parameter(Mandatory)] [string] $Take,
    [string] $Storyboard = (Join-Path $PSScriptRoot 'lily-stems.ripresa'),
    # Not beside the storyboard: its folder is what the film opens, and the file would be seen in the dialog.
    [string] $Out = (Join-Path $PSScriptRoot '..\lily-stems-sound\stems.mp3'),
    [string] $Song = 'Waiting Takes Time',
    # Where the clip shows the number of the bar that plays: width:height:x:y in the clip's pixels
    # (the preview alone in a window of 2852x1606).
    [string] $BarShown = '100:36:1195:163'
)
$ErrorActionPreference = 'Stop'
$inv = [cultureinfo]::InvariantCulture
function N([double] $x) { $x.ToString('0.###', $inv) }
$parts = 'vocals', 'guitar', 'piano', 'other', 'bass', 'drums'
$clip = Join-Path $Take 'frames\stems.mp4'
$times = Get-Content (Join-Path $Take 'frames\stems.times.json') -Raw | ConvertFrom-Json
$bars = (Get-Content (Join-Path $Take "sandbox\$Song.orecchiante.json") -Raw | ConvertFrom-Json).bars.start

# The scene's gestures, in the order written: the same order as the times.
$inScene = $false; $sceneSeconds = 0.0
$gestures = foreach ($line in Get-Content $Storyboard) {
    if ($line -match '^scene (\S+) ([\d.]+)s') { $inScene = $Matches[1] -eq 'stems'; if ($inScene) { $sceneSeconds = [double]$Matches[2] }; continue }
    if ($inScene -and $line -match '^\s*do (click|point|choose|right-click|select|go|type|press) (.*)$') { $Matches[2] }
}
if ($gestures.Count -ne $times.Count) { throw "the storyboard has $($gestures.Count) gestures in 'stems' and the take has $($times.Count)" }
$play = $null; $keys = @()
for ($i = 0; $i -lt $gestures.Count; $i++) {
    $at = [double]$times[$i][0]
    switch -Regex ($gestures[$i]) {
        '^"Play from' { $play = $at }
        '^"S" beside "(\w+)"' { $keys += @{ At = $at; Solo = $Matches[1] } }
        '^"(\w+)" in preview' { if ($parts -contains $Matches[1]) { $keys += @{ At = $at; Mute = $Matches[1] } } }
    }
}
if ($null -eq $play) { throw 'no click on Play in the scene' }

# When the bar shown changes, in the film's seconds.
$shown = ffmpeg -hide_banner -i $clip -vf "crop=$BarShown,select='gt(scene,0.004)',showinfo" -f null NUL 2>&1 |
    Select-String 'pts_time:([\d.]+)' | ForEach-Object { [double]::Parse($_.Matches[0].Groups[1].Value, $inv) }

# For each stretch between two keys: the parts heard, and how far the film is ahead of the recording
# (film seconds = recording seconds + ahead). The stretch's ahead is the one by which the changes of the bar
# shown fall nearest to the bars' beginnings; it only grows, by the stops.
$solo = [System.Collections.Generic.HashSet[string]]::new()
$muted = [System.Collections.Generic.HashSet[string]]::new()
$ends = @($keys | ForEach-Object { $_.At }) + $sceneSeconds
$spans = @(); $from = $play; $ahead = $null; $stops = @()
for ($k = 0; $k -lt $ends.Count; $k++) {
    $to = $ends[$k]
    $heard = if ($solo.Count) { @($solo) } else { @($parts | Where-Object { -not $muted.Contains($_) }) }
    $seen = @($shown | Where-Object { $_ -gt $from + 0.9 -and $_ -lt $to - 0.05 })
    $low = if ($null -eq $ahead) { $play } else { $ahead - 0.05 }
    $measured = $false
    if ($seen.Count -ge 2) {
        $best = [double]::MaxValue
        for ($d = $low; $d -le $low + 0.9; $d += 0.005) {
            $off = $seen | ForEach-Object { $t = $_ - $d; ($bars | ForEach-Object { [math]::Abs($_ - $t) } | Measure-Object -Minimum).Minimum } | Sort-Object
            $median = $off[[int][math]::Floor(($off.Count - 1) / 2)]
            if ($median -lt $best - 1e-9) { $best = $median; $found = $d }
        }
        if ($null -ne $ahead) { $stops += $found - $ahead }
        $ahead = $found; $measured = $true
    }
    elseif ($null -eq $ahead) { throw 'the bar shown did not change after Play: is -BarShown where the preview shows it?' }
    else { $ahead += if ($stops.Count) { ($stops | Measure-Object -Average).Average } else { 0.27 } }
    $spans += [pscustomobject]@{ From = $from; To = $to; Ahead = $ahead; Measured = $measured; Heard = $heard }
    $from = $to
    if ($k -lt $keys.Count) {
        $key = $keys[$k]
        if ($key.Solo) { if (-not $solo.Add($key.Solo)) { [void]$solo.Remove($key.Solo) } }
        if ($key.Mute) { if (-not $muted.Add($key.Mute)) { [void]$muted.Remove($key.Mute) } }
    }
}
$spans | ForEach-Object { '{0,6:0.00} - {1,6:0.00}  film ahead {2:0.000}{3}  {4}' -f $_.From, $_.To, $_.Ahead, ($_.Measured ? ' ' : '?'), ($_.Heard -join ' ') }

# Each stretch: its piece of the recording, the parts heard mixed, put where the film has it.
# A stretch begins where its own ahead puts the moment of the key; what the stop leaves is silence.
$inputs = @(); $graph = @(); $mixed = @()
for ($i = 0; $i -lt $parts.Count; $i++) {
    $inputs += '-i', (Join-Path $Take "sandbox\$Song.parts\$($parts[$i]).flac")
    $graph += "[${i}:a]asplit=$($spans.Count)" + ((0..($spans.Count - 1) | ForEach-Object { "[p${i}s$_]" }) -join '')
}
for ($s = 0; $s -lt $spans.Count; $s++) {
    $span = $spans[$s]
    # In the recording's seconds: from the key (as the stretch before had it) to the next key.
    $start = if ($s -eq 0) { 0 } else { $span.From - $spans[$s - 1].Ahead }
    $end = $span.To - $span.Ahead
    $delay = [int][math]::Round(1000 * ($start + $span.Ahead - $play))
    $heard = @();
    for ($i = 0; $i -lt $parts.Count; $i++) {
        if ($span.Heard -contains $parts[$i]) { $heard += "[p${i}s$s]" } else { $graph += "[p${i}s$s]anullsink" }
    }
    $graph += ($heard -join '') + "amix=inputs=$($heard.Count):normalize=0,atrim=start=$(N $start):end=$(N $end),asetpts=PTS-STARTPTS," +
        "afade=t=in:d=0.02,adelay=${delay}:all=1[m$s]"
    $mixed += "[m$s]"
}
$length = $sceneSeconds - $play
$graph += ($mixed -join '') + "amix=inputs=$($mixed.Count):normalize=0,afade=t=out:st=$(N ($length - 2.5)):d=2.5[out]"
ffmpeg -v error -y @inputs -filter_complex ($graph -join ';') -map '[out]' -t (N $length) -c:a libmp3lame -q:a 2 $Out
if ($LASTEXITCODE) { throw "ffmpeg failed ($LASTEXITCODE)" }
"wrote $Out"

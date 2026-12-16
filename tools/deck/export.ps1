param([string]$Deck, [string]$OutDir, [int[]]$Slides)
# Renders the chosen slides of a deck to PNG through PowerPoint, without showing a window.
New-Item -ItemType Directory -Force $OutDir | Out-Null
$app = New-Object -ComObject PowerPoint.Application
$pres = $app.Presentations.Open((Resolve-Path $Deck).Path, $true, $false, $false)
try {
  foreach ($i in $Slides) { $pres.Slides.Item($i).Export((Join-Path $OutDir ("s{0:D2}.png" -f $i)), "PNG", 1600, 900) }
} finally { $pres.Close() }

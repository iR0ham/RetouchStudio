# FSE P1 probe: canvas surface hex (G10), accent-yellow value pixels (G9), left-column crops (G3/G4/G5).
# Read-only on the source PNGs; writes only under fse-p2-crops/.
Add-Type -AssemblyName System.Drawing
$refPath = 'C:\Users\roham\Documents\Projects\Retouch studio\evidence-windows\ui-visual\reference\ref-window-crop.png'
$winPath = 'C:\Users\roham\Documents\Projects\Retouch studio\evidence-windows\ui-visual\C01-empty-window.png'
$outDir = 'C:\Users\roham\Documents\Projects\Retouch studio\dev-windows\wt-ui1\evidence-windows\fse-p2-crops'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$ref = New-Object System.Drawing.Bitmap($refPath)
$win = New-Object System.Drawing.Bitmap($winPath)
Write-Output ("REF {0}x{1}" -f $ref.Width, $ref.Height)
Write-Output ("WIN {0}x{1}" -f $win.Width, $win.Height)

function PointHex($bmp, $fx, $fy) {
    $x = [int]($fx * $bmp.Width); $y = [int]($fy * $bmp.Height)
    $c = $bmp.GetPixel($x, $y)
    return ("{0:0.00},{1:0.00} -> #{2:X2}{3:X2}{4:X2}" -f $fx, $fy, $c.R, $c.G, $c.B)
}

# G9: accent-yellow ink in the right panel band (value column). Predicate: warm ink, R and G well above B.
function WarmCount($bmp, $x1, $y1, $x2, $y2) {
    $xs = [int]($x1 * $bmp.Width); $xe = [int]($x2 * $bmp.Width)
    $ys = [int]($y1 * $bmp.Height); $ye = [int]($y2 * $bmp.Height)
    $n = 0
    for ($y = $ys; $y -lt $ye; $y++) {
        for ($x = $xs; $x -lt $xe; $x++) {
            $c = $bmp.GetPixel($x, $y)
            if ($c.R -gt 150 -and ($c.R - $c.B) -gt 60 -and ($c.G - $c.B) -gt 40) { $n++ }
        }
    }
    return $n
}

function Crop($bmp, $x1, $y1, $x2, $y2, $out, $scale) {
    $xs = [int]($x1 * $bmp.Width); $ys = [int]($y1 * $bmp.Height)
    $w = [int](($x2 - $x1) * $bmp.Width); $h = [int](($y2 - $y1) * $bmp.Height)
    $region = New-Object System.Drawing.Rectangle($xs, $ys, $w, $h)
    $clone = $bmp.Clone($region, $bmp.PixelFormat)
    $big = New-Object System.Drawing.Bitmap(($w * $scale), ($h * $scale))
    $g = [System.Drawing.Graphics]::FromImage($big)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
    $g.DrawImage($clone, 0, 0, ($w * $scale), ($h * $scale))
    $g.Dispose()
    $big.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
    $big.Dispose(); $clone.Dispose()
    Write-Output ("CROP {0} {1}x{2} scale={3}" -f (Split-Path $out -Leaf), ($w * $scale), ($h * $scale), $scale)
}

foreach ($p in @(0.30, 0.70)) {
    Write-Output ("REF canvas " + (PointHex $ref $p 0.25))
    Write-Output ("WIN canvas " + (PointHex $win $p 0.25))
    Write-Output ("REF canvas " + (PointHex $ref $p 0.85))
    Write-Output ("WIN canvas " + (PointHex $win $p 0.85))
}
Write-Output ("REF canvas " + (PointHex $ref 0.45 0.30))
Write-Output ("WIN canvas " + (PointHex $win 0.45 0.30))

Write-Output ("REF warm-value-pixels " + (WarmCount $ref 0.75 0.10 0.80 0.95))
Write-Output ("WIN warm-value-pixels " + (WarmCount $win 0.75 0.10 0.80 0.95))

Crop $ref 0.006 0.11 0.236 0.92 (Join-Path $outDir 'ref-left-column.png') 2
Crop $win 0.006 0.11 0.236 0.92 (Join-Path $outDir 'win-left-column.png') 4
$ref.Dispose(); $win.Dispose()
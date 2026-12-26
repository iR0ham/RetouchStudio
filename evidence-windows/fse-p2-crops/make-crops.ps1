# U7+ parity crops: 4x pill-row and section-header crops + header text luminance stats.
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

function BandStats($bmp, $x1, $y1, $x2, $y2) {
    $xs = [int]($x1 * $bmp.Width); $xe = [int]($x2 * $bmp.Width)
    $ys = [int]($y1 * $bmp.Height); $ye = [int]($y2 * $bmp.Height)
    $vals = New-Object 'System.Collections.Generic.List[int]'
    for ($y = $ys; $y -lt $ye; $y++) {
        for ($x = $xs; $x -lt $xe; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $vals.Add([int](0.2126 * $c.R + 0.7152 * $c.G + 0.0722 * $c.B))
        }
    }
    $vals.Sort()
    $n = $vals.Count
    $bright = @($vals | Where-Object { $_ -gt 80 }).Count
    return ("max={0} p95={1} p75={2} n={3} textPix={4}" -f $vals[$n - 1], $vals[[int]($n * 0.95)], $vals[[int]($n * 0.75)], $n, $bright)
}

function Crop4($bmp, $x1, $y1, $x2, $y2, $out) {
    $xs = [int]($x1 * $bmp.Width); $ys = [int]($y1 * $bmp.Height)
    $w = [int](($x2 - $x1) * $bmp.Width); $h = [int](($y2 - $y1) * $bmp.Height)
    $region = New-Object System.Drawing.Rectangle($xs, $ys, $w, $h)
    $clone = $bmp.Clone($region, $bmp.PixelFormat)
    $big = New-Object System.Drawing.Bitmap(($w * 4), ($h * 4))
    $g = [System.Drawing.Graphics]::FromImage($big)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
    $g.DrawImage($clone, 0, 0, ($w * 4), ($h * 4))
    $g.Dispose()
    $big.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
    $big.Dispose(); $clone.Dispose()
    Write-Output ("CROP {0} {1}x{2}" -f (Split-Path $out -Leaf), ($w * 4), ($h * 4))
}

Write-Output ("REF presets " + (BandStats $ref 0.765 0.140 0.800 0.170))
Write-Output ("REF skin    " + (BandStats $ref 0.765 0.190 0.800 0.222))
Write-Output ("REF shape   " + (BandStats $ref 0.765 0.806 0.800 0.846))
Write-Output ("REF eyes    " + (BandStats $ref 0.765 0.860 0.800 0.900))
Write-Output ("REF makeup  " + (BandStats $ref 0.765 0.910 0.800 0.950))
Write-Output ("WIN presets " + (BandStats $win 0.740 0.118 0.780 0.154))
Write-Output ("WIN skin    " + (BandStats $win 0.740 0.157 0.780 0.193))
Write-Output ("WIN shape   " + (BandStats $win 0.740 0.760 0.780 0.808))
Write-Output ("WIN eyes    " + (BandStats $win 0.740 0.798 0.780 0.846))
Write-Output ("WIN makeup  " + (BandStats $win 0.740 0.848 0.780 0.896))

Crop4 $ref 0.315 0.052 0.430 0.102 (Join-Path $outDir 'ref-pills-9-11.png')
Crop4 $win 0.300 0.052 0.420 0.114 (Join-Path $outDir 'win-pills-9-11.png')
Crop4 $ref 0.765 0.145 0.805 0.166 (Join-Path $outDir 'ref-header-presets.png')
Crop4 $ref 0.765 0.195 0.805 0.218 (Join-Path $outDir 'ref-header-skin.png')
Crop4 $ref 0.765 0.806 0.805 0.846 (Join-Path $outDir 'ref-header-shape.png')
Crop4 $win 0.738 0.123 0.782 0.150 (Join-Path $outDir 'win-header-presets.png')
Crop4 $win 0.738 0.162 0.782 0.189 (Join-Path $outDir 'win-header-skin.png')
$ref.Dispose(); $win.Dispose()
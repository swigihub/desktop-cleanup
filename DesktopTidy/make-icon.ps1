# Generate app.ico with raw bytes only (no Add-Type / csc needed)
$size = 64
$rad  = 13.0

# white bars: x0, x1, y0, y1
$bars = @(
    @(16, 48, 19, 25),
    @(16, 40, 29, 35),
    @(16, 32, 39, 45)
)

$pix = [byte[]]::new($size * $size * 4)   # BGRA, top-down

for ($y = 0; $y -lt $size; $y++) {
    for ($x = 0; $x -lt $size; $x++) {
        # ---- rounded rect coverage ----
        $dxa = $rad - $x
        $dxb = $x - ($size - 1 - $rad)
        $dx = [Math]::Max([Math]::Max($dxa, $dxb), 0.0)
        $dya = $rad - $y
        $dyb = $y - ($size - 1 - $rad)
        $dy = [Math]::Max([Math]::Max($dya, $dyb), 0.0)
        $dist = [Math]::Sqrt($dx * $dx + $dy * $dy)

        $bgA = [Math]::Min([Math]::Max($rad - $dist + 0.5, 0.0), 1.0)
        if ($bgA -le 0.0) { continue }

        # vertical gradient: lighter top, deeper bottom
        $t = $y / ($size - 1.0)
        $cr = 59  + (29  - 59)  * $t
        $cg = 130 + (78  - 130) * $t
        $cb = 246 + (216 - 246) * $t

        $rOut = [double]$cr
        $gOut = [double]$cg
        $bOut = [double]$cb

        # ---- white bars with 1px antialias ----
        $cov = 0.0
        foreach ($bar in $bars) {
            $x0 = $bar[0]; $x1 = $bar[1]; $y0 = $bar[2]; $y1 = $bar[3]
            if ($x -lt $x0 -or $x -gt $x1 -or $y -lt $y0 -or $y -gt $y1) { continue }

            $cx = [Math]::Min([Math]::Min($x - $x0 + 0.5, $x1 - $x + 0.5), 1.0)
            $cy = [Math]::Min([Math]::Min($y - $y0 + 0.5, $y1 - $y + 0.5), 1.0)
            $c = $cx * $cy
            if ($c -gt $cov) { $cov = $c }
        }

        if ($cov -gt 0.0) {
            $rOut = $rOut * (1 - $cov) + 255 * $cov
            $gOut = $gOut * (1 - $cov) + 255 * $cov
            $bOut = $bOut * (1 - $cov) + 255 * $cov
        }

        $i = ($y * $size + $x) * 4
        $pix[$i]     = [byte][Math]::Round($bOut)
        $pix[$i + 1] = [byte][Math]::Round($gOut)
        $pix[$i + 2] = [byte][Math]::Round($rOut)
        $pix[$i + 3] = [byte][Math]::Round($bgA * 255)
    }
}

# ---- assemble ICO ----
$maskRowBytes = [int]([Math]::Ceiling($size / 32.0) * 4)
$maskSize = $maskRowBytes * $size
$xorSize  = $size * $size * 4
$imgSize  = 40 + $xorSize + $maskSize

$ms = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($ms)

# ICONDIR
$bw.Write([UInt16]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]1)

# ICONDIRENTRY
$bw.Write([byte]$size)
$bw.Write([byte]$size)
$bw.Write([byte]0)
$bw.Write([byte]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]32)
$bw.Write([UInt32]$imgSize)
$bw.Write([UInt32]22)

# BITMAPINFOHEADER
$bw.Write([UInt32]40)
$bw.Write([Int32]$size)
$bw.Write([Int32]($size * 2))
$bw.Write([UInt16]1)
$bw.Write([UInt16]32)
$bw.Write([UInt32]0)
$bw.Write([UInt32]($xorSize + $maskSize))
$bw.Write([Int32]0)
$bw.Write([Int32]0)
$bw.Write([UInt32]0)
$bw.Write([UInt32]0)

# XOR data bottom-up
for ($y = $size - 1; $y -ge 0; $y--) {
    $bw.Write($pix, $y * $size * 4, $size * 4)
}

# AND mask all zero
$bw.Write([byte[]]::new($maskSize))

$bw.Flush()
$outPath = Join-Path $PSScriptRoot 'app.ico'
[System.IO.File]::WriteAllBytes($outPath, $ms.ToArray())
$bw.Close()
$ms.Close()

Write-Output ("OK -> {0} ({1} bytes)" -f $outPath, (Get-Item $outPath).Length)

# Generate ICO source HTML pages: pure white glyph, no transparency. (ASCII only)
$base = 'D:\AI\workbuddy\2026-12-04-16-55-29\icon-build'

# 必须显式按 UTF-8 读！PowerShell 5.1 默认 ANSI(GBK) 会把 id 里的中文读坏，
# 损坏字节会吞掉属性引号，导致 <g ...> 标签语法破裂、fill 失效回退成黑色。
$svg = [System.IO.File]::ReadAllText((Join-Path $base 'glyph.svg'), [System.Text.Encoding]::UTF8)
$tpl = [System.IO.File]::ReadAllText((Join-Path $base 'template.html'), [System.Text.Encoding]::UTF8)

# 删掉未使用的 id（里面是中文，正是编码炸弹的来源）
$svg = $svg -replace '\s+id="[^"]*"', ''

$svg = $svg -replace '(?s)<defs>.*?</defs>', ''
$svg = $svg -replace 'class="cls-1"', 'fill="#FFFFFF"'
$svg = $svg -replace 'class="cls-2"', ''
$svg = $svg -replace 'class="cls-3"', 'fill="#FFFFFF"'

$sizes = @(512, 256, 128, 64, 48, 32, 16)

foreach ($s in $sizes) {
    $r  = [int][Math]::Round($s * 0.22)
    $g  = [int][Math]::Round($s * 0.94)
    $bw = [Math]::Max(1, [int][Math]::Round($s / 128.0))

    $html = $tpl.Replace('{{S}}', "$s").Replace('{{R}}', "$r").Replace('{{G}}', "$g").Replace('{{BW}}', "$bw").Replace('{{SVG}}', $svg.trim())

    $out = Join-Path $base ("icon-$s.html")
    [System.IO.File]::WriteAllText($out, $html, (New-Object System.Text.UTF8Encoding($false)))
    Write-Output "wrote icon-$s.html (glyph=$g)"
}

# 在 Windows 上读取发布 EXE 的实际资源，检查常用 DPI 下的 LR 小图标。不会修改文件关联。
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw '请使用 Windows PowerShell 7 运行此检查' }
$file = (Resolve-Path -LiteralPath $Exe).Path
Add-Type -AssemblyName System.Drawing
if (!('LiteReaderTest.Icons' -as [type])) {
    Add-Type -Namespace LiteReaderTest -Name Icons -MemberDefinition @'
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    public static extern uint PrivateExtractIcons(string file, int index, int width, int height,
        out IntPtr icon, out uint id, uint count, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr icon);
'@
}

$ids = [Collections.Generic.HashSet[uint32]]::new()
foreach ($n in 16,20,24,28,30,32,36,40,44,48,60,64,72,80,96,128,256) {
    [IntPtr]$handle = 0
    [uint32]$id = 0
    $count = [LiteReaderTest.Icons]::PrivateExtractIcons($file, 0, $n, $n, [ref]$handle, [ref]$id, 1, 0)
    if ($count -ne 1 -or !$handle) { throw "无法从 EXE 提取 $n 像素图标" }
    try {
        $icon = [Drawing.Icon]::FromHandle($handle)
        $bmp = $icon.ToBitmap()
        try {
            if ($bmp.Width -ne $n -or $bmp.Height -ne $n -or !$ids.Add($id)) {
                throw "$n 像素图标的尺寸不正确或复用了其他尺寸"
            }
            $ink = @(0, 0)
            for ($y=0; $y -lt $n; $y++) {
                for ($x=0; $x -lt $n; $x++) {
                    $p = $bmp.GetPixel($x, $y)
                    if (($x -eq 0 -or $y -eq 0 -or $x -eq $n-1 -or $y -eq $n-1) -and $p.A -gt 0) {
                        throw "$n 像素图标缺少透明边距"
                    }
                    if ($x -ge .17*$n -and $x -lt .84*$n -and $y -ge .25*$n -and $y -lt .75*$n) {
                        if ($p.A -lt 255) { throw "$n 像素图标的字母区域有透明孔洞" }
                        if ($p.R -gt 180 -and $p.G -gt 180 -and $p.B -gt 180) {
                            $ink[[int]($x -ge $n/2)]++
                        }
                    }
                }
            }
            if ([Math]::Min($ink[0], $ink[1]) -lt .03*$n*$n) { throw "$n 像素图标缺少清晰的 L 或 R" }
        } finally { $bmp.Dispose(); $icon.Dispose() }
    } finally { [void][LiteReaderTest.Icons]::DestroyIcon($handle) }
}
Write-Output "PASS  Windows EXE 图标共 $($ids.Count) 个独立尺寸，透明边距和 LR 笔画均正常"

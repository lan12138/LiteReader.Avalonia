# 在 Windows 上交叉发布 Avalonia Linux 桌面版，交给 WSL 写入 Unix 权限并打包。
[CmdletBinding()]
param(
    [string]$Distro = '',
    [string]$OutDir = (Join-Path $PSScriptRoot '../dist-linux-x64')
)
$ErrorActionPreference = 'Stop'
$wslArgs = @()
if ($Distro) { $wslArgs = @('-d', $Distro) }
$work = [IO.Directory]::CreateTempSubdirectory('litereader-linux-').FullName
$out = [IO.Directory]::CreateDirectory($OutDir).FullName
dotnet publish "$PSScriptRoot/../LiteReader.Avalonia.csproj" -c Release -r linux-x64 --self-contained true `
    -p:EnableFnOS=false -p:PublishAot=false -p:PublishTrimmed=false -p:DebugType=None `
    --artifacts-path "$work/build" -o "$work/publish" --nologo -v:minimal
if ($LASTEXITCODE) { throw 'Linux 桌面版发布失败' }

$paths = foreach ($item in @("$PSScriptRoot/linux.py", "$work/publish", $out)) {
    $local = (Resolve-Path -LiteralPath $item).Path
    $path = wsl.exe @wslArgs --exec wslpath -a $local
    if ($LASTEXITCODE -or !$path) { throw "无法转换路径 $local" }
    $path.Trim()
}
wsl.exe @wslArgs --exec python3 $paths[0] $paths[1] --out $paths[2]
if ($LASTEXITCODE) { throw 'Linux 桌面版打包失败' }
Get-ChildItem -LiteralPath $out -File | Where-Object { $_.Name -match '\.(deb|tar\.gz)$' } | Get-FileHash

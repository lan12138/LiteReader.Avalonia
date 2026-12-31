# 在 Windows PowerShell 7 上构建用于飞牛应用中心手动安装的 x86-64 测试包。
[CmdletBinding()]
param(
    [string]$WorkDir = (Join-Path ([IO.Path]::GetTempPath()) ("litereader-fpk-" + [guid]::NewGuid().ToString('N'))),
    [string]$OutDir = (Join-Path $PSScriptRoot '../dist-linux-x64'),
    [string]$Distro = ''
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$work = [IO.Directory]::CreateDirectory($WorkDir).FullName
$out = [IO.Directory]::CreateDirectory($OutDir).FullName
$pack = Join-Path $work 'fnpack-linux-amd64'
$toolHash = 'F1C8579C161B4DEA79CBE193343A32A52B238A77312C73ADE7672880408A0269'
if (!(Test-Path -LiteralPath $pack)) {
    Invoke-WebRequest 'https://static2.fnnas.com/fnpack/fnpack-1.3.4-linux-amd64' -OutFile $pack
}
if ((Get-FileHash -LiteralPath $pack).Hash -ne $toolHash) { throw 'fnpack 校验失败' }
$stage = Join-Path $work ('stage-' + [guid]::NewGuid().ToString('N'))
$root = Join-Path $stage 'litereader'
$client = Join-Path $work 'client'
$www = Join-Path $root 'app/www'
$server = Join-Path $root 'app/server'
$icons = Join-Path $root 'app/ui/images'
foreach ($dir in @($client, $root, $www, $server, $icons, "$root/wizard")) {
    $null = [IO.Directory]::CreateDirectory($dir)
}
Copy-Item -Path "$PSScriptRoot/package/*" -Destination $root -Recurse -Force
$version = ((Get-Content -LiteralPath "$root/manifest" | Where-Object { $_ -match '^version\s*=' }) -split '=')[1].Trim()
foreach ($action in 'install','uninstall','upgrade','config') {
    foreach ($step in 'init','callback') {
        [IO.File]::WriteAllText("$root/cmd/" + $action + '_' + $step, "#!/bin/sh`nexit 0`n")
    }
}
# 编译产物放在临时目录。安装时无需 Docker、Node.js、系统 .NET 或系统图形环境。
dotnet publish "$PSScriptRoot/../LiteReader.Avalonia.csproj" -c Release -r linux-x64 --self-contained true `
    -p:EnableFnOS=true -p:PublishAot=false -p:PublishTrimmed=false -p:DebugType=None `
    --artifacts-path "$work/fnbuild" -o $server --nologo -v:minimal
if ($LASTEXITCODE) { throw 'Linux 发布失败' }
Copy-Item -Path "$PSScriptRoot/web/*" -Destination $client -Force
Push-Location -LiteralPath $client
try {
    npm.cmd ci --ignore-scripts --no-audit --no-fund --prefer-offline
    if ($LASTEXITCODE) { throw '安装前端依赖失败' }
    & "$client/node_modules/.bin/esbuild.cmd" app.js --bundle --minify --target=es2020 "--outfile=$www/app.js"
    if ($LASTEXITCODE) { throw '打包脚本失败' }
    Copy-Item -LiteralPath app.css,index.html -Destination $www
    $licenses = [Text.StringBuilder]::new()
    $null = $licenses.AppendLine([IO.File]::ReadAllText("$server/LICENSE")).AppendLine()
    $null = $licenses.AppendLine([IO.File]::ReadAllText("$server/THIRD-PARTY-NOTICES.txt")).AppendLine()
    $null = $licenses.AppendLine("Web client dependencies").AppendLine()
    foreach ($pkg in (Get-Content package-lock.json -Raw | ConvertFrom-Json -AsHashtable).packages.Keys) {
        if (!$pkg -or $pkg -match 'esbuild') { continue }
        if ($pkg -eq 'node_modules/@trimjs/web-app') {
            # 飞牛官方 JS SDK 包仅提供 README 和包元数据。
            $meta = Get-Content -LiteralPath "$pkg/package.json" -Raw | ConvertFrom-Json
            $null = $licenses.AppendLine("$($meta.name) $($meta.version)").AppendLine($meta.repository.url).AppendLine()
            continue
        }
        $license = Get-ChildItem -LiteralPath $pkg -Filter 'LICENSE*' -File | Select-Object -First 1
        if (!$license) { throw "缺少许可证 $pkg" }
        $null = $licenses.AppendLine($pkg.Substring('node_modules/'.Length)).AppendLine(
            [IO.File]::ReadAllText($license.FullName)).AppendLine()
    }
    [IO.File]::WriteAllText("$www/licenses.txt", $licenses.ToString())
} finally { Pop-Location }

# 复用桌面工程图标。
Add-Type -AssemblyName System.Drawing
$png = (Resolve-Path "$PSScriptRoot/../Assets/icon.png").Path
$large = [Drawing.Bitmap]::FromFile($png)
try {
    # 源图的白色字母使用了透明通道，在暗色桌面上需恢复为不透明白色。
    for ($y=0; $y -lt $large.Height; $y++) {
        for ($x=0; $x -lt $large.Width; $x++) {
            $pixel = $large.GetPixel($x,$y)
            if ($pixel.A -eq 0 -and $pixel.R -eq 255 -and $pixel.G -eq 255 -and $pixel.B -eq 255) {
                $large.SetPixel($x,$y,[Drawing.Color]::White)
            }
        }
    }
    $large.Save("$icons/icon_256.png", [Drawing.Imaging.ImageFormat]::Png)
    Copy-Item -LiteralPath "$icons/icon_256.png" -Destination "$www/icon.png"
    Copy-Item -LiteralPath "$icons/icon_256.png" -Destination "$root/ICON_256.PNG"
    $small = [Drawing.Bitmap]::new($large, 64, 64)
    try { $small.Save("$icons/icon_64.png", [Drawing.Imaging.ImageFormat]::Png) }
    finally { $small.Dispose() }
} finally { $large.Dispose() }
Copy-Item -LiteralPath "$icons/icon_64.png" -Destination "$root/ICON.PNG"

Push-Location -LiteralPath $stage
try {
    $wslArgs = @()
    if ($Distro) { $wslArgs = @('-d', $Distro) }
    $linuxPaths = foreach ($path in @("$PSScriptRoot/pack.py", $root, $pack)) {
        $local = (Resolve-Path -LiteralPath $path).Path
        $posix = wsl.exe @wslArgs --exec wslpath -a $local
        if ($LASTEXITCODE -or !$posix) { throw "路径转换失败 $local" }
        $posix.Trim()
    }
    wsl.exe @wslArgs --exec python3 @linuxPaths
    if ($LASTEXITCODE) { throw 'fnpack 构建失败' }
    $fpk = @(Get-ChildItem -LiteralPath $stage -Filter '*.fpk' -File -Recurse)
    if ($fpk.Count -ne 1) { throw '未找到唯一的安装包' }
    $dest = Join-Path $out "LiteReader-fnOS-$version-x86_64.fpk"
    Copy-Item -LiteralPath $fpk[0].FullName -Destination $dest -Force
    Get-FileHash -LiteralPath $dest
} finally { Pop-Location }

"""将干净的 linux-x64 自包含桌面发布目录打成 tar.gz 和 deb。可在 WSL 中执行。"""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

SRC = Path(__file__).resolve().parents[1]
DESKTOP = """[Desktop Entry]
Type=Application
Name=LiteReader
GenericName=Code Reader
GenericName[zh_CN]=代码阅读器
Comment=Read and edit text, source code and logs
Comment[zh_CN]=阅读和编辑文本、代码与日志
Icon=lite-reader
Exec=/opt/litereader/LiteReader %F
Terminal=false
Categories=Utility;TextEditor;
MimeType=text/plain;text/markdown;text/x-csrc;text/x-chdr;text/x-c++src;text/x-c++hdr;text/x-python;text/x-java;text/x-csharp;text/x-script.python;text/x-shellscript;application/json;application/xml;text/xml;application/x-yaml;text/yaml;application/sql;
StartupNotify=true
"""
CONTROL = """Package: litereader
Version: {version}
Section: editors
Priority: optional
Architecture: amd64
Maintainer: LiteReader local build <litereader@localhost>
Installed-Size: {size}
Depends: libc6 (>= 2.35), libstdc++6, libgcc-s1, libssl3 | libssl3t64, zlib1g, libfontconfig1, libfreetype6, libx11-6, libxext6, libxrandr2, libxcursor1, libxi6, libxrender1, libxfixes3, libice6, libsm6, libxkbcommon0
Recommends: fonts-noto-cjk, libgl1
Description: Lightweight text and source code editor
 Avalonia desktop application with syntax highlighting, tabbed editing
 and encoding-aware file saving. Includes the .NET runtime.
"""


def desktop_version(source):
    deps = json.loads((source / "LiteReader.deps.json").read_text(encoding="utf-8"))
    if not deps["runtimeTarget"]["name"].endswith("/linux-x64"):
        raise ValueError("需要 linux-x64 发布目录")
    if (source / "Microsoft.AspNetCore.dll").exists():
        raise ValueError("请指定独立的桌面发布目录，不要使用飞牛服务目录")
    for name in ("LiteReader", "LiteReader.dll", "libcoreclr.so", "libSkiaSharp.so", "libHarfBuzzSharp.so",
                 "LICENSE", "THIRD-PARTY-NOTICES.txt", "notices/dotnet.txt", "notices/skiasharp.txt"):
        if not (source / name).is_file():
            raise FileNotFoundError(name)
    version, = [key.split("/")[1] for key in deps["libraries"] if key.startswith("LiteReader/")]
    if not re.fullmatch(r"\d+\.\d+\.\d+", version):
        raise ValueError(f"不支持的版本 {version}")
    return version


def build(source, output):
    version = desktop_version(source)
    output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="litereader-linux-") as tmp:
        root = Path(tmp) / "deb"
        app = root / "opt/litereader"
        shutil.copytree(source, app, ignore=shutil.ignore_patterns("*.pdb"))
        for directory in ["DEBIAN", "usr/bin", "usr/share/applications", "usr/share/icons/hicolor/256x256/apps",
                          "usr/share/doc/litereader"]:
            (root / directory).mkdir(parents=True)
        (root / "usr/share/doc/litereader/copyright").write_bytes(
            (app / "LICENSE").read_bytes() + b"\n" + (app / "THIRD-PARTY-NOTICES.txt").read_bytes())
        (root / "usr/bin/litereader").symlink_to("/opt/litereader/LiteReader")
        (root / "usr/share/applications/lite-reader.desktop").write_text(DESKTOP, encoding="utf-8")
        shutil.copyfile(SRC / "Assets/icon.png", root / "usr/share/icons/hicolor/256x256/apps/lite-reader.png")
        size = sum((p.stat().st_size + 1023) // 1024 for p in root.rglob("*") if p.is_file() and not p.is_symlink())
        (root / "DEBIAN/control").write_text(CONTROL.format(version=version, size=size), encoding="utf-8")
        # NTFS 不保留每个文件的 Linux 模式，打包前重设目录、程序和普通文件权限。
        for item in [root, *root.rglob("*")]:
            if not item.is_symlink():
                item.chmod(0o755 if item.is_dir() or item in (app / "LiteReader", app / "createdump") else 0o644)

        archive = Path(tmp) / f"LiteReader-linux-x64-{version}.tar.gz"
        deb = Path(tmp) / f"litereader_{version}_amd64.deb"
        epoch = os.environ.get("SOURCE_DATE_EPOCH", str(int((source / "LiteReader.dll").stat().st_mtime)))
        # dpkg-deb 只截断过新的时间，显式指定构建时间时也要归一化复用的旧中间文件。
        if "SOURCE_DATE_EPOCH" in os.environ:
            for item in [root, *root.rglob("*")]:
                os.utime(item, (int(epoch), int(epoch)), follow_symlinks=False)
        subprocess.run(["tar", "--sort=name", "--owner=0", "--group=0", "--numeric-owner",
                        f"--mtime=@{epoch}", f"--transform=s,^litereader,LiteReader-{version},",
                        "-czf", archive, "-C", app.parent, app.name], check=True)
        subprocess.run(["dpkg-deb", "--build", "--root-owner-group", "-Zgzip", "-z6", root, deb],
                       env=dict(os.environ, SOURCE_DATE_EPOCH=epoch), check=True)
        for package in (archive, deb):
            shutil.copyfile(package, output / package.name)
            print(output / package.name)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("publish", type=Path)
    parser.add_argument("--out", type=Path, default=SRC / "dist-linux-x64")
    args = parser.parse_args()
    build(args.publish.resolve(strict=True), args.out.resolve())

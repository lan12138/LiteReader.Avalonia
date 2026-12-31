"""用 WSL 的 Linux 文件系统保留可执行权限，避免 NTFS 目录被全部打成 0777。"""
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

source = Path(sys.argv[1]).resolve(strict=True)
tool = Path(sys.argv[2]).resolve(strict=True)
with tempfile.TemporaryDirectory(prefix="litereader-fnpack-") as tmp:
    root = Path(tmp) / "litereader"
    shutil.copytree(source, root)
    for item in [root, *root.rglob("*")]:
        executable = item.is_dir() or item.parent == root / "cmd" or item == root / "app/server/LiteReader"
        item.chmod(0o755 if executable else 0o644)
    tool_copy = Path(tmp) / "fnpack"
    shutil.copyfile(tool, tool_copy)
    tool_copy.chmod(0o700)
    subprocess.run([str(tool_copy), "build", "--nosign", "-d", str(root)], cwd=tmp, check=True)
    shutil.copyfile(Path(tmp) / "litereader.fpk", source.parent / "litereader.fpk")

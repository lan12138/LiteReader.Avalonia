#!/usr/bin/env bash
# 在普通账号的独立 Linux 用户和挂载命名空间内运行，不需要 sudo 或真实飞牛环境。
set -euo pipefail
test "$(id -u)" -ne 0 || { echo "请使用普通账号运行" >&2; exit 1; }
package=$(realpath "$1")
source_dir=$(cd "$(dirname "$0")" && pwd)
root=$(mktemp -d /tmp/lr-permissions.XXXXXXXX)
trap 'rmdir "$root"' EXIT
unshare --user --map-root-user --mount --fork bash -euc '
root=$1
mount -t tmpfs none "$root"
mkdir "$root"/{usr,proc,etc,dev,vol1,run,tmp,var}
for d in lib lib64 bin sbin; do ln -s "usr/$d" "$root/$d"; done
ln -s /run "$root/var/run"
for d in usr proc etc dev; do mount --rbind "/$d" "$root/$d"; done
cp "$2"/verify{,_permissions}.py "$root/"
cp "$3" "$root/reader.fpk"
touch "$root/.litereader-isolated-test"
chroot "$root" /usr/bin/env -i PATH=/usr/bin:/bin LANG=C.UTF-8 /usr/bin/python3 -B /verify.py /reader.fpk --permissions
' bash "$root" "$source_dir" "$package"

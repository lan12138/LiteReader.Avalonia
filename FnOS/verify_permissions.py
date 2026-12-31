"""只在 verify_permissions.sh 创建的临时文件系统内模拟飞牛的授权接口。"""
from http.server import BaseHTTPRequestHandler
import json
import os
from pathlib import Path
from socketserver import UnixStreamServer
from threading import Thread


def check_permissions(request, invoke, env):
    if not Path("/.litereader-isolated-test").is_file() or list(Path("/vol1").iterdir()):
        raise RuntimeError("请使用 verify_permissions.sh 创建一次性验证环境")
    home = Path("/vol1/1000")
    mine, shared, direct = home / "授权文件夹", Path("/vol1/共享"), home / "单文件.SQL"
    sub = mine / "子目录"
    sub.mkdir(parents=True)
    shared.mkdir()
    direct.write_text("SELECT 123")
    sql = mine / "示例 +#1.sql"
    sql.write_bytes("SELECT '你好'\r\n".encode("gbk"))
    private = mine / "不返回.sql"
    private.write_text("ignored")
    other = home / "授权文件夹外"
    other.mkdir()
    (other / "示例.sql").write_text("not in the authorized folder")
    locked = shared / "只读.sql"
    locked.write_text("SELECT 2")
    (mine / "链接.sql").symlink_to(direct)
    (mine / "目录链接").symlink_to(other)
    (mine / "硬链接.sql").hardlink_to(private)
    (mine / ".隐藏").write_text("hidden")
    (mine / "二进制.bin").write_bytes(b"a\0b")
    os.mkfifo(mine / "管道.sql")
    for i in range(147):
        (sub / f"{i:03d}.txt").write_text(str(i))
    access = {"mine": True, "read": True, "write": True, "online": True}
    key = "local-test-only"
    env["TRIM_API_TOKEN"] = key

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_POST(self):
            assert self.headers["Authorization"] == "Bearer " + key
            assert self.path == "/api/v1/trimapp"
            if self.headers.get("Transfer-Encoding") == "chunked":
                raw = bytearray()
                while True:
                    length = int(self.rfile.readline(), 16)
                    raw.extend(self.rfile.read(length))
                    assert self.rfile.readline() == b"\r\n"
                    if length == 0:
                        break
            else:
                raw = self.rfile.read(int(self.headers["Content-Length"]))
            packet = json.loads(raw)
            assert packet["appName"] == "litereader" and packet["reqId"]
            req, args = packet["req"], packet["data"]
            owner = args.get("uid") in [1000, 90503]
            if req == "trim.file.getUserAccessibleFolders":
                data = {"paths": [str(mine) + "/"] if owner and access["mine"] else []}
            elif req == "trim.file.getSharedAccessibleFolders":
                data = {"paths": [str(shared)]}
            elif req == "trim.file.checkUserACL":
                assert isinstance(args["uid"], int) and 0 < len(args["path"]) <= 64
                data = [{"path": name,
                         "readable": access["read"] and name != str(private) and
                         (owner or name.startswith(str(shared))),
                         "writable": access["write"] and owner and name != str(locked)}
                        for name in args["path"]]
            else:
                raise AssertionError(req)
            raw = json.dumps({"code": 0 if access["online"] else 1, "data": data, "msg": ""}).encode()
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(raw)))
            self.end_headers()
            self.wfile.write(raw)

    def get(path, status=200, **kwargs):
        return request("/api/nas/file", str(path), expected=status, **kwargs)

    with UnixStreamServer("/var/run/trim_open_gateway_apiscope.socket", Handler) as api:
        Thread(target=api.serve_forever, daemon=True).start()
        invoke("start")
        try:
            assert set(request("/api/roots")["paths"]) == {str(mine), str(shared)}
            assert request("/api/roots", uid="1001")["paths"] == [str(shared)]
            request("/api/folder", str(mine), uid="1001", expected=403)
            request("/api/folder", str(home), expected=403)
            page = request("/api/folder", str(mine))
            listed = [entry["name"] for entry in page["entries"]]
            assert page["parent"] is None and sql.name in listed and sub.name in listed
            assert not {private.name, ".隐藏", "链接.sql", "目录链接"}.intersection(listed)
            first = request("/api/folder", str(sub))
            second = request("/api/folder", str(sub), extra="&offset=" + str(first["next"]))
            assert second["parent"] == str(mine) and second["next"] is None
            assert len({item["name"] for item in first["entries"] + second["entries"]}) == 147
            get(private, 403)
            get(direct, 403)
            get(direct, 403, uid="1001", extra="&entry=1")
            assert not get(direct, extra="&entry=1")["writable"]
            assert request("/api/nas/download", str(direct), extra="&entry=1") == direct.read_bytes()
            request("/api/nas/save", str(direct), b"no", expected=403, extra="&entry=1")
            get(other / "示例.sql", 403)
            get(mine / "二进制.bin", 415)
            for name in ["链接.sql", "目录链接/示例.sql", "硬链接.sql", "管道.sql"]:
                get(mine / name, 403)
            request("/api/folder", str(mine / "目录链接"), expected=403)
            assert not get(locked)["writable"]
            request("/api/nas/save", str(locked), b"no", expected=403)
            print("PASS  account scopes, shared/individual grants, paging, links, special files and read-only files")
            doc = get(sql)
            assert doc["path"] == str(sql) and doc["encoding"] == "GBK" and doc["writable"]
            assert get(sql, extra="&entry=1")["writable"]
            inode, raw = sql.stat().st_ino, sql.read_bytes()
            assert request("/api/nas/download", str(sql)) == raw
            value = "SELECT '🍊'\r\n".encode()
            request("/api/nas/save", str(sql), value, doc["revision"], 422)
            assert sql.read_bytes() == raw
            access["write"] = False
            request("/api/nas/save", str(sql), value, doc["revision"], 403)
            access["write"] = True
            access["read"] = False
            get(sql, 403)
            assert request("/api/roots")["paths"] == []
            access["read"] = True
            access["mine"] = False
            request("/api/nas/save", str(sql), value, doc["revision"], 403)
            request("/api/nas/download", str(sql), expected=403)
            access["mine"] = True
            access["online"] = False
            get(sql, 503)
            access["online"] = True
            assert sql.read_bytes() == raw
            revision = request("/api/nas/save", str(sql), value, doc["revision"], convert=True)["revision"]
            assert sql.read_bytes() == value and inode == sql.stat().st_ino
            request("/api/nas/save", str(sql), b"old", doc["revision"], 409)
            sql.write_bytes(b"external")
            request("/api/nas/save", str(sql), b"old", revision, 409)
            assert sql.read_bytes() == b"external"
            print("PASS  changing permissions, service failure, encoding, original file identity and stale saves")
        finally:
            api.shutdown()

"""在 Linux 临时目录验证本项目生成的 FPK。使用 Python 3.12+，不访问 NAS。"""
import http.client
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import tarfile
import tempfile
from urllib.parse import quote


def verify(package, root):
    app, var = root / "app", root / "var"
    app.mkdir()
    var.mkdir()
    for archive, parent in [(package, root), (root / "app.tgz", app)]:
        with tarfile.open(archive) as tar:
            tar.extractall(parent, filter="data")
    for executable in (app / "server/LiteReader", root / "cmd/main"):
        assert os.access(executable, os.X_OK) and not executable.stat().st_mode & 0o022
    privileges = json.loads((root / "config/privilege").read_text())
    assert privileges["defaults"]["run-as"] == "package"
    entry = json.loads((app / "ui/config").read_text())[".url"]["litereader.main"]
    assert entry["gatewayPrefix"] == entry["url"] == "/app/litereader"
    assert entry["gatewaySocket"] == "app.sock" and entry["allUsers"] is False
    assert {"sql", "json", "txt", "md", "py", "cs"} <= set(entry["fileTypes"])
    assert len(entry["fileTypes"]) == len(set(entry["fileTypes"]))
    scope = json.loads((root / "config/resource").read_text())["api-scope"]
    assert set(scope) == {"trim.file.sharedAccess", "trim.file.userAccess", "trim.file.userAcl"}
    manifest = dict(line.split("=", 1) for line in (root / "manifest").read_text().splitlines() if "=" in line)
    settings = {k.strip(): v.strip() for k, v in manifest.items()}
    assert settings["micro_app"] == "true" and settings["disable_authorization_path"] == "false"
    env = dict(os.environ, TRIM_APPDEST=str(app), TRIM_PKGVAR=str(var), TRIM_APPVER="test")
    env.pop("TRIM_API_TOKEN", None)

    def invoke(action, expected=0):
        result = subprocess.run([root / "cmd/main", action], env=env, timeout=35)
        assert result.returncode == expected, (action, result.returncode)

    class Local(http.client.HTTPConnection):
        def connect(self):
            self.sock = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
            self.sock.settimeout(10)
            self.sock.connect(str(app / "app.sock"))

    def request(path, name="", data=None, revision="", expected=200, uid="1000", convert=False,
                api_header=True, site="same-origin", extra=""):
        headers = {"X-Revision": revision, "Sec-Fetch-Site": site}
        if api_header:
            headers["X-LiteReader"] = "1"
        if uid:
            headers["X-Trim-Userid"] = uid
        url = "/app/litereader" + path + "?name=" + quote(name, safe="") + extra
        if convert:
            url += "&utf8=1"
        client = Local("localhost")
        try:
            client.request("POST" if data is not None else "GET", url, data, headers)
            response = client.getresponse()
            body = response.read()
            assert response.status == expected, (path, name, expected, response.status, body[:100])
            if path.endswith("/download") and expected == 200:
                assert response.getheader("Content-Type") == "application/octet-stream"
            elif expected == 200 and path.startswith("/api/"):
                return json.loads(body)
            return body
        finally:
            client.close()

    invoke("status", 3)
    try:
        invoke("start")
        invoke("status")
        assert (var / "tested-test").is_file()
        request("", expected=401, uid=None)
        request("/api/files", expected=401, uid="0")
        request("/api/files", expected=403, api_header=False)
        request("/api/save", "other.txt", b"text", expected=403, site="cross-site")
        assert b"LiteReader" in request("")
        for asset in ("/app.js", "/app.css", "/icon.png", "/callback.html"):
            assert len(request(asset)) > 100
        license_text = (app / "server/LICENSE").read_bytes()
        assert b"SPDX-License-Identifier: LicenseRef-MITNC-1.1" in license_text
        notices = request("/licenses.txt")
        assert notices.startswith(license_text) and b"@codemirror/view" in notices
        assert (app / "server/THIRD-PARTY-NOTICES.txt").read_bytes() in notices
        for name in ("dotnet", "aspnetcore", "skiasharp"):
            assert (app / f"server/notices/{name}.txt").stat().st_size > 100
        assert request("/api/files")["files"] == []
        print("PASS  FPK executable modes, startup, editor self-check, session guard and assets")
        for invalid in ("../note", "/tmp/file.txt", "/vol1", "/vol1/1000/../note", "/vol1/1000/.hidden",
                        "/vol1/1000/@appdata/file", "/vol1//file", "/vol1/1000/dir\\file", "/vol1/1000/\x00"):
            for endpoint in ("/api/folder", "/api/nas/file", "/api/nas/download"):
                request(endpoint, invalid, expected=400)
            request("/api/nas/save", invalid, b"invalid", expected=400)
        request("/api/roots", expected=401, uid=None)
        request("/api/roots", expected=403, api_header=False)
        request("/api/nas/file", "/vol1/1000/a.dat", expected=403, extra="&entry=1")
        request("/api/folder", "/vol1/1000", expected=400, extra="&offset=-1")
        request("/api/roots", expected=503)
        request("/api/nas/file", "/vol1/1000/a.sql", expected=503, extra="&entry=1")
        print("PASS  file associations, scope declarations, invalid paths and missing authorization")
        for encoding, bom in [("utf-8", b""), ("utf-8-sig", b""), ("utf-16-le", b"\xff\xfe"),
                              ("utf-16-be", b"\xfe\xff"), ("gbk", b"")]:
            name = "编码 " + encoding + ".sql"
            text = "SELECT '中文'\r\n"
            raw = bom + text.encode(encoding)
            doc = request("/api/import", name, raw)
            assert doc["text"] == text and doc["language"] == "SQL" and doc["eol"] == "CRLF"
            request("/api/import", name, raw, expected=409)
            request("/api/save", name, b"duplicate", expected=409)
            request("/api/document", name, uid="1001", expected=404)
            updated = request("/api/save", name, (text + "END").encode(), doc["revision"])
            assert request("/api/download", name) == bom + (text + "END").encode(encoding)
            request("/api/save", name, b"obsolete", doc["revision"], 409)
            assert request("/api/document", name)["text"] == text + "END"
            if encoding == "gbk":
                changed = (text + "😀").encode()
                request("/api/save", name, changed, updated["revision"], 422)
                assert request("/api/download", name) == (text + "END").encode(encoding)
                request("/api/save", name, changed, updated["revision"], convert=True)
                assert request("/api/download", name) == changed
        print("PASS  UTF-8/BOM, UTF-16 LE/BE, GBK, CRLF, conflicts, isolated accounts, UTF-8 conversion")
        request("/api/import", "invalid.bin", b"\x00\x01", expected=415)
        request("/api/import", "large.txt", b"a" * (8 * 1024 * 1024 + 1), expected=413)
        request("/api/save", "over.txt", b"a" * (8 * 1024 * 1024 + 1), expected=413)
        request("/api/save", "invalid.txt", b"\xff", expected=400)
        for name in ("../note", "/tmp/note", "dir/note", ".hidden"):
            request("/api/document", name, expected=400)
        assert len(request("/api/files")["files"]) == 5
        mixed = request("/api/import", "mix.txt", b"a\r\nb\nc")
        assert mixed["mixed"] and request("/api/download", "mix.txt") == b"a\r\nb\nc"
        assert request("/api/files", uid="1001")["files"] == []
        invoke("stop")
        invoke("status", 3)
        invoke("start")
        assert len(request("/api/files")["files"]) == 6
        assert request("/api/document", "mix.txt")["revision"] == mixed["revision"]
        print("PASS  import and path limits, stop, restart and persistent documents")
        name = "原编码.md"
        raw = "# 中文\r\n".encode("gbk")
        md = request("/api/import", name, raw)
        assert md["encoding"] == "GBK"
        changed = "# 中文😀\r\n".encode()
        request("/api/save", name, changed, md["revision"], 422)
        assert request("/api/download", name) == raw
        request("/api/save", name, changed, md["revision"], convert=True)
        assert request("/api/download", name) == changed
        print("PASS  Markdown uses the same encoding on import and save, including confirmed conversion")
        if len(sys.argv) == 3 and sys.argv[2] == "--permissions":
            from verify_permissions import check_permissions
            invoke("stop")
            check_permissions(request, invoke, env)
    finally:
        invoke("stop")
    invoke("status", 3)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="lr-check-") as folder:
        verify(Path(sys.argv[1]), Path(folder))

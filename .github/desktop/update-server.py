"""Stands in for GitHub and the website in the update test.
   update-server.py VERSION FOLDER_OF_PACKAGES REPORTS_FILE : port 8123 gives /latest, /files/NAME and takes /api/app"""
import hashlib, http.server, json, os, sys

version, folder, reports = sys.argv[1:4]


def release():
    assets = []
    for name in sorted(os.listdir(folder)):
        with open(os.path.join(folder, name), "rb") as f:
            digest = hashlib.file_digest(f, "sha256").hexdigest()
        assets.append({"name": name, "browser_download_url": f"http://127.0.0.1:8123/files/{name}",
                       "size": os.path.getsize(os.path.join(folder, name)), "digest": "sha256:" + digest})
    return json.dumps({"tag_name": "v" + version, "html_url": "", "assets": assets}).encode()


LATEST = release()


class Handler(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path == "/latest":
            self.send_response(200)
            self.send_header("Content-Length", str(len(LATEST)))
            self.end_headers()
            self.wfile.write(LATEST)
            return
        path = os.path.join(folder, os.path.basename(self.path))
        self.send_response(200)
        self.send_header("Content-Length", str(os.path.getsize(path)))
        self.end_headers()
        with open(path, "rb") as f:
            while chunk := f.read(1 << 20):
                self.wfile.write(chunk)

    def do_POST(self):
        body = self.rfile.read(int(self.headers["Content-Length"]))
        with open(reports, "ab") as f:
            f.write(body + b"\n")
        self.send_response(204)
        self.end_headers()

    def log_message(self, *args):
        pass


http.server.ThreadingHTTPServer(("127.0.0.1", 8123), Handler).serve_forever()

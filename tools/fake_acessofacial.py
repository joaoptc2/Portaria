#!/usr/bin/env python3
"""
AcessoFacial FALSO — só para desenvolvimento e demonstração, sem servidor facial nem catraca.

Responde às mesmas rotas que a Ponte usa (api/auth/login e api/portaria/visitors/*):
  - o cadastro fica "synced" depois de SYNC_SECONDS;
  - a pessoa "passa na catraca" ENTRY_SECONDS depois do cadastro;
  - nome contendo "semrosto" simula a recusa do aparelho (foto sem rosto).

Uso:  python3 tools/fake_acessofacial.py  [porta, padrão 5005]
Na Ponte: AcessoFacial:BaseUrl=http://localhost:5005 e
          AcessoFacial:TurnstileControllerIds=["11111111-1111-1111-1111-111111111111"]
"""
import json
import re
import sys
import time
import uuid
from email.parser import BytesParser
from email.policy import default
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

SYNC_SECONDS = 3
ENTRY_SECONDS = 12
TURNSTILE = "11111111-1111-1111-1111-111111111111"
visitors = {}


def now_iso():
    return time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())


class Handler(BaseHTTPRequestHandler):
    def _send(self, code, body=None):
        data = b"" if body is None else (body.encode() if isinstance(body, str) else json.dumps(body).encode())
        self.send_response(code)
        self.send_header("Content-Type", "application/json" if body is not None and not isinstance(body, str) else "text/plain; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def _authorized(self):
        return self.headers.get("Authorization", "").startswith("Bearer fake-")

    def do_POST(self):
        length = int(self.headers.get("Content-Length", 0))
        raw = self.rfile.read(length)
        if self.path == "/api/auth/login":
            return self._send(200, {"token": "fake-" + uuid.uuid4().hex, "role": "Reception"})
        if not self._authorized():
            return self._send(401)
        if self.path == "/api/portaria/visitors":
            msg = BytesParser(policy=default).parsebytes(
                b"Content-Type: " + self.headers["Content-Type"].encode() + b"\r\n\r\n" + raw)
            fields, photo = {}, None
            for part in msg.iter_parts():
                name = part.get_param("name", header="content-disposition")
                if name == "facePhoto":
                    photo = part.get_payload(decode=True)
                else:
                    fields.setdefault(name, []).append(part.get_content().strip())
            name = (fields.get("Name") or [""])[0]
            if not photo:
                return self._send(400, "facePhoto é obrigatório.")
            vid = str(uuid.uuid4())
            visitors[vid] = {"name": name, "created": time.time(), "revoked": False,
                             "controllers": fields.get("ControllerIds", []), "photo_bytes": len(photo)}
            print(f"[fake] cadastro: {name} ({len(photo)} bytes) catracas={fields.get('ControllerIds')} validade={fields.get('ValidUntil')}", flush=True)
            return self._send(201, {"id": vid, "userCode": len(visitors)})
        return self._send(404)

    def do_GET(self):
        if not self._authorized():
            return self._send(401)
        if self.path == "/api/portaria/visitors/controllers":
            return self._send(200, [{"id": TURNSTILE, "name": "Catraca Térreo 1"}])
        m = re.match(r"^/api/portaria/visitors/([0-9a-f-]+)/(status|entries)$", self.path)
        if not m or m.group(1) not in visitors:
            return self._send(404)
        v = visitors[m.group(1)]
        age = time.time() - v["created"]
        if m.group(2) == "status":
            if v["revoked"]:
                overall, err = "revoked", None
            elif "semrosto" in v["name"].lower().replace(" ", ""):
                overall, err = "failed", "Foto sem rosto detectável (código 3)."
            else:
                overall, err = ("synced", None) if age >= SYNC_SECONDS else ("pending", None)
            return self._send(200, {"id": m.group(1), "overall": overall,
                                    "controllers": [{"controllerId": TURNSTILE, "state": overall, "lastError": err}]})
        if age >= ENTRY_SECONDS and not v["revoked"]:
            return self._send(200, [{"timestampUtc": now_iso(), "controllerId": TURNSTILE, "controllerName": "Catraca Térreo 1"}])
        return self._send(200, [])

    def do_DELETE(self):
        if not self._authorized():
            return self._send(401)
        m = re.match(r"^/api/portaria/visitors/([0-9a-f-]+)$", self.path)
        if not m or m.group(1) not in visitors:
            return self._send(404)
        visitors[m.group(1)]["revoked"] = True
        print(f"[fake] revogado: {visitors[m.group(1)]['name']}", flush=True)
        return self._send(204)

    def log_message(self, *args):
        pass


if __name__ == "__main__":
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 5005
    print(f"AcessoFacial falso em http://localhost:{port}", flush=True)
    ThreadingHTTPServer(("0.0.0.0", port), Handler).serve_forever()

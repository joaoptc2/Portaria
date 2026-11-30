#!/usr/bin/env python3
"""
AcessoFacial FALSO — só para desenvolvimento e demonstração, sem servidor facial nem catraca.

Responde às mesmas rotas que a Ponte usa:
  - api/auth/login
  - api/portaria/visitors (criar, status, passagens, trocar leitoras, revogar)
  - api/controllers (listar, status, criar, editar, excluir, testar) — tela de Catracas do Portal

Simulação:
  - o cadastro fica "synced" depois de SYNC_SECONDS;
  - quem está na leitora de ENTRADA "entra" ENTRY_SECONDS depois do cadastro;
  - depois de entrar, se a face estiver numa leitora de SAÍDA, "sai" EXIT_SECONDS depois;
  - nome contendo "semrosto" simula a recusa do aparelho (foto sem rosto).

Já vem com duas leitoras: Entrada (1111...) e Saída (2222...).

Uso:  python3 tools/fake_acessofacial.py  [porta, padrão 5005]
Na Ponte: AcessoFacial:BaseUrl=http://localhost:5005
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
ENTRY_SECONDS = 10
EXIT_SECONDS = 10
ENTRY = "11111111-1111-1111-1111-111111111111"
EXIT = "22222222-2222-2222-2222-222222222222"

controllers = {
    ENTRY: {"id": ENTRY, "name": "Catraca Térreo — Entrada", "ipAddress": "192.168.0.51", "port": 8000, "serialNumber": "0000000000000051"},
    EXIT: {"id": EXIT, "name": "Catraca Térreo — Saída", "ipAddress": "192.168.0.52", "port": 8000, "serialNumber": "0000000000000052"},
}
visitors = {}


def iso(t):
    return time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(t))


def entries_of(v):
    """Passagens simuladas, a partir do momento em que a face está em cada leitora."""
    out = []
    now = time.time()
    if v["revoked"]:
        return out
    if v.get("entered_at") is None and v["entry_since"] and now - v["entry_since"] >= ENTRY_SECONDS:
        v["entered_at"] = v["entry_since"] + ENTRY_SECONDS
    if v.get("entered_at"):
        out.append({"timestampUtc": iso(v["entered_at"]), "controllerId": ENTRY, "controllerName": controllers[ENTRY]["name"]})
        if v.get("exited_at") is None and v["exit_since"]:
            start = max(v["exit_since"], v["entered_at"])
            if now - start >= EXIT_SECONDS:
                v["exited_at"] = start + EXIT_SECONDS
    if v.get("exited_at"):
        out.append({"timestampUtc": iso(v["exited_at"]), "controllerId": EXIT, "controllerName": controllers[EXIT]["name"]})
    return list(reversed(out))


def set_controllers(v, ids):
    now = time.time()
    v["controllers"] = ids
    v["entry_since"] = (v["entry_since"] or now) if ENTRY in ids else None
    v["exit_since"] = (v["exit_since"] or now) if EXIT in ids else None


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

    def _body(self):
        if self.headers.get("Transfer-Encoding", "").lower() == "chunked":
            data = b""
            while True:
                size = int(self.rfile.readline().strip() or b"0", 16)
                if size == 0:
                    self.rfile.readline()
                    return data
                data += self.rfile.read(size)
                self.rfile.readline()
        return self.rfile.read(int(self.headers.get("Content-Length", 0)))

    def _json(self):
        return json.loads(self._body() or b"{}")

    def do_POST(self):
        if self.path == "/api/auth/login":
            self._json()
            return self._send(200, {"token": "fake-" + uuid.uuid4().hex, "role": "Operator"})
        if not self._authorized():
            return self._send(401)
        if self.path == "/api/portaria/visitors":
            raw = self._body()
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
            v = {"name": name, "created": time.time(), "revoked": False, "controllers": [], "entry_since": None, "exit_since": None}
            set_controllers(v, fields.get("ControllerIds", []))
            visitors[vid] = v
            print(f"[fake] cadastro: {name} leitoras={v['controllers']} validade={fields.get('ValidUntil')}", flush=True)
            return self._send(201, {"id": vid, "userCode": len(visitors)})
        if self.path == "/api/controllers":
            body = self._json()
            if len(body.get("serialNumber", "")) != 16:
                return self._send(400, "SerialNumber deve ter exatamente 16 dígitos.")
            cid = str(uuid.uuid4())
            controllers[cid] = {"id": cid, "name": body["name"], "ipAddress": body["ipAddress"], "port": body.get("port", 8000), "serialNumber": body["serialNumber"]}
            return self._send(201, {"id": cid})
        m = re.match(r"^/api/controllers/([0-9a-f-]+)/test-connection$", self.path)
        if m and m.group(1) in controllers:
            return self._send(200, {"reportedSerialNumber": controllers[m.group(1)]["serialNumber"], "matchesRegistered": True})
        return self._send(404)

    def do_PUT(self):
        if not self._authorized():
            return self._send(401)
        m = re.match(r"^/api/portaria/visitors/([0-9a-f-]+)/controllers$", self.path)
        if m:
            v = visitors.get(m.group(1))
            if not v:
                return self._send(404)
            ids = self._json().get("controllerIds") or []
            set_controllers(v, ids)
            print(f"[fake] leitoras de {v['name']}: {ids}", flush=True)
            return self._send(204)
        m = re.match(r"^/api/controllers/([0-9a-f-]+)$", self.path)
        if m and m.group(1) in controllers:
            body = self._json()
            controllers[m.group(1)].update({k: body[k] for k in ("name", "ipAddress", "port", "serialNumber") if k in body})
            return self._send(204)
        return self._send(404)

    def do_GET(self):
        if not self._authorized():
            return self._send(401)
        if self.path == "/api/controllers":
            return self._send(200, list(controllers.values()))
        if self.path == "/api/controllers/status":
            return self._send(200, {"controllers": [{"id": c["id"], "online": True, "lastSeenUtc": iso(time.time()), "lastReachError": None} for c in controllers.values()]})
        m = re.match(r"^/api/controllers/([0-9a-f-]+)$", self.path)
        if m and m.group(1) in controllers:
            return self._send(200, {**controllers[m.group(1)], "timeoutMs": 5000, "restartCount": 3, "supportsWaitRepeatMessage": False, "connectionMode": 0})
        m = re.match(r"^/api/portaria/visitors/([0-9a-f-]+)/(status|entries)$", self.path)
        if not m or m.group(1) not in visitors:
            return self._send(404)
        v = visitors[m.group(1)]
        if m.group(2) == "entries":
            return self._send(200, entries_of(v))
        if v["revoked"]:
            overall, err = "revoked", None
        elif "semrosto" in v["name"].lower().replace(" ", ""):
            overall, err = "failed", "Foto sem rosto detectável (código 3)."
        else:
            overall, err = ("synced", None) if time.time() - v["created"] >= SYNC_SECONDS else ("pending", None)
        return self._send(200, {"id": m.group(1), "overall": overall,
                                "controllers": [{"controllerId": c, "state": overall, "lastError": err} for c in v["controllers"]]})

    def do_DELETE(self):
        if not self._authorized():
            return self._send(401)
        m = re.match(r"^/api/portaria/visitors/([0-9a-f-]+)$", self.path)
        if m and m.group(1) in visitors:
            visitors[m.group(1)]["revoked"] = True
            print(f"[fake] revogado: {visitors[m.group(1)]['name']}", flush=True)
            return self._send(204)
        m = re.match(r"^/api/controllers/([0-9a-f-]+)$", self.path)
        if m and m.group(1) in controllers:
            del controllers[m.group(1)]
            return self._send(204)
        return self._send(404)

    def log_message(self, *args):
        pass


if __name__ == "__main__":
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 5005
    print(f"AcessoFacial falso em http://localhost:{port}", flush=True)
    ThreadingHTTPServer(("0.0.0.0", port), Handler).serve_forever()

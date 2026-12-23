#!/usr/bin/env python3
"""Black-box smoke client for a running thesqlodatamcp gateway (standard library only).

It drives the gateway exactly as an operator and an OAuth client would: backoffice sign-in, approval token, dynamic
client registration, authorization code with PKCE, token exchange, then data calls on the JSON API, OData and MCP.

    smoke_client.py full   --base URL --admin-token T --state state.json    # first run: creates clients and tokens
    smoke_client.py resume --base URL --state state.json                    # after restart/upgrade/restore

`full` stores a live client (access and refresh token) and a revoked one in the state file; `resume` proves the live
one still works (and can refresh), the revoked one is still refused, and the catalog is still served. Exit code 0 only
when every check passed; every check is printed as `ok:` or `FAIL:`. Secrets are never printed.
"""
import argparse
import base64
import hashlib
import http.client
import http.cookiejar
import json
import re
import secrets
import sys
import urllib.error
import urllib.parse
import urllib.request

REDIRECT = "http://127.0.0.1:8123/callback"
failures = []


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def opener():
    jar = http.cookiejar.CookieJar()
    return urllib.request.build_opener(urllib.request.HTTPCookieProcessor(jar), NoRedirect)


def call(op, method, url, data=None, headers=None, form=None, json_body=None):
    headers = dict(headers or {})
    if form is not None:
        data = urllib.parse.urlencode(form).encode()
        headers["Content-Type"] = "application/x-www-form-urlencoded"
    if json_body is not None:
        data = json.dumps(json_body).encode()
        headers["Content-Type"] = "application/json"
    request = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with op.open(request, timeout=60) as response:
            return response.status, dict(response.headers), response.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as error:
        return error.code, dict(error.headers), error.read().decode("utf-8", "replace")


def check(condition, label, detail=""):
    if condition:
        print(f"ok: {label}")
    else:
        failures.append(label)
        print(f"FAIL: {label} {detail}".rstrip())
    return condition


def hidden(html):
    return {m.group(1): m.group(2) for m in re.finditer(r'<input type="hidden" name="([^"]*)" value="([^"]*)">', html)}


def pkce():
    verifier = base64.urlsafe_b64encode(secrets.token_bytes(48)).rstrip(b"=").decode()
    challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).rstrip(b"=").decode()
    return verifier, challenge


def admin_session(base, admin_token):
    op = opener()
    status, _, html = call(op, "GET", base + "/admin/login")
    if not check(status == 200, "admin sign-in page is served", str(status)):
        return None
    form = hidden(html)
    form["bootstrap_token"] = admin_token
    status, headers, _ = call(op, "POST", base + "/admin/login", form=form)
    if not check(status in (302, 303) and headers.get("Location", "").startswith("/admin"), "admin sign-in succeeds", str(status)):
        return None
    return op


def create_approval_token(base, admin, name):
    status, _, html = call(admin, "GET", base + "/admin/tokens")
    form = hidden(html)
    form["name"] = name
    form["days"] = "1"
    status, _, html = call(admin, "POST", base + "/admin/tokens/create", form=form)
    match = re.search(r'id="secret">([^<]+)<', html)
    check(status == 200 and match is not None, "backoffice creates an approval token", str(status))
    return match.group(1) if match else None


def register_client(base, name):
    op = opener()
    status, _, body = call(op, "POST", base + "/connect/register", json_body={
        "client_name": name, "redirect_uris": [REDIRECT], "token_endpoint_auth_method": "none",
        "grant_types": ["authorization_code", "refresh_token"], "response_types": ["code"]})
    check(status == 201, "dynamic client registration", str(status))
    return json.loads(body)["client_id"] if status == 201 else None


def authorize(base, client_id, approval_secret, resource):
    op = opener()
    verifier, challenge = pkce()
    query = urllib.parse.urlencode({
        "client_id": client_id, "response_type": "code", "redirect_uri": REDIRECT, "state": "xyz",
        "scope": "reporting:read offline_access", "code_challenge": challenge, "code_challenge_method": "S256",
        "resource": resource})
    status, _, html = call(op, "GET", base + "/connect/authorize?" + query)
    if not check(status == 200, "consent page is served", str(status)):
        return None
    form = hidden(html)
    form["approval_token"] = approval_secret
    form["decision"] = "approve"
    status, headers, _ = call(op, "POST", base + "/connect/authorize", form=form)
    location = headers.get("Location", "")
    if not check(status in (302, 303) and location.startswith(REDIRECT), "authorization code is issued", f"{status} {location[:80]}"):
        return None
    code = urllib.parse.parse_qs(urllib.parse.urlparse(location).query).get("code", [None])[0]
    status, _, body = call(op, "POST", base + "/connect/token", form={
        "grant_type": "authorization_code", "client_id": client_id, "code": code, "redirect_uri": REDIRECT,
        "code_verifier": verifier, "resource": resource})
    if not check(status == 200, "token exchange", str(status)):
        return None
    return json.loads(body)


def bearer(token):
    return {"Authorization": "Bearer " + token}


def data_checks(base, access):
    op = opener()
    status, _, body = call(op, "GET", base + "/api/v1/catalog", headers=bearer(access))
    ok = check(status == 200, "JSON API serves the catalog with the token", str(status))
    entities = [e["name"] for e in json.loads(body).get("entities", [])] if ok else []
    check("sales.Orders" in entities and "sales.AuditLog" not in entities and not any(e.startswith("hr.") for e in entities),
          "catalog exposes sales.* and hides the excluded and unlisted objects", str(entities))
    query = {"version": "1.0", "from": {"entity": "sales.Orders", "alias": "o"},
             "select": [{"expression": {"aggregate": "count"}, "alias": "n"}], "page": {"limit": 1, "offset": 0}}
    status, _, body = call(op, "POST", base + "/api/v1/query", headers=bearer(access), json_body=query)
    rows = json.loads(body).get("rows") if status == 200 else None
    check(rows == [[60]], "JSON API answers a query with the database's own number", f"{status} {rows}")
    http_query = call(op, "POST", base + "/api/v1/query", headers=bearer(access), json_body=query)
    check(http_query[0] == 200, "JSON API POST works")
    status, _, body = call(op, "GET", base + "/odata/$metadata", headers=bearer(access))
    check(status == 200 and "OrderSummary" in body and "AuditLog" not in body, "OData metadata is served and consistent", str(status))
    status, _, body = call(op, "POST", base + "/mcp", headers={**bearer(access), "Accept": "application/json, text/event-stream"},
                           json_body={"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {
                               "protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "smoke", "version": "1"}}})
    check(status == 200 and "serverInfo" in body, "MCP initialize works with the token", str(status))


def raw_post(base, path, access, chunks, content_length=None):
    """POST with a hand-built body through http.client: chunked (no Content-Length) unless content_length is given."""
    parsed = urllib.parse.urlparse(base)
    connection = http.client.HTTPConnection(parsed.hostname, parsed.port, timeout=60)
    headers = {"Authorization": "Bearer " + access, "Content-Type": "application/json", "Accept": "application/json, text/event-stream"}
    try:
        if content_length is None:
            connection.request("POST", path, body=iter(chunks), headers=headers, encode_chunked=True)
        else:
            headers["Content-Length"] = str(content_length)
            connection.putrequest("POST", path)
            for name, value in headers.items():
                connection.putheader(name, value)
            connection.endheaders()
            try:
                for chunk in chunks:
                    connection.send(chunk)
            except (BrokenPipeError, ConnectionResetError):
                pass  # the server may refuse before it has read everything
        response = connection.getresponse()
        return response.status, response.read().decode("utf-8", "replace")
    except (BrokenPipeError, ConnectionResetError):
        return 0, "connection closed by the server"
    finally:
        connection.close()


def oversize_checks(base, access):
    """Q4c-06: bodies over the cap are refused with 413 on the real Kestrel, with or without a declared length."""
    big = 3 * 1024 * 1024
    filler = b'{"version":"1.0","pad":"' + b"x" * 65536
    chunks = [filler] + [b"x" * 65536 for _ in range(big // 65536)] + [b'"}']
    for label, path, expected in (
        ("JSON API", "/api/v1/query", (413,)),
        ("MCP", "/mcp", (413,)),
        ("client registration", "/connect/register", (413,)),
    ):
        status, body = raw_post(base, path, access, iter(chunks))
        check(status in expected, f"an undeclared-length (chunked) oversize {label} body is refused with 413", f"{status} {body[:100]}")
        status, body = raw_post(base, path, access, [b'{"pad":"' + b"x" * big + b'"}'])
        check(status in expected, f"a single {big // (1024 * 1024)} MiB chunk to the {label} is refused with 413", f"{status} {body[:100]}")
        status, body = raw_post(base, path, access, [b"{}"], content_length=big)
        check(status in expected, f"a declared oversize {label} body is refused with 413", f"{status} {body[:100]}")


def unauthenticated_checks(base):
    op = opener()
    status, headers, _ = call(op, "GET", base + "/health/live")
    check(status == 200, "liveness answers", str(status))
    status, _, body = call(op, "GET", base + "/health/ready")
    ready = status == 200 and json.loads(body).get("status") == "ready"
    check(ready, "readiness is ready", f"{status} {body[:120]}")
    for path in ("/api/v1/catalog", "/odata/$metadata"):
        status, headers, _ = call(op, "GET", base + path)
        check(status == 401 and "Bearer" in headers.get("WWW-Authenticate", ""), f"{path} refuses anonymous callers", str(status))
    status, _, body = call(op, "GET", base + "/.well-known/oauth-authorization-server")
    check(status == 200 and "authorization_endpoint" in body, "OAuth discovery is served", str(status))
    status, _, _ = call(op, "GET", base + "/.well-known/oauth-protected-resource/mcp")
    check(status == 200, "protected-resource metadata for MCP is served", str(status))
    return ready


def revoke(base, client_id, token):
    status, _, _ = call(opener(), "POST", base + "/connect/revocation", form={"client_id": client_id, "token": token, "token_type_hint": "access_token"})
    check(status == 200, "token revocation is accepted", str(status))


def full(args):
    base = args.base.rstrip("/")
    unauthenticated_checks(base)
    admin = admin_session(base, args.admin_token)
    if admin is None:
        return
    resource = base + "/api/v1"
    live_id, revoked_id = register_client(base, "smoke live"), register_client(base, "smoke revoked")
    secret = create_approval_token(base, admin, "smoke")
    if not (live_id and revoked_id and secret):
        return
    live = authorize(base, live_id, secret, resource)
    revoked = authorize(base, revoked_id, secret, resource)
    if not (live and revoked):
        return
    data_checks(base, live["access_token"])
    oversize_checks(base, live["access_token"])
    revoke(base, revoked_id, revoked["access_token"])
    status, _, _ = call(opener(), "GET", base + "/api/v1/catalog", headers=bearer(revoked["access_token"]))
    check(status == 401, "a revoked token is refused at once", str(status))
    with open(args.state, "w", encoding="utf-8") as handle:
        json.dump({"live": {"client_id": live_id, "access": live["access_token"], "refresh": live["refresh_token"]},
                   "revoked": {"client_id": revoked_id, "access": revoked["access_token"]}}, handle)
    print("state saved")


def resume(args):
    base = args.base.rstrip("/")
    with open(args.state, encoding="utf-8") as handle:
        state = json.load(handle)
    unauthenticated_checks(base)
    status, _, _ = call(opener(), "GET", base + "/api/v1/catalog", headers=bearer(state["live"]["access"]))
    check(status == 200, "the access token issued before the restart still works", str(status))
    status, _, _ = call(opener(), "GET", base + "/api/v1/catalog", headers=bearer(state["revoked"]["access"]))
    check(status == 401, "the token revoked before the restart is still refused", str(status))
    status, _, body = call(opener(), "POST", base + "/connect/token", form={
        "grant_type": "refresh_token", "client_id": state["live"]["client_id"], "refresh_token": state["live"]["refresh"]})
    refreshed = json.loads(body) if status == 200 else {}
    check(status == 200 and "access_token" in refreshed, "the refresh token issued before the restart still works", str(status))
    if "access_token" in refreshed:
        state["live"].update(access=refreshed["access_token"], refresh=refreshed.get("refresh_token", state["live"]["refresh"]))
        data_checks(base, refreshed["access_token"])
        with open(args.state, "w", encoding="utf-8") as handle:
            json.dump(state, handle)


def main():
    parser = argparse.ArgumentParser()
    sub = parser.add_subparsers(dest="mode", required=True)
    for name in ("full", "resume"):
        item = sub.add_parser(name)
        item.add_argument("--base", required=True)
        item.add_argument("--state", required=True)
        if name == "full":
            item.add_argument("--admin-token", required=True)
    args = parser.parse_args()
    {"full": full, "resume": resume}[args.mode](args)
    if failures:
        print(f"{len(failures)} check(s) failed: " + "; ".join(failures))
        return 1
    print("all checks passed")
    return 0


sys.exit(main())

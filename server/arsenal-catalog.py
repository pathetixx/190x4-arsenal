#!/usr/bin/env python3
"""190x4 Arsenal catalog builder.

Builds catalog.json for the 190x4 Arsenal installer and mirrors every installer to
direct.190x4.pw/arsenal/, so a fresh Windows gets everything without GitHub or a VPN.
Runs from a systemd timer; a run downloads only what changed. When the catalog changes,
a copy goes to the "catalog" release of the Arsenal repo as the app's fallback source.
"""
import fcntl
import hashlib
import json
import re
import shutil
import subprocess
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

CONF = Path("/usr/local/share/190x4-arsenal/apps.json")
WEB = Path("/var/www/html")
ROOT = WEB / "arsenal"
STATE = Path("/var/lib/190x4-arsenal")
BASE = "https://direct.190x4.pw"
SELF_REPO = "pathetixx/190x4-arsenal"
SELF_ASSET = re.compile(r"^190x4-Arsenal\.exe$")
CHANNEL_TAG = "catalog"
THIRD_PARTY_RECHECK = 6 * 3600
KEEP_VERSIONS = 2
VERSION_RE = re.compile(r"\d+(?:\.\d+){1,3}")
NAME_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]*$")
UA = "190x4-arsenal-catalog"
PASS_THROUGH = ("id", "name", "group", "description", "mode", "args", "publisher", "requires", "detect", "wait")

errors = []


def log(msg):
    print(msg, flush=True)


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def gh_latest(repo):
    r = subprocess.run(["gh", "api", f"repos/{repo}/releases/latest"], capture_output=True, text=True, timeout=90)
    if r.returncode != 0:
        raise RuntimeError(f"gh api {repo}: {(r.stderr or r.stdout).strip()[:200]}")
    return json.loads(r.stdout)


def curl(url, dest):
    """Downloads url to dest following redirects and returns the final URL."""
    r = subprocess.run(["curl", "-fsSL", "--retry", "2", "--connect-timeout", "20", "--max-time", "1800",
                        "-A", UA, "-o", str(dest), "-w", "%{url_effective}", url],
                       capture_output=True, text=True)
    if r.returncode != 0:
        raise RuntimeError(f"curl {url}: {r.stderr.strip()[:200]}")
    return r.stdout.strip()


def probe(url):
    """Identity of what url serves now (final URL and validators) without the body."""
    r = subprocess.run(["curl", "-fsSIL", "--connect-timeout", "20", "--max-time", "60", "-A", UA,
                        "-w", "\n%{url_effective}", url], capture_output=True, text=True)
    if r.returncode != 0:
        raise RuntimeError(f"curl -I {url}: {r.stderr.strip()[:200]}")
    text = r.stdout.replace("\r\n", "\n").rstrip("\n")
    head, _, final = text.rpartition("\n")
    last = head.strip("\n").split("\n\n")[-1].lower().split("\n")
    keep = sorted(line.strip() for line in last if line.startswith(("etag:", "content-length:", "last-modified:")))
    return final.strip() + "|" + "|".join(keep)


def web_url(path):
    return f"{BASE}/{path.relative_to(WEB).as_posix()}"


def publish(app_id, version, name, tmp):
    """Moves a verified download into files/<id>/<version>/ and drops older versions."""
    target = ROOT / "files" / app_id / version / name
    target.parent.mkdir(parents=True, exist_ok=True)
    tmp.chmod(0o644)
    tmp.replace(target)
    dirs = sorted((d for d in target.parent.parent.iterdir() if d.is_dir()), key=lambda d: d.stat().st_mtime, reverse=True)
    for old in dirs[KEEP_VERSIONS:]:
        if old != target.parent:
            shutil.rmtree(old, ignore_errors=True)
    return target


def from_github(app, src, prev):
    rel = gh_latest(src["repo"])
    m = VERSION_RE.search(rel["tag_name"])
    if not m:
        raise RuntimeError(f"no version in tag {rel['tag_name']}")
    version = m.group(0)
    asset = next((a for a in rel["assets"] if re.search(src["asset"], a["name"])), None)
    if asset is None:
        raise RuntimeError(f"no asset like {src['asset']} in {rel['tag_name']}")
    name = asset["name"]
    if not NAME_RE.match(name):
        raise RuntimeError(f"bad asset name {name!r}")
    target = ROOT / "files" / app["id"] / version / name
    if target.is_file() and prev and prev.get("version") == version and prev.get("sha256"):
        sha = prev["sha256"]
    elif target.is_file():
        sha = sha256(target)
    else:
        log(f"{app['id']}: downloading {version}")
        tmp = STATE / "tmp" / name
        curl(asset["browser_download_url"], tmp)
        if tmp.stat().st_size != asset["size"]:
            raise RuntimeError(f"size mismatch for {name}")
        sha = sha256(tmp)
        digest = (asset.get("digest") or "").removeprefix("sha256:")
        if digest and digest != sha:
            raise RuntimeError(f"sha256 mismatch for {name}")
        target = publish(app["id"], version, name, tmp)
    return {"version": version, "size": target.stat().st_size, "sha256": sha,
            "urls": [web_url(target), asset["browser_download_url"]]}


def from_mirror(app, src):
    """Installers already mirrored on this server by their own timers (Desktop, Bloodmoon)."""
    m = json.loads(Path(src["manifest"]).read_text())
    version, url, sha = m["version"], m["url"], m["sha256"].lower()
    if not VERSION_RE.fullmatch(version) or not url.startswith(f"{BASE}/updates/"):
        raise RuntimeError(f"unexpected manifest {src['manifest']}")
    local = (WEB / url[len(BASE) + 1:]).resolve()
    if not local.is_file() or WEB not in local.parents:
        raise RuntimeError(f"mirrored file missing for {url}")
    urls = [url]
    if src.get("fallback"):
        urls.append(src["fallback"].format(version=version))
    return {"version": version, "size": local.stat().st_size, "sha256": sha, "urls": urls}


def from_url(app, src, prev, state):
    """Third-party installers (Steam, Discord): mirrored here, checked by publisher signature in the app."""
    st = state.setdefault(app["id"], {})
    name = src["file"]
    current = ROOT / "files" / app["id"] / st.get("dir", "-") / name
    fresh = time.time() - st.get("checked", 0) < THIRD_PARTY_RECHECK
    if current.is_file() and prev and fresh:
        return {k: prev[k] for k in ("version", "size", "sha256", "urls")}
    ident = probe(src["url"])
    if not (current.is_file() and ident == st.get("ident")):
        log(f"{app['id']}: downloading {src['url']}")
        tmp = STATE / "tmp" / name
        final = curl(src["url"], tmp)
        m = VERSION_RE.search(final)
        version = m.group(0) if m else ""
        folder = version or datetime.now(timezone.utc).strftime("%Y.%m.%d")
        sha = sha256(tmp)
        current = publish(app["id"], folder, name, tmp)
        st.update(ident=ident, dir=folder, version=version, sha256=sha)
    st["checked"] = time.time()
    return {"version": st.get("version", ""), "size": current.stat().st_size, "sha256": st.get("sha256") or sha256(current),
            "urls": [web_url(current), src["url"]]}


def build(app, prev, state):
    src = app["source"]
    kind = src["type"]
    if kind == "github":
        data = from_github(app, src, prev)
    elif kind == "mirror":
        data = from_mirror(app, src)
    elif kind == "url":
        data = from_url(app, src, prev, state)
    else:
        raise RuntimeError(f"unknown source type {kind}")
    entry = {k: app[k] for k in PASS_THROUGH if k in app}
    entry.update(data)
    icon = ROOT / "icons" / app.get("icon", "-")
    if icon.is_file():
        entry["icon"] = f"{web_url(icon)}?v={sha256(icon)[:8]}"
    return entry


def self_entry(prev):
    """Mirrors the Arsenal exe itself to a stable link: direct.190x4.pw/arsenal/190x4-Arsenal.exe."""
    try:
        rel = gh_latest(SELF_REPO)
    except RuntimeError as e:
        if "Not Found" in str(e):
            return prev
        raise
    asset = next((a for a in rel["assets"] if SELF_ASSET.match(a["name"])), None)
    m = VERSION_RE.search(rel["tag_name"])
    if asset is None or m is None:
        return prev
    version = m.group(0)
    target = ROOT / "files" / "arsenal" / version / asset["name"]
    if not target.is_file():
        log(f"arsenal: downloading {version}")
        tmp = STATE / "tmp" / asset["name"]
        curl(asset["browser_download_url"], tmp)
        digest = (asset.get("digest") or "").removeprefix("sha256:")
        if tmp.stat().st_size != asset["size"] or (digest and digest != sha256(tmp)):
            raise RuntimeError("arsenal download does not match the release")
        target = publish("arsenal", version, asset["name"], tmp)
    link = ROOT / asset["name"]
    tmp_link = ROOT / f".{asset['name']}.new"
    tmp_link.unlink(missing_ok=True)
    tmp_link.symlink_to(target.relative_to(ROOT))
    tmp_link.replace(link)
    return {"version": version, "url": web_url(link), "sha256": sha256(target)}


def upload_channel(path):
    view = subprocess.run(["gh", "release", "view", CHANNEL_TAG, "-R", SELF_REPO], capture_output=True, text=True, timeout=90)
    if view.returncode != 0:
        subprocess.run(["gh", "release", "create", CHANNEL_TAG, "-R", SELF_REPO, "--prerelease", "--latest=false",
                        "--title", "190x4 Arsenal: каталог", "--notes", "Служебный канал: копия catalog.json для 190x4 Arsenal."],
                       check=True, capture_output=True, text=True, timeout=120)
    subprocess.run(["gh", "release", "upload", CHANNEL_TAG, str(path), "--clobber", "-R", SELF_REPO],
                   check=True, capture_output=True, text=True, timeout=300)


def load_json(path, default):
    try:
        return json.loads(path.read_text())
    except (OSError, ValueError):
        return default


def main():
    STATE.mkdir(parents=True, exist_ok=True)
    (STATE / "tmp").mkdir(exist_ok=True)
    ROOT.mkdir(parents=True, exist_ok=True)
    lock = open(STATE / "lock", "w")
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        return 0
    for leftover in (STATE / "tmp").iterdir():
        leftover.unlink(missing_ok=True)

    conf = json.loads(CONF.read_text())
    prev = load_json(ROOT / "catalog.json", {})
    prev_apps = {a["id"]: a for a in prev.get("apps", [])}
    state = load_json(STATE / "state.json", {})

    apps = []
    for app in conf["apps"]:
        try:
            entry = build(app, prev_apps.get(app["id"]), state)
        except Exception as e:  # one broken source must not take the catalog down
            errors.append(f"{app['id']}: {e}")
            log(f"{app['id']}: {e}")
            entry = prev_apps.get(app["id"])
        if entry:
            apps.append(entry)

    catalog = {"apps": apps}
    try:
        own = self_entry(prev.get("arsenal"))
    except Exception as e:
        errors.append(f"arsenal: {e}")
        log(f"arsenal: {e}")
        own = prev.get("arsenal")
    if own:
        catalog["arsenal"] = own

    old = dict(prev)
    old.pop("generated", None)
    if catalog != old:
        catalog["generated"] = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        tmp = STATE / "tmp" / "catalog.json"
        tmp.write_text(json.dumps(catalog, ensure_ascii=False, indent=1) + "\n")
        tmp.chmod(0o644)
        tmp.replace(ROOT / "catalog.json")
        log("catalog updated")

    current = sha256(ROOT / "catalog.json")
    if state.get("channel") != current:
        try:
            upload_channel(ROOT / "catalog.json")
            state["channel"] = current
            log("catalog copied to GitHub")
        except Exception as e:
            errors.append(f"channel: {e}")
            log(f"channel: {getattr(e, 'stderr', '') or e}")

    tmp_state = STATE / "state.json.new"
    tmp_state.write_text(json.dumps(state, indent=1))
    tmp_state.replace(STATE / "state.json")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())

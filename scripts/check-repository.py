#!/usr/bin/env python3
"""Repository boundary check for the public copy.

Fails if a tracked file is not on the allowlist in repository-policy.json, or if any tracked
text file holds a GUID, e-mail domain or Windows user path that is not known to be synthetic.
Run: python3 scripts/check-repository.py
"""
import json, re, subprocess, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
policy = json.loads((ROOT / "repository-policy.json").read_text(encoding="utf-8"))
allowed_files = set(policy["files"])
allowed_prefixes = tuple(policy["directories"])
allowed_guids = {g.lower() for g in policy["allowedGuids"]}
allowed_domains = {d.lower() for d in policy["allowedEmailDomains"]}

GUID = re.compile(r"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")
EMAIL = re.compile(r"[A-Za-z0-9._%+-]+@([A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+)")
USER_PATH = re.compile(r"[A-Za-z]:\\Users\\(?!Public\\)[A-Za-z0-9._-]+", re.IGNORECASE)

tracked = subprocess.run(["git", "ls-files", "-z"], cwd=ROOT, capture_output=True, check=True).stdout.decode().split("\0")
problems = []
for name in filter(None, tracked):
    if name not in allowed_files and not name.startswith(allowed_prefixes):
        problems.append(f"{name}: not on the allowlist in repository-policy.json")
        continue
    data = (ROOT / name).read_bytes()
    if b"\0" in data:
        continue  # binary (the app icon)
    text = data.decode("utf-8", errors="replace")
    if not name.endswith("packages.lock.json"):
        for g in set(GUID.findall(text)):
            if g.lower() not in allowed_guids:
                problems.append(f"{name}: GUID {g} is not on the synthetic list")
    for d in set(EMAIL.findall(text)):
        if d.lower() not in allowed_domains:
            problems.append(f"{name}: e-mail domain {d} is not on the synthetic list")
    for p in set(USER_PATH.findall(text)):
        problems.append(f"{name}: Windows user path {p}")

if problems:
    print("\n".join(problems))
    sys.exit(1)
print(f"OK: {len([t for t in tracked if t])} tracked files checked")

#!/usr/bin/env python3
"""Refresh the official static release feed after a successful release publication."""
import argparse
import base64
import json
import os
import re
import subprocess
import sys
import time

REPOSITORIES = {
    "mishakov1c/app_shelf": "AppShelf.exe",
    "mishakov1c/app_shelf_clipboard": "ClipboardPlugin-",
    "mishakov1c/app_shelf_network": "NetworkPlugin-",
}

def gh(*args, payload=None):
    result = subprocess.run(["gh", "api", *args], input=payload, text=True,
                            encoding="utf-8", stdout=subprocess.PIPE, check=True)
    return json.loads(result.stdout)

def build_feed(repository, pages, expected):
    releases = []
    seen = set()
    expected_found = False
    for page in pages:
        for release in page:
            if release["draft"]:
                continue
            tag = release["tag_name"]
            if tag in seen:
                raise ValueError("duplicate published release: " + tag)
            seen.add(tag)
            assets = [{key: a.get(key) for key in ("name","size","digest","browser_download_url")}
                      for a in release["assets"]]
            if tag == expected:
                name = REPOSITORIES[repository]
                if name != "AppShelf.exe":
                    name += tag.removeprefix("v") + ".asplugin"
                selected = [a for a in assets if a["name"] == name]
                if len(selected) != 1:
                    raise ValueError("expected release asset missing or duplicated")
                a = selected[0]
                if not (isinstance(a["size"], int) and a["size"] > 0
                        and re.fullmatch(r"sha256:[0-9a-fA-F]{64}", a["digest"] or "")
                        and a["browser_download_url"] == f"https://github.com/{repository}/releases/download/{tag}/{name}"):
                    raise ValueError("expected release asset has invalid digest, size or URL")
                expected_found = True
            releases.append({"tag_name": tag, "body": release.get("body") or "",
                             "draft": False, "prerelease": release["prerelease"], "assets": assets})
    if not expected_found:
        raise ValueError("expected published release not found")
    if len(releases) > 1000:
        raise ValueError("public release manifest exceeds client limit")
    return {"schema": 1, "repository": repository, "releases": releases}

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--expected-tag", required=True)
    args = parser.parse_args()
    repository = os.environ["GITHUB_REPOSITORY"]
    if repository not in REPOSITORIES:
        raise ValueError("unknown official repository")
    endpoint = f"repos/{repository}/contents/releases.json"
    for attempt in range(3):
        # Read the branch SHA before enumerating releases so concurrent publishers
        # cannot overwrite newer metadata with a stale snapshot.
        old = gh(endpoint + "?ref=update-feed")
        pages = gh("--paginate", "--slurp", f"repos/{repository}/releases?per_page=100")
        # A freshly published release can be absent from the list endpoint.
        # Verify its exact tag independently, preserving asset validation.
        if not any(not release["draft"] and release["tag_name"] == args.expected_tag
                   for page in pages for release in page):
            from urllib.parse import quote
            exact = gh(f"repos/{repository}/releases/tags/{quote(args.expected_tag, safe='')}")
            if exact["draft"] or exact["tag_name"] != args.expected_tag:
                raise ValueError("expected tag is not a published release")
            pages = [[exact]] + [[release for release in page
                                 if release["tag_name"] != args.expected_tag] for page in pages]
        feed = build_feed(repository, pages, args.expected_tag)
        raw = (json.dumps(feed, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
        if len(raw) > 8 * 1024 * 1024:
            raise ValueError("manifest exceeds client download limit")
        if base64.b64decode(old["content"]) == raw:
            print("Public update feed already current")
            return
        payload = json.dumps({"message": "Refresh public release metadata",
                              "content": base64.b64encode(raw).decode("ascii"),
                              "sha": old["sha"], "branch": "update-feed"})
        try:
            gh("--method", "PUT", endpoint, "--input", "-", payload=payload)
        except subprocess.CalledProcessError:
            if attempt == 2:
                raise
            time.sleep(2)
            continue
        verified = gh(endpoint + "?ref=update-feed")
        if base64.b64decode(verified["content"]) != raw:
            raise ValueError("published public manifest verification failed")
        print(f"Public update feed verified: {repository}, {len(feed['releases'])} releases")
        return

if __name__ == "__main__":
    main()

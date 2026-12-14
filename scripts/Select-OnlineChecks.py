#!/usr/bin/env python3
"""Decide which hosted jobs are necessary. No untrusted paths become outputs."""
import json
import os
from pathlib import Path
import re
import runpy
import subprocess

rules = runpy.run_path(str(Path(__file__).with_name("Select-MigrationChecks.py")))
BASELINE = "modern/Main/Modules/Base/ModBase.cs"
PIN = "c774ae4c85fd94e0eaa171db21e78a65870df19b"


def decide(event, ref, paths, tagged):
    review = event in {"pull_request", "merge_group"}
    dispatch = event == "workflow_dispatch"
    release = ref == "refs/heads/main" and (dispatch or (event == "push" and not tagged))
    docs = rules["documentation_only"](paths)
    cnb = rules["CNB_CHECK_PATHS"]
    # An empty or unresolvable diff must never suppress a review build.
    tooling_only = bool(paths) and all(p in cnb or rules["is_documentation_path"](p) for p in paths)
    return {
        "docs": docs,
        "wpf": (review and not tooling_only) or (dispatch and not release),
        "cnb": release or dispatch or (review and (not paths or any(p in cnb for p in paths))),
        "release": release,
    }


def git(*args):
    return subprocess.check_output(["git", *args], text=True, encoding="utf-8")


def main():
    event, ref = os.environ["GITHUB_EVENT_NAME"], os.environ["GITHUB_REF"]
    if event not in {"pull_request", "merge_group", "workflow_dispatch", "push"}:
        raise SystemExit("Unsupported CI event")
    if git("rev-parse", "HEAD:MeloongCore").strip() != PIN:
        raise SystemExit("Unreviewed MeloongCore revision")
    paths = []
    if event in {"pull_request", "merge_group"}:
        payload = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
        base = (payload.get("pull_request", {}).get("base", {}).get("sha") if event == "pull_request"
                else payload.get("merge_group", {}).get("base_sha"))
        if base and re.fullmatch("[0-9a-f]{40}", base):
            try:
                paths = git("diff", "--name-only", "--no-renames", "-z", base, "HEAD").split("\0")[:-1]
            except (subprocess.CalledProcessError, UnicodeError):
                print("Diff unavailable; requiring build and mirror checks.")
    tagged = False
    if event == "push" and ref == "refs/heads/main":
        if git("rev-parse", "--is-shallow-repository").strip() != "false":
            raise SystemExit("Release selection needs a complete tag checkout")
        source = Path(BASELINE).read_text(encoding="utf-8")
        versions = re.findall(r'const string ReleaseBaselineVersion = "(\d+\.\d+\.\d+(?:-pre-\d+)?)";', source)
        if len(versions) != 1:
            raise SystemExit("Invalid release baseline")
        tag = "refs/tags/v" + versions[0]
        tagged = tag in git("for-each-ref", "--format=%(refname)", tag).splitlines()
    plan = decide(event, ref, paths, tagged)
    print(json.dumps(plan))
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        for key, value in plan.items():
            print(f"{key}={json.dumps(value)}", file=output)


if __name__ == "__main__":
    main()

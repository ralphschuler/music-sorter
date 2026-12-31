"""Test the actual workflow route command against an offline GitHub stub."""
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

WORKFLOW = Path(__file__).resolve().parents[1] / "workflows" / "release.yml"
COMMIT, NEXT, BEFORE = "c" * 40, "a" * 40, "b" * 40
REPO = "ralphschuler/music-sorter"


def route_script():
    lines = WORKFLOW.read_text(encoding="utf-8").splitlines()
    start = lines.index("      - name: Resolve release target")
    start = lines.index("        run: |", start) + 1
    end = next(i for i in range(start, len(lines)) if lines[i] and not lines[i].startswith("          "))
    return "\n".join(line[10:] for line in lines[start:end])


def pull(repo=REPO, branch="next"):
    return {"merged_at": "2026-01-01", "merge_commit_sha": COMMIT, "base": {"ref": "main"},
            "head": {"ref": branch, "repo": {"full_name": repo}, "sha": NEXT}}


class ReleaseRouteTest(unittest.TestCase):
    def run_route(self, branch="main", prs=(), parents=(BEFORE, NEXT), prerelease=True, extra=False):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            data = {"prs": [prs], "parents": {"parents": [{"sha": p} for p in parents]},
                    "tags": [{"ref": "refs/tags/v0.4.10-next.aaaaaaaaaaaa", "object": {"sha": NEXT}}] if prerelease else [],
                    "release": {"isDraft": False, "isPrerelease": True, "assets": [
                        {"name": name} for name in ("SHA256SUMS.txt", "music-sorter-linux-arm64.tar.gz",
                                                     "music-sorter-linux-x64.tar.gz", "music-sorter-macos-arm64.zip",
                                                     "music-sorter-windows-x64.zip")]}}
            if extra:
                data["release"]["assets"].append({"name": "unexpected.zip"})
            (directory / "fixtures.json").write_text(json.dumps(data))
            gh = directory / "gh"
            gh.write_text("""#!/usr/bin/env python3
import json, os, sys
from pathlib import Path
d = json.loads(Path(os.environ["ROUTE_FIXTURES"]).read_text())
route = " ".join(sys.argv[1:])
key = next((key for part,key in [("/pulls?", "prs"), ("/git/commits/", "parents"),
           ("/git/matching-refs/tags/", "tags"), ("release view", "release")] if part in route), None)
if key is None:
    raise SystemExit("Unexpected GitHub request: " + route)
print(json.dumps(d[key]))
""")
            sleep = directory / "sleep"
            sleep.write_text("#!/bin/sh\nexit 0\n")
            for path in (gh, sleep):
                path.chmod(0o755)
            output = directory / "result"
            env = dict(os.environ, PATH=str(directory) + os.pathsep + os.environ["PATH"],
                       ROUTE_FIXTURES=str(directory / "fixtures.json"), GH_REPO=REPO,
                       BRANCH=branch, COMMIT_SHA=COMMIT, BEFORE_SHA=BEFORE,
                       RUN_NUMBER="11", GITHUB_OUTPUT=str(output))
            result = subprocess.run(["bash", "-c", route_script()], env=env, text=True,
                                    capture_output=True, check=False)
            return result, output.read_text() if output.exists() else ""

    def test_next(self):
        r, out = self.run_route(branch="next")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("version=v0.4.11-next.cccccccccccc", out)
        self.assertIn("channel=next", out)

    def test_valid_next_promotion(self):
        r, out = self.run_route(prs=[pull()])
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertEqual(out, "release=true\nversion=v0.4.11\nchannel=stable\n")

    def test_direct_and_unrelated_and_fork(self):
        for prs in ([], [pull(branch="feature")], [pull(repo="someone/fork")]):
            r, out = self.run_route(prs=prs)
            self.assertEqual(r.returncode, 0, r.stderr)
            self.assertEqual(out, "")

    def test_squash_cannot_publish(self):
        r, out = self.run_route(prs=[pull()], parents=(BEFORE,))
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("Create a merge commit", r.stdout)
        self.assertEqual(out, "")

    def test_extra_asset_blocks_promotion(self):
        r, out = self.run_route(prs=[pull()], extra=True)
        self.assertNotEqual(r.returncode, 0)
        self.assertEqual(out, "")

    def test_exact_pre_release_required(self):
        r, out = self.run_route(prs=[pull()], prerelease=False)
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("does not have a completed pre-release", r.stdout)
        self.assertEqual(out, "")


if __name__ == "__main__":
    unittest.main()

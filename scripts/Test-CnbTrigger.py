import importlib.util
import copy
import hashlib
import io
import json
import os
from pathlib import Path
import unittest
from unittest import mock

spec = importlib.util.spec_from_file_location("trigger", Path(__file__).with_name("Trigger-CnbSync.py"))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class TriggerTests(unittest.TestCase):
    def release(self, version="1.3.4", prerelease=False):
        names = ["PCL-Living-Fork-" + version + ".exe", "PCL-Living-Fork-" + version + "-win-x64.zip", "SHA256SUMS.txt"]
        tag = "v" + version
        assets = [
            {"name": name, "size": 100, "digest": "sha256:" + "a" * 64,
             "browser_download_url": "https://github.com/" + module.SOURCE + "/releases/download/" + tag + "/" + name}
            for name in names
        ]
        return {"tag_name": tag, "name": "release", "body": "notes", "draft": False, "prerelease": prerelease, "assets": assets}

    def test_already_synchronized_does_not_start_cnb(self):
        value = self.release()
        receipt = module.receipt_for(value)
        def read(url, missing=False):
            return receipt if missing else value
        def request(*args):
            self.fail("Identical completed release started another CNB task")
        self.assertIsNone(module.trigger_if_changed("synthetic", "v1.3.4", read=read, request=request))

    def test_real_content_changes_trigger_once(self):
        original = self.release()
        receipt = module.receipt_for(original)
        for change in ("body", "name", "digest"):
            value = copy.deepcopy(original)
            if change == "digest":
                value["assets"][0]["digest"] = "sha256:" + "b" * 64
            else:
                value[change] += " changed"
            calls = []
            def read(url, missing=False):
                return receipt if missing else value
            def request(*args):
                calls.append(args)
                return {"success": True, "sn": "cnb-synthetic-change"}
            module.trigger_if_changed("synthetic", "v1.3.4", read=read, request=request)
            self.assertEqual(len(calls), 1)
            env = calls[0][2]["env"]
            self.assertEqual(env["GITHUB_RELEASE_TAG"], "v1.3.4")
            self.assertEqual(json.loads(env["GITHUB_RELEASE_SNAPSHOT"]), value)

    def test_timestamp_and_asset_order_are_not_changes(self):
        value = self.release()
        receipt = module.receipt_for(value)
        value["updated_at"] = "2099-01-01T00:00:00Z"
        value["assets"].reverse()
        self.assertTrue(module.receipt_matches(receipt, value))

    def test_stable_receipts_remain_compatible_and_channels_are_distinct(self):
        value = self.release()
        old = {key: value[key] for key in ("tag_name", "name", "body")}
        old["assets"] = [{key: asset[key] for key in ("name", "size", "digest")}
                         for asset in sorted(value["assets"], key=lambda item: item["name"])]
        fingerprint = hashlib.sha256(json.dumps(old, sort_keys=True, ensure_ascii=False, separators=(",", ":")).encode()).hexdigest()
        receipt = module.receipt_for(value)
        self.assertEqual(receipt["source_fingerprint"], fingerprint)
        value["prerelease"] = True
        self.assertFalse(module.receipt_matches(receipt, value))

    def test_prerelease_events_trigger_once_then_skip_completed_receipts(self):
        value = self.release("1.3.5-pre-1", True)
        calls = []
        def request(url, token, data=None):
            calls.append(data)
            return {"success": True, "sn": "cnb-synthetic-pre"}
        read = lambda url, missing=False: None if missing else value
        module.trigger_if_changed("synthetic", value["tag_name"], read=read, request=request)
        self.assertEqual(len(calls), 1)
        self.assertEqual(calls[0]["env"]["GITHUB_RELEASE_TAG"], "v1.3.5-pre-1")
        self.assertEqual(json.loads(calls[0]["env"]["GITHUB_RELEASE_SNAPSHOT"]), value)
        receipt = module.receipt_for(value)
        self.assertIsNone(module.trigger_if_changed("synthetic", value["tag_name"], read=lambda url, missing=False: receipt if missing else value, request=lambda *args: self.fail("Completed prerelease started another build")))

    def test_release_workflow_accepts_published_prereleases(self):
        workflow = Path(__file__).parents[1] / ".github/workflows/cnb-release.yml"
        self.assertNotIn("!github.event.release.prerelease", workflow.read_text())

    def test_incomplete_release_cannot_start_a_task(self):
        value = self.release()
        value["assets"].pop()
        with self.assertRaises(RuntimeError):
            module.trigger_if_changed("synthetic", "v1.3.4", read=lambda *args, **kwargs: value, request=lambda *args: self.fail("Incomplete release reached CNB"))

    def test_release_event_targets_only_mirror_branch(self):
        calls = []
        def request(url, token, data=None):
            calls.append((url, token, data))
            return {"success": True, "sn": "cnb-synthetic-1"}
        result = module.trigger("synthetic-secret", "v1.3.4", request=request)
        self.assertEqual(result, "cnb-synthetic-1")
        self.assertEqual(calls[0][0], module.API + "start")
        self.assertEqual(calls[0][2]["branch"], "updates")
        self.assertEqual(calls[0][2]["event"], "api_trigger")
        self.assertEqual(calls[0][2]["env"], {"GITHUB_RELEASE_TAG": "v1.3.4"})
        self.assertNotIn("synthetic-secret", str(calls[0][2]))

    def test_missing_secret_and_bad_tags_never_call_api(self):
        def request(*args):
            self.fail("Invalid request reached API")
        for token, tag in (("", "v1.3.4"), ("bad\nsecret", "v1.3.4"), ("synthetic", "v1.3.4-pre-"), ("synthetic", "x; echo unsafe")):
            with self.assertRaises(RuntimeError):
                module.trigger(token, tag, request=request)

    def test_waits_for_cnb_success(self):
        statuses = iter(("pending", "running", "success"))
        def request(url, token, data=None):
            return {"success": True, "sn": "cnb-synthetic-2"} if data else {"status": next(statuses)}
        sleeps = []
        self.assertEqual(module.trigger("synthetic", wait=True, request=request, sleep=sleeps.append), "cnb-synthetic-2")
        self.assertEqual(sleeps, [5, 5])

    def test_rejected_and_failed_builds_report_failure(self):
        with self.assertRaises(RuntimeError):
            module.trigger("synthetic", request=lambda *args: {"success": False})
        def request(url, token, data=None):
            return {"success": True, "sn": "cnb-synthetic-3"} if data else {"status": "failed"}
        with self.assertRaises(RuntimeError):
            module.trigger("synthetic", wait=True, request=request)

    def test_wait_is_bounded(self):
        times = iter((0, 0, 10))
        def request(url, token, data=None):
            return {"success": True, "sn": "cnb-synthetic-4"} if data else {"status": "running"}
        with self.assertRaises(RuntimeError):
            module.trigger("synthetic", wait=True, request=request, sleep=lambda _: None, clock=lambda: next(times), timeout=5)

    def test_credential_cannot_be_sent_to_other_api(self):
        with self.assertRaises(RuntimeError):
            module.request_json("https://api.github.com/repos/example", "synthetic")

    def test_github_token_authenticates_only_source_metadata_requests(self):
        with mock.patch.dict(os.environ, {"GITHUB_TOKEN": "synthetic-github-token"}), mock.patch.object(module, "build_opener") as opener:
            open_request = opener.return_value.open
            open_request.side_effect = [io.BytesIO(b"{}"), io.BytesIO(b"{}")]
            module.public_json(module.GITHUB_RELEASES + "latest")
            module.public_json("https://cnb.cool/" + module.REPOSITORY + "/-/git/raw/updates/receipts/v1.6.1.json")
        github, cnb = (call.args[0] for call in open_request.call_args_list)
        self.assertEqual(github.get_header("Authorization"), "Bearer synthetic-github-token")
        self.assertIsNone(cnb.get_header("Authorization"))


if __name__ == "__main__":
    unittest.main()

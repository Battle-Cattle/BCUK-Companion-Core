import io
import json
import unittest
import urllib.error
import urllib.request
from contextlib import redirect_stderr, redirect_stdout
from unittest import mock

import change_stack

HEAD = "a" * 40
NEWER = "f" * 40


def sample():
    """A trimmed `stack` object in the shape the endpoint answers with."""
    return {
        "artifact": {"headCommitId": HEAD},
        "reviewLifecycle": {"status": "completed"},
        "securityArchitectureReview": {
            "risk": {"score": "moderate", "userJustification": "Keys move."},
            "concerns": [
                {"id": "issuer", "severity": "medium", "summary": "Bind\nthe issuer.\u001b[31m",
                 "relatedPaths": ["src/A.cs"]},
                {"id": "earlier-1", "severity": "high", "summary": "Carried over."},
                {"id": "small", "severity": "low", "summary": "A small one."},
            ],
        },
        "mergeRisk": {
            "level": "low",
            "assessedCommitId": HEAD,
            "userJustification": "Try it live.",
            "activeRiskDrivers": [{"summary": "Login changes", "userReason": "Users could be locked out."}],
        },
    }


def body(stack):
    return json.dumps({"data": {"stack": stack}}) + '\n{"type": "layer"}\n'


class ParseAndRender(unittest.TestCase):
    def render(self, stack, head=HEAD):
        return change_stack.render(7, change_stack.parse(body(stack)), head)

    def test_prints_each_finding_with_its_severity_files_and_commit(self):
        text = self.render(sample())
        self.assertIn("untrusted data", text)
        self.assertIn("Security architecture risk: Moderate, assessed at aaaaaaa\n", text)
        self.assertIn("  Medium [src/A.cs]: Bind the issuer. [31m\n", text)
        self.assertIn("High (carried from an earlier review): Carried over.", text)
        self.assertIn("Merge Risk: Low, assessed at aaaaaaa\n", text)
        self.assertIn("Driver (rated Low): Login changes Users could be locked out.", text)

    def test_counts_only_new_concerns_above_minor(self):
        self.assertIn("call for a full review): 1", self.render(sample()))

    def test_marks_an_older_assessment_stale(self):
        self.assertIn("STALE (the head is fffffff)", self.render(sample(), NEWER))
        self.assertIn("head unknown", self.render(sample(), None))

    def test_says_when_a_rating_or_its_findings_are_absent(self):
        stack = sample()
        del stack["securityArchitectureReview"]
        stack["mergeRisk"]["activeRiskDrivers"] = []
        stack["reviewLifecycle"]["status"] = "in_progress"
        text = self.render(stack)
        self.assertIn("Security architecture risk: none on the page", text)
        self.assertIn("No findings listed", text)
        self.assertIn("review is in_progress", text)
        self.assertIn("full review): unknown (no Security architecture review on the page)", text)

    def test_gives_no_count_unless_the_assessment_is_complete_and_current(self):
        for state, head in (("in_progress", HEAD), ("", HEAD), ("completed", NEWER), ("completed", None)):
            stack = sample()
            stack["reviewLifecycle"]["status"] = state
            with self.subTest(state=state, head=head):
                self.assertIn("full review): unknown (", self.render(stack, head))

    def test_reports_a_bad_assessment_as_unread_and_keeps_the_other(self):
        security, merge = "securityArchitectureReview", "mergeRisk"
        changes = [
            (security, "concerns list", lambda s: s[security].pop("concerns")),
            (security, "architecture concern", lambda s: s[security]["concerns"][0].pop("severity")),
            (security, "file list", lambda s: s[security]["concerns"][0].update(relatedPaths="src/A.cs")),
            (security, "file list", lambda s: s[security]["concerns"][0].update(relatedPaths=[{"path": "a"}])),
            (security, "unexpected shape", lambda s: s[security].update(risk="high")),
            (merge, "Merge Risk level", lambda s: s[merge].update(level="severe")),
            (merge, "Merge Risk driver", lambda s: s[merge].update(activeRiskDrivers=["text"])),
        ]
        for empty in ({}, [], False, ""):
            changes.append((security, "Security architecture", lambda s, v=empty: s.update({security: v})))
            changes.append((merge, "Merge Risk", lambda s, v=empty: s.update({merge: v})))
        for part, reason, change in changes:
            stack = sample()
            change(stack)
            with self.subTest(part=part, reason=reason, value=stack[part]):
                text = self.render(stack)
                self.assertRegex(text, f"could not read it: .*{reason}")
                self.assertIn("Read what is missing by hand: https://", text)
                self.assertIn("Login changes" if part == security else "Bind the issuer.", text)
                self.assertEqual(part == security, "full review): unknown" in text)

    def test_treats_a_page_without_a_commit_or_any_assessment_as_unreadable(self):
        changes = {
            "reviewed commit": lambda s: s.pop("artifact"),
            "risk assessment": lambda s: (s.pop("mergeRisk"), s.pop("securityArchitectureReview")),
        }
        for reason, change in changes.items():
            stack = sample()
            change(stack)
            with self.subTest(reason), self.assertRaisesRegex(change_stack.Unreadable, reason):
                change_stack.parse(body(stack))

    def test_treats_an_app_shell_as_unreadable(self):
        for answer in ("<html></html>", "[]", '{"data": null}'):
            with self.subTest(answer), self.assertRaisesRegex(change_stack.Unreadable, "not the expected data"):
                change_stack.parse(answer)


class Command(unittest.TestCase):
    def run_main(self, answer):
        """Runs the command on PR 7 with a faked endpoint: `answer` is a body or an exception."""
        fake = {"side_effect": answer} if isinstance(answer, Exception) else {"return_value": io.BytesIO(answer)}
        output = io.StringIO()
        with mock.patch.object(change_stack, "open_https", **fake), \
                mock.patch.object(change_stack, "head_of", return_value=HEAD), redirect_stdout(output):
            code = change_stack.main(["change_stack.py", "7"])
        return code, output.getvalue()

    def test_prints_the_findings(self):
        code, output = self.run_main(body(sample()).encode())
        self.assertEqual(0, code)
        self.assertIn("Bind the issuer.", output)

    def test_reports_text_that_cannot_be_printed_as_unread(self):
        stack = sample()
        stack["securityArchitectureReview"]["concerns"][0]["summary"] = "Finding \ud800 text"
        raw = io.BytesIO()
        output = io.TextIOWrapper(raw, encoding="utf-8")  # strict, unlike StringIO
        with mock.patch.object(change_stack, "open_https", return_value=io.BytesIO(body(stack).encode())), \
                mock.patch.object(change_stack, "head_of", return_value=HEAD), redirect_stdout(output):
            code = change_stack.main(["change_stack.py", "7"])
        output.flush()
        self.assertEqual(1, code)
        self.assertIn(b"isn't valid Unicode", raw.getvalue())
        self.assertIn(b"Login changes", raw.getvalue())

    def test_exits_1_when_one_assessment_is_unread(self):
        stack = sample()
        stack["mergeRisk"] = {}
        code, output = self.run_main(body(stack).encode())
        self.assertEqual(1, code)
        self.assertIn("Bind the issuer.", output)

    def test_never_reports_a_failed_request_as_no_findings(self):
        def refused(status):
            return urllib.error.HTTPError("url", status, "no", {}, None)

        answers = {
            "sign-in required": refused(401),
            "HTTP 404": refused(404),
            "HTTP 500": refused(500),
            "the request failed": TimeoutError("timed out"),
        }
        for reason, answer in answers.items():
            with self.subTest(reason):
                code, output = self.run_main(answer)
                self.assertEqual(1, code)
                self.assertIn(reason, output)
                self.assertIn('NOT "no findings"', output)

    def test_rejects_a_bad_argument(self):
        with redirect_stderr(io.StringIO()):
            self.assertEqual(2, change_stack.main(["change_stack.py", "x"]))

    def test_reads_the_head_from_github(self):
        answer = io.BytesIO(json.dumps({"head": {"sha": HEAD}}).encode())
        with mock.patch.object(change_stack, "open_https", return_value=answer):
            self.assertEqual(HEAD, change_stack.head_of(7))
        for failure in ({"side_effect": OSError}, {"return_value": io.BytesIO(b"{}")}):
            with self.subTest(failure), mock.patch.object(change_stack, "open_https", **failure):
                self.assertIsNone(change_stack.head_of(7))

    def test_opens_only_https(self):
        for url in ("file:///etc/hostname", "http://example.invalid/"):
            with self.subTest(url), self.assertRaisesRegex(urllib.error.URLError, "unknown url type"):
                change_stack.open_https(urllib.request.Request(url))


if __name__ == "__main__":
    unittest.main()

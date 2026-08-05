from __future__ import annotations

import json
import unittest

from scripts import fake_paddleocr_services as fixture


class FakePaddleOcrServicesTests(unittest.TestCase):
    def test_every_processor_fixture_has_two_aligned_pages(self) -> None:
        for processor in fixture.PROCESSORS:
            with self.subTest(processor=processor):
                result = fixture.result_fixture(processor)
                self.assertEqual(processor, result["processorId"])
                self.assertEqual("3.7.0", result["providerVersion"])
                self.assertEqual(2, len(result["pages"]))
                for expected_page, page in enumerate(result["pages"], start=1):
                    self.assertEqual(expected_page, page["pageNumber"])
                    visual = page["alignedPageImage"]
                    self.assertEqual(page["coordinateWidth"], visual["width"])
                    self.assertEqual(page["coordinateHeight"], visual["height"])

    def test_vl_fixture_does_not_synthesize_block_confidence(self) -> None:
        result = fixture.result_fixture("paddle.paddleocr-vl-1.6")

        for page in result["pages"]:
            for block in page["providerResult"]["parsing_res_list"]:
                self.assertNotIn("score", block)

    def test_job_exposes_queued_measured_progress_and_completion(self) -> None:
        job = fixture.FixtureJob("a" * 32, {})

        observations = [job.status("paddle.pp-ocrv6") for _ in range(5)]

        self.assertEqual(
            ["queued", "running", "running", "running", "succeeded"],
            [observation["state"] for observation in observations],
        )
        self.assertEqual([0, 0, 1, 2, 2], [value["completedPages"] for value in observations])
        self.assertEqual("finalizing", observations[3]["stage"])
        self.assertEqual(1, len({value["createdAt"] for value in observations}))
        self.assertIsNone(observations[0]["startedAt"])
        self.assertEqual(1, len({value["startedAt"] for value in observations[1:]}))
        self.assertTrue(all(value["completedAt"] is None for value in observations[:-1]))
        self.assertIsNotNone(observations[-1]["completedAt"])

    def test_canceled_job_keeps_terminal_timestamps_stable(self) -> None:
        job = fixture.FixtureJob("a" * 32, {})
        queued = job.status("paddle.pp-ocrv6")
        job.canceled = True

        canceled = [job.status("paddle.pp-ocrv6") for _ in range(2)]

        self.assertTrue(all(value["state"] == "canceled" for value in canceled))
        self.assertEqual(queued["createdAt"], canceled[0]["createdAt"])
        self.assertEqual(canceled[0]["createdAt"], canceled[1]["createdAt"])
        self.assertEqual(canceled[0]["completedAt"], canceled[1]["completedAt"])
        self.assertIsNone(canceled[0]["startedAt"])

    def test_options_are_extracted_from_multipart_body(self) -> None:
        boundary = "fixture-boundary"
        options = {"returnMarkdown": True, "minimumConfidence": 0.5}
        body = (
            f"--{boundary}\r\n"
            'Content-Disposition: form-data; name="options"\r\n'
            "Content-Type: application/json\r\n\r\n"
            f"{json.dumps(options)}\r\n"
            f"--{boundary}--\r\n"
        ).encode()

        parsed = fixture.parse_options(f"multipart/form-data; boundary={boundary}", body)

        self.assertEqual(options, parsed)


if __name__ == "__main__":
    unittest.main()

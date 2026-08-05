from __future__ import annotations

import asyncio
import tempfile
import threading
import time
import unittest
from pathlib import Path

from gateway.jobs import JobManager, JobNotFoundError, QueueFullError
from gateway.models import GatewayPageResult, JobState, OcrOptions


class FakePipeline:
    processor_id = "paddle.pp-ocrv6"

    def __init__(self, page_count: int = 2, payload_characters: int = 0) -> None:
        self.page_count = page_count
        self.payload_characters = payload_characters
        self.closed = False
        self.preflighted = False

    def preflight(self) -> None:
        self.preflighted = True

    def predict(self, input_path: Path, options: OcrOptions):
        del input_path, options
        for page_number in range(1, self.page_count + 1):
            yield GatewayPageResult(
                page_number=page_number,
                input_width=100,
                input_height=200,
                coordinate_width=100,
                coordinate_height=200,
                provider_result={
                    "page_index": page_number - 1,
                    "payload": "x" * self.payload_characters,
                },
            )

    def close(self) -> None:
        self.closed = True


class SlowPipeline(FakePipeline):
    def predict(self, input_path: Path, options: OcrOptions):
        for page in super().predict(input_path, options):
            yield page
            time.sleep(0.1)


class FailingPipeline(FakePipeline):
    def predict(self, input_path: Path, options: OcrOptions):
        yield from super().predict(input_path, options)
        raise RuntimeError("private provider failure")


class BlockingPipeline(FakePipeline):
    def __init__(self) -> None:
        super().__init__(page_count=1)
        self.started = threading.Event()
        self.release = threading.Event()

    def predict(self, input_path: Path, options: OcrOptions):
        self.started.set()
        if not self.release.wait(timeout=5):
            raise RuntimeError("test pipeline was not released")
        yield from super().predict(input_path, options)


class FailingPreflightPipeline(FakePipeline):
    def preflight(self) -> None:
        raise RuntimeError("model cache missing")


class JobManagerTests(unittest.IsolatedAsyncioTestCase):
    async def test_start_does_not_become_ready_when_preflight_fails(self) -> None:
        manager = JobManager(
            FailingPreflightPipeline(),
            queue_capacity=1,
            retention_seconds=60,
        )

        with self.assertRaisesRegex(RuntimeError, "model cache missing"):
            await manager.start()

        self.assertIsNone(manager._worker)
        self.assertIsNone(manager._reaper)
        await manager.close()

    async def test_worker_reports_measured_page_progress_and_result(self) -> None:
        pipeline = FakePipeline(page_count=2)
        manager = JobManager(pipeline, queue_capacity=1, retention_seconds=60)
        await manager.start()
        try:
            self.assertTrue(pipeline.preflighted)
            directory = Path(tempfile.mkdtemp())
            document = directory / "document.pdf"
            document.write_bytes(b"document")
            job = manager.submit(document, directory, OcrOptions(), total_pages=2)

            await self._wait_for_terminal(job)

            self.assertEqual(JobState.SUCCEEDED, job.state)
            self.assertEqual(2, job.completed_pages)
            self.assertEqual([1, 2], [page.page_number for page in manager.result(job.id).pages])
            self.assertFalse(directory.exists())
        finally:
            await manager.close()

    async def test_queued_job_cancels_and_cleans_input_immediately(self) -> None:
        manager = JobManager(FakePipeline(), queue_capacity=1, retention_seconds=60)
        directory = Path(tempfile.mkdtemp())
        document = directory / "document.png"
        document.write_bytes(b"document")
        job = manager.submit(document, directory, OcrOptions(), total_pages=1)

        canceled = manager.cancel(job.id)

        self.assertEqual(JobState.CANCELED, canceled.state)
        self.assertFalse(directory.exists())
        await manager.close()

    async def test_bounded_queue_rejects_excess_job_and_cleans_it(self) -> None:
        manager = JobManager(FakePipeline(), queue_capacity=1, retention_seconds=60)
        first_directory = Path(tempfile.mkdtemp())
        first_document = first_directory / "first.png"
        first_document.write_bytes(b"first")
        manager.submit(first_document, first_directory, OcrOptions(), total_pages=1)

        rejected_directory = Path(tempfile.mkdtemp())
        rejected_document = rejected_directory / "second.png"
        rejected_document.write_bytes(b"second")
        with self.assertRaises(QueueFullError):
            manager.submit(rejected_document, rejected_directory, OcrOptions(), total_pages=1)

        self.assertFalse(rejected_directory.exists())
        await manager.close()

    async def test_canceling_a_queued_job_releases_capacity_immediately(self) -> None:
        pipeline = BlockingPipeline()
        manager = JobManager(pipeline, queue_capacity=1, retention_seconds=60)
        await manager.start()
        try:
            running_directory = Path(tempfile.mkdtemp())
            running_document = running_directory / "running.png"
            running_document.write_bytes(b"running")
            running = manager.submit(
                running_document,
                running_directory,
                OcrOptions(),
                total_pages=1,
            )
            self.assertTrue(await asyncio.to_thread(pipeline.started.wait, 2))

            queued_directory = Path(tempfile.mkdtemp())
            queued_document = queued_directory / "queued.png"
            queued_document.write_bytes(b"queued")
            queued = manager.submit(queued_document, queued_directory, OcrOptions(), total_pages=1)
            manager.cancel(queued.id)

            replacement_directory = Path(tempfile.mkdtemp())
            replacement_document = replacement_directory / "replacement.png"
            replacement_document.write_bytes(b"replacement")
            replacement = manager.submit(
                replacement_document,
                replacement_directory,
                OcrOptions(),
                total_pages=1,
            )

            self.assertEqual(JobState.QUEUED, replacement.state)
            pipeline.release.set()
            await self._wait_for_terminal(running)
            await self._wait_for_terminal(replacement)
        finally:
            pipeline.release.set()
            await manager.close()

    async def test_submit_cancel_churn_leaves_no_transport_tombstones(self) -> None:
        manager = JobManager(FakePipeline(), queue_capacity=4, retention_seconds=60)
        try:
            for index in range(100):
                directory = Path(tempfile.mkdtemp())
                document = directory / f"document-{index}.png"
                document.write_bytes(b"document")
                job = manager.submit(document, directory, OcrOptions(), total_pages=1)
                manager.cancel(job.id)

            self.assertEqual(0, len(manager._queue))
            self.assertLessEqual(len(manager._jobs), 32)
        finally:
            await manager.close()

    async def test_capacity_is_one_running_worker_plus_four_queued_jobs(self) -> None:
        pipeline = BlockingPipeline()
        manager = JobManager(pipeline, queue_capacity=4, retention_seconds=60)
        await manager.start()
        try:
            running_directory = Path(tempfile.mkdtemp())
            running_document = running_directory / "running.png"
            running_document.write_bytes(b"running")
            manager.submit(running_document, running_directory, OcrOptions(), total_pages=1)
            self.assertTrue(await asyncio.to_thread(pipeline.started.wait, 2))

            for index in range(4):
                directory = Path(tempfile.mkdtemp())
                document = directory / f"queued-{index}.png"
                document.write_bytes(b"queued")
                manager.submit(document, directory, OcrOptions(), total_pages=1)

            rejected_directory = Path(tempfile.mkdtemp())
            rejected_document = rejected_directory / "rejected.png"
            rejected_document.write_bytes(b"rejected")
            with self.assertRaises(QueueFullError):
                manager.submit(rejected_document, rejected_directory, OcrOptions(), total_pages=1)
            self.assertFalse(rejected_directory.exists())
        finally:
            pipeline.release.set()
            await manager.close()

    async def test_running_job_cancels_at_a_page_boundary(self) -> None:
        manager = JobManager(SlowPipeline(page_count=3), queue_capacity=1, retention_seconds=60)
        await manager.start()
        try:
            directory = Path(tempfile.mkdtemp())
            document = directory / "document.pdf"
            document.write_bytes(b"document")
            job = manager.submit(document, directory, OcrOptions(), total_pages=3)
            for _ in range(100):
                if job.completed_pages >= 1:
                    break
                await asyncio.sleep(0.01)

            manager.cancel(job.id)
            await self._wait_for_terminal(job)

            self.assertEqual(JobState.CANCELED, job.state)
            self.assertGreaterEqual(job.completed_pages, 1)
            self.assertLess(job.completed_pages, 3)
            self.assertFalse(directory.exists())
        finally:
            await manager.close()

    async def test_failure_is_sanitized_and_input_is_cleaned(self) -> None:
        manager = JobManager(FailingPipeline(page_count=1), queue_capacity=1, retention_seconds=60)
        await manager.start()
        try:
            directory = Path(tempfile.mkdtemp())
            document = directory / "document.png"
            document.write_bytes(b"document")
            job = manager.submit(document, directory, OcrOptions(), total_pages=2)

            await self._wait_for_terminal(job)

            self.assertEqual(JobState.FAILED, job.state)
            self.assertEqual("inference_failed", job.error.code)
            self.assertNotIn("private provider failure", job.error.message)
            self.assertFalse(directory.exists())
        finally:
            await manager.close()

    async def test_completed_results_expire_from_memory(self) -> None:
        now = [0.0]
        manager = JobManager(
            FakePipeline(page_count=1),
            queue_capacity=1,
            retention_seconds=1,
            clock=lambda: now[0],
        )
        await manager.start()
        try:
            directory = Path(tempfile.mkdtemp())
            document = directory / "document.png"
            document.write_bytes(b"document")
            job = manager.submit(document, directory, OcrOptions(), total_pages=1)
            await self._wait_for_terminal(job)
            now[0] = 2.0
            await asyncio.sleep(1.1)

            with self.assertRaises(JobNotFoundError):
                manager.get(job.id)
        finally:
            await manager.close()

    async def test_oldest_terminal_job_is_evicted_by_count_budget(self) -> None:
        manager = JobManager(
            FakePipeline(page_count=1),
            queue_capacity=1,
            retention_seconds=60,
            maximum_terminal_jobs=2,
        )
        await manager.start()
        try:
            jobs = []
            for index in range(3):
                directory = Path(tempfile.mkdtemp())
                document = directory / f"document-{index}.png"
                document.write_bytes(b"document")
                job = manager.submit(document, directory, OcrOptions(), total_pages=1)
                await self._wait_for_terminal(job)
                jobs.append(job)

            with self.assertRaises(JobNotFoundError):
                manager.get(jobs[0].id)
            self.assertEqual(JobState.SUCCEEDED, manager.get(jobs[1].id).state)
            self.assertEqual(JobState.SUCCEEDED, manager.get(jobs[2].id).state)
        finally:
            await manager.close()

    async def test_oldest_result_is_evicted_by_aggregate_byte_budget(self) -> None:
        manager = JobManager(
            FakePipeline(page_count=1, payload_characters=3_000),
            queue_capacity=1,
            retention_seconds=60,
            maximum_result_bytes=4_096,
            maximum_retained_result_bytes=4_096,
        )
        await manager.start()
        try:
            completed = []
            for index in range(2):
                directory = Path(tempfile.mkdtemp())
                document = directory / f"document-{index}.png"
                document.write_bytes(b"document")
                job = manager.submit(document, directory, OcrOptions(), total_pages=1)
                await self._wait_for_terminal(job)
                completed.append(job)

            with self.assertRaises(JobNotFoundError):
                manager.get(completed[0].id)
            self.assertEqual(JobState.SUCCEEDED, manager.get(completed[1].id).state)
        finally:
            await manager.close()

    @staticmethod
    async def _wait_for_terminal(job) -> None:
        for _ in range(100):
            if job.is_terminal:
                return
            await asyncio.sleep(0.01)
        raise AssertionError("Job did not reach a terminal state")

"""Bounded in-memory job queue with secure temporary-file lifecycle."""

from __future__ import annotations

import asyncio
import contextlib
import dataclasses
import logging
import shutil
import time
import uuid
from collections import deque
from collections.abc import Callable, Iterator
from datetime import datetime, timezone
from pathlib import Path

from .models import (
    GatewayError,
    GatewayJobResult,
    GatewayPageResult,
    JobStage,
    JobState,
    JobStatusResponse,
    ProcessorOptions,
)
from .pipelines import PaddlePipeline


LOGGER = logging.getLogger(__name__)


def _utc_now() -> datetime:
    return datetime.now(timezone.utc)


def _timestamp(value: datetime | None) -> str | None:
    return value.isoformat().replace("+00:00", "Z") if value else None


@dataclasses.dataclass(slots=True)
class JobRecord:
    id: str
    processor_id: str
    input_path: Path
    temporary_directory: Path
    options: ProcessorOptions
    total_pages: int
    state: JobState = JobState.QUEUED
    stage: JobStage = JobStage.QUEUED
    completed_pages: int = 0
    created_at: datetime = dataclasses.field(default_factory=_utc_now)
    started_at: datetime | None = None
    completed_at: datetime | None = None
    cancel_requested: bool = False
    pages: list[GatewayPageResult] = dataclasses.field(default_factory=list)
    error: GatewayError | None = None
    result_bytes: int = 0

    @property
    def is_terminal(self) -> bool:
        return self.state in (JobState.SUCCEEDED, JobState.FAILED, JobState.CANCELED)

    def status(self) -> JobStatusResponse:
        return JobStatusResponse(
            id=self.id,
            processor_id=self.processor_id,
            state=self.state,
            stage=self.stage,
            completed_pages=self.completed_pages,
            total_pages=self.total_pages,
            created_at=_timestamp(self.created_at) or "",
            started_at=_timestamp(self.started_at),
            completed_at=_timestamp(self.completed_at),
            cancel_requested=self.cancel_requested,
            error=self.error,
        )


class QueueFullError(RuntimeError):
    pass


class JobNotFoundError(KeyError):
    pass


class ResultNotReadyError(RuntimeError):
    pass


class JobManager:
    def __init__(
        self,
        pipeline: PaddlePipeline,
        *,
        queue_capacity: int,
        retention_seconds: int,
        maximum_result_bytes: int = 128 * 1024 * 1024,
        maximum_retained_result_bytes: int = 256 * 1024 * 1024,
        maximum_terminal_jobs: int = 32,
        clock: Callable[[], float] = time.monotonic,
    ) -> None:
        if queue_capacity < 1:
            raise ValueError("queue_capacity must be positive")
        if retention_seconds < 1:
            raise ValueError("retention_seconds must be positive")
        if maximum_result_bytes < 1024:
            raise ValueError("maximum_result_bytes must be at least 1024")
        if maximum_retained_result_bytes < maximum_result_bytes:
            raise ValueError("maximum_retained_result_bytes must be at least maximum_result_bytes")
        if maximum_terminal_jobs < 1:
            raise ValueError("maximum_terminal_jobs must be positive")
        self._pipeline = pipeline
        # FastAPI and the worker share one event loop, so a removable deque plus
        # an event provides exact bounded admission without canceled tombstones.
        self._queue: deque[str] = deque()
        self._queue_available = asyncio.Event()
        self._queue_capacity = queue_capacity
        self._retention_seconds = retention_seconds
        self._maximum_result_bytes = maximum_result_bytes
        self._maximum_retained_result_bytes = maximum_retained_result_bytes
        self._maximum_terminal_jobs = maximum_terminal_jobs
        self._clock = clock
        self._jobs: dict[str, JobRecord] = {}
        self._completed_at_monotonic: dict[str, float] = {}
        self._terminal_order: deque[str] = deque()
        self._retained_result_bytes = 0
        self._worker: asyncio.Task[None] | None = None
        self._reaper: asyncio.Task[None] | None = None

    @property
    def processor_id(self) -> str:
        return self._pipeline.processor_id

    async def start(self) -> None:
        if self._worker is not None:
            return
        # Readiness is fail-closed: construct the exact model pipeline and
        # verify required runtime dependencies before accepting any jobs.
        await asyncio.to_thread(self._pipeline.preflight)
        self._worker = asyncio.create_task(self._work(), name="paddleocr-job-worker")
        self._reaper = asyncio.create_task(self._reap(), name="paddleocr-job-reaper")

    async def close(self) -> None:
        tasks = [task for task in (self._worker, self._reaper) if task is not None]
        for task in tasks:
            task.cancel()
        for task in tasks:
            with contextlib.suppress(asyncio.CancelledError):
                await task
        self._pipeline.close()
        for job in tuple(self._jobs.values()):
            self._remove_files(job)
        self._jobs.clear()
        self._queue.clear()
        self._queue_available.clear()
        self._terminal_order.clear()
        self._completed_at_monotonic.clear()
        self._retained_result_bytes = 0

    def submit(
        self,
        input_path: Path,
        temporary_directory: Path,
        options: ProcessorOptions,
        total_pages: int,
    ) -> JobRecord:
        job_id = uuid.uuid4().hex
        job = JobRecord(
            id=job_id,
            processor_id=self._pipeline.processor_id,
            input_path=input_path,
            temporary_directory=temporary_directory,
            options=options,
            total_pages=total_pages,
        )
        if len(self._queue) >= self._queue_capacity:
            self._remove_files(job)
            raise QueueFullError("The inference queue is full")
        self._jobs[job_id] = job
        self._queue.append(job_id)
        self._queue_available.set()
        return job

    def get(self, job_id: str) -> JobRecord:
        try:
            return self._jobs[job_id]
        except KeyError as exception:
            raise JobNotFoundError(job_id) from exception

    def result(self, job_id: str) -> GatewayJobResult:
        job = self.get(job_id)
        if job.state is not JobState.SUCCEEDED:
            raise ResultNotReadyError(job_id)
        return GatewayJobResult(
            processor_id=job.processor_id,
            pages=list(job.pages),
        )

    def cancel(self, job_id: str) -> JobRecord:
        job = self.get(job_id)
        if job.is_terminal:
            return job
        job.cancel_requested = True
        if job.state is JobState.QUEUED:
            self._queue.remove(job.id)
            if not self._queue:
                self._queue_available.clear()
            self._finish(job, JobState.CANCELED)
        return job

    async def _work(self) -> None:
        while True:
            while not self._queue:
                self._queue_available.clear()
                await self._queue_available.wait()
            job_id = self._queue.popleft()
            if not self._queue:
                self._queue_available.clear()
            job = self._jobs.get(job_id)
            if job is None or job.is_terminal:
                continue
            await self._run(job)

    async def _run(self, job: JobRecord) -> None:
        job.state = JobState.RUNNING
        job.stage = JobStage.ANALYZING
        job.started_at = _utc_now()
        try:
            iterator = await asyncio.to_thread(
                self._pipeline.predict,
                job.input_path,
                job.options,
            )
            while True:
                if job.cancel_requested:
                    self._finish(job, JobState.CANCELED)
                    return
                has_value, page = await asyncio.to_thread(_next_page, iterator)
                if not has_value:
                    break
                if page is None:
                    raise RuntimeError("PaddleOCR yielded an empty page")
                if len(job.pages) >= job.total_pages:
                    raise RuntimeError("PaddleOCR yielded more pages than the validated document")
                job.pages.append(page)
                job.completed_pages = len(job.pages)
                job.result_bytes += len(page.model_dump_json(by_alias=True).encode("utf-8"))
                if job.result_bytes > self._maximum_result_bytes:
                    raise RuntimeError("The serialized inference result exceeds the configured limit")

            if job.completed_pages != job.total_pages:
                raise RuntimeError("PaddleOCR did not return every validated document page")
            job.stage = JobStage.FINALIZING
            self._finish(job, JobState.SUCCEEDED)
        except asyncio.CancelledError:
            raise
        except Exception:
            LOGGER.exception("PaddleOCR job %s failed", job.id)
            # Do not leak input data or provider internals through the public status response.
            job.error = GatewayError(
                code="inference_failed",
                message="The PaddleOCR pipeline could not process this document.",
            )
            self._finish(job, JobState.FAILED)

    def _finish(self, job: JobRecord, state: JobState) -> None:
        if state is not JobState.SUCCEEDED:
            job.pages.clear()
            job.result_bytes = 0
        job.state = state
        job.stage = JobStage.COMPLETED
        job.completed_at = _utc_now()
        self._completed_at_monotonic[job.id] = self._clock()
        self._terminal_order.append(job.id)
        self._retained_result_bytes += job.result_bytes
        self._remove_files(job)
        self._enforce_retention_budgets()

    def _enforce_retention_budgets(self) -> None:
        while (
            len(self._terminal_order) > self._maximum_terminal_jobs
            or self._retained_result_bytes > self._maximum_retained_result_bytes
        ):
            self._evict_terminal(self._terminal_order[0])

    def _evict_terminal(self, job_id: str) -> None:
        job = self._jobs.pop(job_id, None)
        self._completed_at_monotonic.pop(job_id, None)
        try:
            self._terminal_order.remove(job_id)
        except ValueError:
            pass
        if job is not None:
            self._retained_result_bytes -= job.result_bytes
            self._remove_files(job)

    async def _reap(self) -> None:
        interval = min(30.0, max(1.0, self._retention_seconds / 2))
        while True:
            await asyncio.sleep(interval)
            threshold = self._clock() - self._retention_seconds
            while self._terminal_order:
                job_id = self._terminal_order[0]
                if self._completed_at_monotonic[job_id] > threshold:
                    break
                self._evict_terminal(job_id)

    @staticmethod
    def _remove_files(job: JobRecord) -> None:
        shutil.rmtree(job.temporary_directory, ignore_errors=True)


def _next_page(iterator: Iterator[GatewayPageResult]) -> tuple[bool, GatewayPageResult | None]:
    try:
        return True, next(iterator)
    except StopIteration:
        return False, None

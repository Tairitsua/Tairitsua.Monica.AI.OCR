from __future__ import annotations

import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from scripts import inspect_images


VERSION = "0.1.0-alpha.1"
REVISION = "0123456789abcdef0123456789abcdef01234567"
CREATED = "2026-08-03T09:30:00+08:00"
REPOSITORY = "ghcr.io/tairitsua/monica-ai-ocr-paddleocr"
SOURCE = "https://github.com/Tairitsua/Tairitsua.Monica.AI.OCR"
COMPANION = "Tairitsua.Monica.AI.OCR.PaddleOCR"
MANIFEST_DIGEST = "sha256:" + "a" * 64
CONFIG_DIGEST = "sha256:" + "b" * 64
INDEX_DIGEST = "sha256:" + "c" * 64
ATTESTATION_DIGEST = "sha256:" + "d" * 64


def _manifest() -> dict[str, object]:
    return {
        "schemaVersion": 2,
        "version": VERSION,
        "repositoryUrl": SOURCE,
        "source": {"available": True},
        "ociImages": [
            {
                "repository": REPOSITORY,
                "companionPackageId": COMPANION,
                "targets": [
                    {
                        "bakeTarget": "paddleocr-cpu-amd64",
                        "tagSuffix": "cpu-amd64",
                        "accelerator": "cpu",
                        "platform": "linux/amd64",
                    },
                    {
                        "bakeTarget": "paddleocr-nvidia-cu126-amd64",
                        "tagSuffix": "nvidia-cu126-amd64",
                        "accelerator": "nvidia",
                        "platform": "linux/amd64",
                    },
                ],
            }
        ],
    }


def _inspected(accelerator: str) -> dict[str, object]:
    return {
        "Os": "linux",
        "Architecture": "amd64",
        "Config": {
            "User": "10001:10001",
            "Healthcheck": {"Test": ["CMD", "python", "-c", "pass"]},
            "Labels": {
                "org.opencontainers.image.version": VERSION,
                "org.opencontainers.image.revision": REVISION,
                "org.opencontainers.image.created": CREATED,
                "org.opencontainers.image.source": SOURCE,
                "io.monica.companion-package": COMPANION,
                "io.monica.accelerator": accelerator,
                "io.monica.licenses.path": "/licenses",
            },
        },
    }


def _direct_manifest(
    *,
    manifest_digest: str = MANIFEST_DIGEST,
    config_digest: str = CONFIG_DIGEST,
    media_type: str = "application/vnd.oci.image.manifest.v1+json",
) -> dict[str, object]:
    config_media_type = (
        "application/vnd.docker.container.image.v1+json"
        if media_type == "application/vnd.docker.distribution.manifest.v2+json"
        else "application/vnd.oci.image.config.v1+json"
    )
    return {
        "schemaVersion": 2,
        "mediaType": media_type,
        "digest": manifest_digest,
        "config": {
            "mediaType": config_media_type,
            "digest": config_digest,
            "size": 123,
        },
        "layers": [],
    }


def _build_metadata(
    *,
    manifest_digest: str = MANIFEST_DIGEST,
    config_digest: str = CONFIG_DIGEST,
) -> dict[str, object]:
    return {
        "paddleocr-cpu-amd64": {
            "containerimage.config.digest": config_digest,
            "containerimage.digest": manifest_digest,
            "containerimage.descriptor": {
                "mediaType": "application/vnd.oci.image.manifest.v1+json",
                "digest": manifest_digest,
                "size": 456,
            },
        }
    }


def _attested_index() -> dict[str, object]:
    return {
        "schemaVersion": 2,
        "mediaType": "application/vnd.oci.image.index.v1+json",
        "digest": INDEX_DIGEST,
        "manifests": [
            {
                "mediaType": "application/vnd.oci.image.manifest.v1+json",
                "digest": MANIFEST_DIGEST,
                "platform": {"os": "linux", "architecture": "amd64"},
            },
            {
                "mediaType": "application/vnd.oci.image.manifest.v1+json",
                "digest": ATTESTATION_DIGEST,
                "annotations": {
                    "vnd.docker.reference.type": "attestation-manifest",
                    "vnd.docker.reference.digest": MANIFEST_DIGEST,
                },
                "platform": {"os": "unknown", "architecture": "unknown"},
            },
        ],
    }


def _attestation_manifest(*predicates: str) -> dict[str, object]:
    return {
        "schemaVersion": 2,
        "mediaType": "application/vnd.oci.image.manifest.v1+json",
        "digest": ATTESTATION_DIGEST,
        "config": {
            "mediaType": "application/vnd.oci.empty.v1+json",
            "digest": "sha256:" + "e" * 64,
            "size": 2,
        },
        "layers": [
            {
                "mediaType": "application/vnd.in-toto+json",
                "digest": "sha256:" + f"{index:x}" * 64,
                "annotations": {"in-toto.io/predicate-type": predicate},
            }
            for index, predicate in enumerate(predicates, start=1)
        ],
    }


class ImageInspectionTests(unittest.TestCase):
    def _root(self, directory: str) -> Path:
        root = Path(directory)
        (root / "monica.manifest.json").write_text(
            json.dumps(_manifest()), encoding="utf-8"
        )
        return root

    def test_selected_target_requires_exact_provenance_and_contract_labels(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = self._root(directory)
            with patch.object(
                inspect_images, "docker_inspect", return_value=_inspected("cpu")
            ) as docker_inspect:
                findings = inspect_images.validate(
                    root,
                    expected_revision=REVISION,
                    expected_created=CREATED,
                    selected_targets={"paddleocr-cpu-amd64"},
                )

        self.assertEqual(findings, [])
        docker_inspect.assert_called_once_with(
            f"{REPOSITORY}:{VERSION}-cpu-amd64"
        )

    def test_reports_revision_created_and_accelerator_mismatches(self) -> None:
        inspected = _inspected("cpu")
        labels = inspected["Config"]["Labels"]  # type: ignore[index]
        labels["org.opencontainers.image.revision"] = "f" * 40  # type: ignore[index]
        labels["org.opencontainers.image.created"] = "2026-08-03T00:00:00Z"  # type: ignore[index]
        labels["io.monica.accelerator"] = "nvidia"  # type: ignore[index]

        with tempfile.TemporaryDirectory() as directory:
            root = self._root(directory)
            with patch.object(inspect_images, "docker_inspect", return_value=inspected):
                findings = inspect_images.validate(
                    root,
                    expected_revision=REVISION,
                    expected_created=CREATED,
                    selected_targets={"paddleocr-cpu-amd64"},
                )

        mismatched_labels = {
            finding.message.split("'")[1]
            for finding in findings
            if finding.code == "MTI005"
        }
        self.assertEqual(
            mismatched_labels,
            {
                "org.opencontainers.image.revision",
                "org.opencontainers.image.created",
                "io.monica.accelerator",
            },
        )

    def test_rejects_placeholder_or_non_full_revision(self) -> None:
        for revision in (None, "unknown", "01234567", "a" * 41):
            with self.subTest(revision=revision):
                with self.assertRaisesRegex(ValueError, "expected-revision"):
                    inspect_images.validate_revision(revision)

    def test_rejects_placeholder_naive_or_invalid_created_time(self) -> None:
        for created in (
            None,
            "1970-01-01T00:00:00Z",
            "2026-08-03T09:30:00",
            "20260803T093000Z",
            "not-a-date",
        ):
            with self.subTest(created=created):
                with self.assertRaisesRegex(ValueError, "expected-created"):
                    inspect_images.validate_created(created)

    def test_rejects_unknown_target_without_inspecting_an_image(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = self._root(directory)
            with patch.object(inspect_images, "docker_inspect") as docker_inspect:
                with self.assertRaisesRegex(ValueError, "Unknown manifest bake target"):
                    inspect_images.validate(
                        root,
                        expected_revision=REVISION,
                        expected_created=CREATED,
                        selected_targets={"missing-target"},
                    )

        docker_inspect.assert_not_called()

    def test_remote_direct_manifest_resolves_manifest_and_config_digests(self) -> None:
        reference = f"{REPOSITORY}:{VERSION}-cpu-amd64"
        for media_type in (
            "application/vnd.oci.image.manifest.v1+json",
            "application/vnd.docker.distribution.manifest.v2+json",
        ):
            with self.subTest(media_type=media_type):
                with patch.object(
                    inspect_images,
                    "imagetools_manifest",
                    return_value=_direct_manifest(media_type=media_type),
                ) as imagetools_manifest:
                    identity = inspect_images.resolve_remote_identity(
                        reference, "linux/amd64"
                    )

                self.assertEqual(
                    identity,
                    inspect_images.ImageIdentity(MANIFEST_DIGEST, CONFIG_DIGEST),
                )
                imagetools_manifest.assert_called_once_with(reference)

    def test_remote_index_skips_first_attestation_and_resolves_expected_platform(self) -> None:
        reference = f"{REPOSITORY}:{VERSION}-cpu-amd64"
        index = {
            "schemaVersion": 2,
            "mediaType": "application/vnd.oci.image.index.v1+json",
            "digest": INDEX_DIGEST,
            "manifests": [
                {
                    "mediaType": "application/vnd.oci.image.manifest.v1+json",
                    "digest": ATTESTATION_DIGEST,
                    "annotations": {
                        "vnd.docker.reference.type": "attestation-manifest",
                        "vnd.docker.reference.digest": MANIFEST_DIGEST,
                    },
                    "platform": {"os": "unknown", "architecture": "unknown"},
                },
                {
                    "mediaType": "application/vnd.oci.image.manifest.v1+json",
                    "digest": MANIFEST_DIGEST,
                    "platform": {"os": "linux", "architecture": "amd64"},
                },
            ],
        }
        with patch.object(
            inspect_images,
            "imagetools_manifest",
            side_effect=[index, _direct_manifest()],
        ) as imagetools_manifest:
            identity = inspect_images.resolve_remote_identity(reference, "linux/amd64")

        self.assertEqual(
            identity,
            inspect_images.ImageIdentity(MANIFEST_DIGEST, CONFIG_DIGEST),
        )
        self.assertEqual(
            imagetools_manifest.call_args_list,
            [
                unittest.mock.call(reference),
                unittest.mock.call(f"{reference}@{MANIFEST_DIGEST}"),
            ],
        )

    def test_remote_index_rejects_missing_or_ambiguous_runnable_platform(self) -> None:
        reference = f"{REPOSITORY}:{VERSION}-cpu-amd64"
        arm_descriptor = {
            "mediaType": "application/vnd.oci.image.manifest.v1+json",
            "digest": MANIFEST_DIGEST,
            "platform": {"os": "linux", "architecture": "arm64"},
        }
        amd_descriptor = {
            "mediaType": "application/vnd.oci.image.manifest.v1+json",
            "digest": "sha256:" + "e" * 64,
            "platform": {"os": "linux", "architecture": "amd64"},
        }
        cases = (
            ([arm_descriptor], "runnable platform must be 'linux/amd64'"),
            ([arm_descriptor, amd_descriptor], "exactly one runnable manifest"),
        )
        for descriptors, expected_message in cases:
            with self.subTest(expected_message=expected_message):
                index = {
                    "schemaVersion": 2,
                    "mediaType": "application/vnd.oci.image.index.v1+json",
                    "digest": INDEX_DIGEST,
                    "manifests": descriptors,
                }
                with patch.object(
                    inspect_images, "imagetools_manifest", return_value=index
                ):
                    with self.assertRaisesRegex(ValueError, expected_message):
                        inspect_images.resolve_remote_identity(reference, "linux/amd64")

    def test_remote_attestations_are_bound_to_runnable_manifest(self) -> None:
        reference = f"{REPOSITORY}:{VERSION}-cpu-amd64"
        attestation = _attestation_manifest(
            inspect_images.SPDX_PREDICATE_TYPE,
            "https://slsa.dev/provenance/v0.2",
        )
        with patch.object(
            inspect_images,
            "imagetools_manifest",
            side_effect=[_attested_index(), attestation],
        ) as imagetools_manifest:
            predicates = inspect_images.resolve_remote_attestation_predicates(
                reference, MANIFEST_DIGEST
            )

        self.assertEqual(
            predicates,
            {
                inspect_images.SPDX_PREDICATE_TYPE,
                "https://slsa.dev/provenance/v0.2",
            },
        )
        self.assertEqual(
            imagetools_manifest.call_args_list,
            [
                unittest.mock.call(reference),
                unittest.mock.call(f"{reference}@{ATTESTATION_DIGEST}"),
            ],
        )

    def test_remote_attestations_require_spdx_and_slsa_predicates(self) -> None:
        reference = f"{REPOSITORY}:{VERSION}-cpu-amd64"
        for predicates, message in (
            (("https://slsa.dev/provenance/v1",), "SPDX SBOM"),
            ((inspect_images.SPDX_PREDICATE_TYPE,), "SLSA provenance"),
        ):
            with self.subTest(predicates=predicates), patch.object(
                inspect_images,
                "imagetools_manifest",
                side_effect=[_attested_index(), _attestation_manifest(*predicates)],
            ):
                with self.assertRaisesRegex(ValueError, message):
                    inspect_images.resolve_remote_attestation_predicates(
                        reference, MANIFEST_DIGEST
                    )

    def test_remote_attestation_rejects_wrong_subject_digest(self) -> None:
        reference = f"{REPOSITORY}:{VERSION}-cpu-amd64"
        index = _attested_index()
        index["manifests"][1]["annotations"][  # type: ignore[index]
            "vnd.docker.reference.digest"
        ] = "sha256:" + "f" * 64
        with patch.object(inspect_images, "imagetools_manifest", return_value=index):
            with self.assertRaisesRegex(ValueError, "not runnable manifest"):
                inspect_images.resolve_remote_attestation_predicates(
                    reference, MANIFEST_DIGEST
                )

    def test_build_metadata_keeps_manifest_and_config_digests_distinct(self) -> None:
        identity = inspect_images.load_build_identity(
            _build_metadata(), "paddleocr-cpu-amd64"
        )

        self.assertEqual(identity.manifest_digest, MANIFEST_DIGEST)
        self.assertEqual(identity.config_digest, CONFIG_DIGEST)
        self.assertNotEqual(identity.manifest_digest, identity.config_digest)

    def test_remote_validation_reports_manifest_and_config_digest_mismatches(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = self._root(directory)
            metadata_path = root / "metadata.json"
            metadata_path.write_text(json.dumps(_build_metadata()), encoding="utf-8")
            actual = inspect_images.ImageIdentity(
                "sha256:" + "e" * 64,
                "sha256:" + "f" * 64,
            )
            with patch.object(
                inspect_images, "resolve_remote_identity", return_value=actual
            ), patch.object(
                inspect_images,
                "resolve_remote_attestation_predicates",
                return_value=frozenset(
                    {
                        inspect_images.SPDX_PREDICATE_TYPE,
                        "https://slsa.dev/provenance/v0.2",
                    }
                ),
            ):
                findings = inspect_images.validate_remote(
                    root,
                    metadata_path,
                    selected_targets={"paddleocr-cpu-amd64"},
                )

        self.assertEqual({finding.code for finding in findings}, {"MTI010", "MTI011"})

    def test_remote_validation_reports_missing_attestations(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = self._root(directory)
            metadata_path = root / "metadata.json"
            metadata_path.write_text(json.dumps(_build_metadata()), encoding="utf-8")
            actual = inspect_images.ImageIdentity(MANIFEST_DIGEST, CONFIG_DIGEST)
            with patch.object(
                inspect_images, "resolve_remote_identity", return_value=actual
            ), patch.object(
                inspect_images,
                "resolve_remote_attestation_predicates",
                side_effect=ValueError("missing attestations"),
            ):
                findings = inspect_images.validate_remote(
                    root,
                    metadata_path,
                    selected_targets={"paddleocr-cpu-amd64"},
                )

        self.assertEqual([finding.code for finding in findings], ["MTI012"])


if __name__ == "__main__":
    unittest.main()

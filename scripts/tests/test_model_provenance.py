from __future__ import annotations

import io
import sys
import tarfile
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "containers" / "paddleocr"))

from model_provenance import (  # noqa: E402
    ProvenanceError,
    _obtain_verified_archive,
    _safe_extract_tar,
    load_lock,
)


class ModelProvenanceTests(unittest.TestCase):
    def test_checked_in_lock_is_complete_and_valid(self) -> None:
        document = load_lock(
            ROOT / "containers" / "paddleocr" / "model-provenance.lock.json"
        )

        self.assertEqual(19, len(document["artifacts"]))
        self.assertEqual(
            {
                "pp-ocrv6",
                "pp-structure-v3",
                "paddleocr-vl-1.6",
            },
            set(document["modelSets"]),
        )
        self.assertEqual(
            "e0068ce0bfe75b2992e5b38d06a0393c70f887f7",
            document["source"]["gitCommit"],
        )
        chart_name = "PP-Chart2Table_safetensors"
        self.assertIn(chart_name, document["modelSets"]["pp-structure-v3"])
        self.assertNotIn("PP-Chart2Table", document["artifacts"])
        self.assertEqual(
            "d16242ddb57d8170ffe9cc2ca2c87fda633f6c392b9b820b30074b811191c19e",
            document["artifacts"][chart_name]["sha256"],
        )

    def test_safe_extractor_preserves_regular_model_files(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            archive = root / "model.tar"
            payload = b"pinned-model"
            with tarfile.open(archive, "w") as tar:
                info = tarfile.TarInfo("model/inference.json")
                info.size = len(payload)
                tar.addfile(info, io.BytesIO(payload))

            destination = root / "output"
            destination.mkdir()
            _safe_extract_tar(archive, destination)

            self.assertEqual(payload, (destination / "model" / "inference.json").read_bytes())

    def test_safe_extractor_rejects_traversal_and_links(self) -> None:
        cases = [("../escape", None), ("model/link", "../../escape")]
        for name, link_name in cases:
            with self.subTest(name=name), tempfile.TemporaryDirectory() as directory:
                root = Path(directory)
                archive = root / "model.tar"
                with tarfile.open(archive, "w") as tar:
                    if link_name is None:
                        info = tarfile.TarInfo(name)
                        info.size = 1
                        tar.addfile(info, io.BytesIO(b"x"))
                    else:
                        info = tarfile.TarInfo(name)
                        info.type = tarfile.SYMTYPE
                        info.linkname = link_name
                        tar.addfile(info)
                destination = root / "output"
                destination.mkdir()

                with self.assertRaises(ProvenanceError):
                    _safe_extract_tar(archive, destination)

    def test_lock_rejects_mutated_archive_digest(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            destination = Path(directory) / "model.tar"
            artifact = {
                "cacheName": "model",
                "archiveUrl": "https://example.invalid/model.tar",
                "archiveSize": 7,
                "sha256": "0" * 64,
            }

            def write_changed_bytes(_url: str, path: Path, _size: int) -> None:
                path.write_bytes(b"changed")

            with patch("model_provenance._download", side_effect=write_changed_bytes):
                with self.assertRaisesRegex(ProvenanceError, "digest mismatch"):
                    _obtain_verified_archive(artifact, destination)


if __name__ == "__main__":
    unittest.main()

from __future__ import annotations

import base64
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
import zipfile

from scripts import promote_paddlex_fixtures
from scripts import verify_live_provider
from scripts import verify_package_consumers


class PaddleXFixturePromotionTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name) / "repo"
        model_lock = self.root / "containers" / "paddleocr" / "model-provenance.lock.json"
        model_lock.parent.mkdir(parents=True)
        model_lock.write_text('{"schemaVersion":1}\n', encoding="utf-8")
        self.model_lock_sha = hashlib.sha256(model_lock.read_bytes()).hexdigest()
        self.package_version = "0.1.0-alpha.1"
        (self.root / "monica.manifest.json").write_text(
            json.dumps(
                {
                    "schemaVersion": 2,
                    "version": self.package_version,
                    "targetFramework": "net10.0",
                    "packages": [
                        {"packageId": package_id}
                        for package_id in sorted(verify_package_consumers.CONSUMERS)
                    ],
                }
            ),
            encoding="utf-8",
        )
        self.artifacts = self.root / "artifacts"
        self.artifacts.mkdir()
        for package_id in sorted(promote_paddlex_fixtures.EXPECTED_PACKAGES):
            self._write_package(package_id)
        _, self.package_provenance = promote_paddlex_fixtures._current_package_provenance(
            self.root, self.artifacts
        )
        self.captures = {
            processor: self._write_capture(processor)
            for processor in promote_paddlex_fixtures.PROCESSOR_FILES
        }

    def _write_package(self, package_id: str) -> Path:
        path = self.artifacts / f"{package_id}.{self.package_version}.nupkg"
        nuspec = f"""<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
  <metadata>
    <id>{package_id}</id>
    <version>{self.package_version}</version>
    <authors>Tairitsua</authors>
    <description>Fixture promotion test package.</description>
  </metadata>
</package>
"""
        with zipfile.ZipFile(path, "w") as archive:
            archive.writestr(f"{package_id}.nuspec", nuspec)
        return path

    def _provider_result(self, processor_id: str) -> dict[str, object]:
        common: dict[str, object] = {"input_path": "/tmp/private/generated-input.png"}
        if processor_id == verify_live_provider.PROCESSOR_OCR:
            return {
                **common,
                "rec_texts": ["Monica OCR"],
                "rec_scores": [0.98],
                "rec_polys": [[[2, 3], [78, 3], [78, 20], [2, 20]]],
            }
        return {
            **common,
            "parsing_res_list": [
                {
                    "block_id": 1,
                    "block_label": "text",
                    "block_content": "Monica OCR",
                    "block_polygon_points": [[2, 3], [78, 3], [78, 20], [2, 20]],
                }
            ],
        }

    def _proof(self, processor_id: str) -> dict[str, object]:
        parser = processor_id != verify_live_provider.PROCESSOR_OCR
        confidence = 1 if processor_id == verify_live_provider.PROCESSOR_OCR else 0
        proof: dict[str, object] = {
            "schemaVersion": 1,
            "processorId": processor_id,
            "providerVersion": "3.7.0",
            "expectedPages": 1,
            "pageCount": 1,
            "elementCount": 1,
            "polygonVertexCount": 4,
            "reportedConfidenceCount": confidence,
            "alignedPageCount": 1,
            "resourceCount": 1,
            "resourceBytes": 16,
            "durationMilliseconds": 20.0,
            "canonicalJsonBytes": 200,
            "canonicalJsonSha256": "a" * 64,
            "operation": "documentParsing" if parser else "recognition",
            "progress": [
                {
                    "stage": "Uploading",
                    "accuracy": "Measured",
                    "elapsedMilliseconds": 1.0,
                    "completedUnits": 100,
                    "totalUnits": 100,
                    "unit": "Bytes",
                    "estimatedRemainingMilliseconds": None,
                },
                {
                    "stage": "Queued",
                    "accuracy": "Indeterminate",
                    "elapsedMilliseconds": 2.0,
                    "completedUnits": None,
                    "totalUnits": None,
                    "unit": None,
                    "estimatedRemainingMilliseconds": None,
                },
                {
                    "stage": "Finalizing",
                    "accuracy": "Indeterminate",
                    "elapsedMilliseconds": 20.0,
                    "completedUnits": None,
                    "totalUnits": None,
                    "unit": None,
                    "estimatedRemainingMilliseconds": None,
                },
            ],
        }
        if parser:
            proof["blockKinds"] = {"Text": 1}
            proof["markdownCharacters"] = 0
        return proof

    def _write_capture(self, processor_id: str) -> Path:
        capture = self.root / "captures" / processor_id.replace(".", "-")
        capture.mkdir(parents=True)
        page_png = b"\x89PNG\r\n\x1a\nfixture"
        raw_result = json.dumps(
            {
                "processorId": processor_id,
                "providerVersion": "3.7.0",
                "pages": [
                    {
                        "pageNumber": 1,
                        "inputWidth": 80,
                        "inputHeight": 40,
                        "coordinateWidth": 80,
                        "coordinateHeight": 40,
                        "providerResult": self._provider_result(processor_id),
                        "alignedPageImage": {
                            "mediaType": "image/png",
                            "data": base64.b64encode(page_png).decode("ascii"),
                            "width": 80,
                            "height": 40,
                        },
                    }
                ],
            },
            separators=(",", ":"),
        ).encode("utf-8")
        sanitized, evidence = verify_live_provider.sanitize_gateway_result(
            raw_result, expected_processor=processor_id
        )
        (capture / "gateway-result.sanitized.json").write_bytes(sanitized)

        proof = self._proof(processor_id)
        proof_bytes = (json.dumps(proof, ensure_ascii=False, indent=1) + "\n").encode("utf-8")
        (capture / "mapper-proof.json").write_bytes(proof_bytes)
        manifest = {
            "schemaVersion": 1,
            "capturedAtUtc": "2026-08-04T12:00:00+00:00",
            "processorId": processor_id,
            "providerVersion": "3.7.0",
            "paddleXVersion": "3.7.0",
            "paddleOcrVersion": "3.7.0",
            "packageId": verify_live_provider.PROVIDER_PACKAGE,
            "packageVersion": self.package_version,
            "packageArtifacts": self.package_provenance,
            "paddleXCommit": verify_live_provider.PADDLEX_COMMIT,
            "paddleOcrCommit": verify_live_provider.PADDLEOCR_COMMIT,
            "modelProvenanceLockSha256": self.model_lock_sha,
            "inputFileName": "generated-input.png",
            "inputBytes": 123,
            "inputSha256": "f" * 64,
            "expectedPages": 1,
            "mapperStatus": "passed",
            "gatewayCapture": evidence,
            "mapperProofSha256": hashlib.sha256(proof_bytes).hexdigest(),
        }
        (capture / "capture-manifest.json").write_bytes(
            promote_paddlex_fixtures._canonical_bytes(manifest)
        )
        return capture

    def test_promotes_all_three_captures_deterministically_and_validates_them(self) -> None:
        destination = self.root / "fixtures"

        paths = promote_paddlex_fixtures.promote_fixture_set(
            self.root, self.captures, destination, self.artifacts
        )
        first_bytes = {path.name: path.read_bytes() for path in paths}
        second_paths = promote_paddlex_fixtures.promote_fixture_set(
            self.root, self.captures, destination, self.artifacts
        )

        self.assertEqual(first_bytes, {path.name: path.read_bytes() for path in second_paths})
        self.assertEqual(
            paths,
            promote_paddlex_fixtures.validate_fixture_set(self.root, destination),
        )
        self.assertEqual(set(promote_paddlex_fixtures.PROCESSOR_FILES.values()), set(first_bytes))
        for processor_id, file_name in promote_paddlex_fixtures.PROCESSOR_FILES.items():
            fixture = json.loads((destination / file_name).read_text(encoding="utf-8"))
            self.assertEqual(processor_id, fixture["processorId"])
            self.assertEqual("3.7.0", fixture["provider"]["paddleXVersion"])
            self.assertEqual("3.7.0", fixture["provider"]["paddleOcrVersion"])
            self.assertEqual(
                verify_live_provider.REDACTED_BASE64,
                fixture["gatewayResult"]["pages"][0]["alignedPageImage"]["data"],
            )
            self.assertEqual(1, len(fixture["binaryPayloads"]))
            self.assertEqual(15, fixture["binaryPayloads"][0]["decodedBytes"])
            self.assertEqual(
                verify_live_provider.REDACTED_INPUT_PATH,
                fixture["gatewayResult"]["pages"][0]["providerResult"]["input_path"],
            )

    def test_refuses_incomplete_fixture_set_before_writing(self) -> None:
        destination = self.root / "fixtures"
        captures = dict(self.captures)
        captures.pop(verify_live_provider.PROCESSOR_VL)

        with self.assertRaisesRegex(
            promote_paddlex_fixtures.FixturePromotionFailure, "exactly one capture"
        ):
            promote_paddlex_fixtures.promote_fixture_set(
                self.root, captures, destination, self.artifacts
            )

        self.assertFalse(destination.exists())

    def test_structure_fixture_preserves_missing_provider_confidence(self) -> None:
        destination = self.root / "fixtures"
        promote_paddlex_fixtures.promote_fixture_set(
            self.root, self.captures, destination, self.artifacts
        )
        fixture = json.loads(
            (
                destination
                / promote_paddlex_fixtures.PROCESSOR_FILES[
                    verify_live_provider.PROCESSOR_STRUCTURE
                ]
            ).read_text(encoding="utf-8")
        )

        self.assertEqual(0, fixture["mapperProof"]["reportedConfidenceCount"])
        self.assertNotIn(
            "score",
            fixture["gatewayResult"]["pages"][0]["providerResult"][
                "parsing_res_list"
            ][0],
        )

    def test_refuses_tampered_sanitized_result_and_binary_evidence(self) -> None:
        capture = self.captures[verify_live_provider.PROCESSOR_OCR]
        result_path = capture / "gateway-result.sanitized.json"
        result = json.loads(result_path.read_text(encoding="utf-8"))
        result["pages"][0]["providerResult"]["rec_texts"][0] = "tampered"
        result_path.write_bytes(promote_paddlex_fixtures._canonical_bytes(result))

        with self.assertRaisesRegex(
            promote_paddlex_fixtures.FixturePromotionFailure, "does not match evidence"
        ):
            promote_paddlex_fixtures.promote_fixture_set(
                self.root, self.captures, self.root / "fixtures", self.artifacts
            )

    def test_refuses_uncoordinated_capture_package_hashes_before_writing(self) -> None:
        destination = self.root / "fixtures"
        capture = self.captures[verify_live_provider.PROCESSOR_STRUCTURE]
        manifest_path = capture / "capture-manifest.json"
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
        manifest["packageArtifacts"][verify_live_provider.PROVIDER_PACKAGE]["sha256"] = (
            "0" * 64
        )
        manifest_path.write_bytes(promote_paddlex_fixtures._canonical_bytes(manifest))

        with self.assertRaisesRegex(
            promote_paddlex_fixtures.FixturePromotionFailure,
            "one coordinated package version and artifact SHA-256 set",
        ):
            promote_paddlex_fixtures.promote_fixture_set(
                self.root, self.captures, destination, self.artifacts
            )

        self.assertFalse(destination.exists())

    def test_refuses_capture_set_that_does_not_match_current_connector_package(self) -> None:
        connector = (
            self.artifacts
            / f"{verify_live_provider.PROVIDER_PACKAGE}.{self.package_version}.nupkg"
        )
        with zipfile.ZipFile(connector, "a") as archive:
            archive.writestr("changed-after-capture.txt", "changed")

        with self.assertRaisesRegex(
            promote_paddlex_fixtures.FixturePromotionFailure,
            "does not match the current packed OCR artifacts",
        ):
            promote_paddlex_fixtures.promote_fixture_set(
                self.root, self.captures, self.root / "fixtures", self.artifacts
            )

    def test_validation_keeps_historical_evidence_independent_of_later_repacks(self) -> None:
        destination = self.root / "fixtures"
        paths = promote_paddlex_fixtures.promote_fixture_set(
            self.root, self.captures, destination, self.artifacts
        )
        promoted_bytes = {path.name: path.read_bytes() for path in paths}
        connector = (
            self.artifacts
            / f"{verify_live_provider.PROVIDER_PACKAGE}.{self.package_version}.nupkg"
        )
        with zipfile.ZipFile(connector, "a") as archive:
            archive.writestr("changed-after-promotion.txt", "changed")

        self.assertEqual(
            paths,
            promote_paddlex_fixtures.validate_fixture_set(self.root, destination),
        )
        self.assertEqual(
            promoted_bytes,
            {path.name: path.read_bytes() for path in paths},
        )

    def test_validation_rejects_uncoordinated_historical_package_evidence(self) -> None:
        destination = self.root / "fixtures"
        promote_paddlex_fixtures.promote_fixture_set(
            self.root, self.captures, destination, self.artifacts
        )
        fixture_path = (
            destination
            / promote_paddlex_fixtures.PROCESSOR_FILES[
                verify_live_provider.PROCESSOR_STRUCTURE
            ]
        )
        fixture = json.loads(fixture_path.read_text(encoding="utf-8"))
        fixture["provenance"]["packageArtifacts"][
            verify_live_provider.PROVIDER_PACKAGE
        ]["sha256"] = "0" * 64
        fixture_path.write_bytes(promote_paddlex_fixtures._canonical_bytes(fixture))

        with self.assertRaisesRegex(
            promote_paddlex_fixtures.FixturePromotionFailure,
            "one coordinated package version and artifact SHA-256 set",
        ):
            promote_paddlex_fixtures.validate_fixture_set(self.root, destination)

    def test_validation_rejects_stale_model_lock(self) -> None:
        destination = self.root / "fixtures"
        promote_paddlex_fixtures.promote_fixture_set(
            self.root, self.captures, destination, self.artifacts
        )
        (self.root / "containers" / "paddleocr" / "model-provenance.lock.json").write_text(
            '{"schemaVersion":2}\n', encoding="utf-8"
        )

        with self.assertRaisesRegex(
            promote_paddlex_fixtures.FixturePromotionFailure, "model lock is stale"
        ):
            promote_paddlex_fixtures.validate_fixture_set(self.root, destination)


if __name__ == "__main__":
    unittest.main()

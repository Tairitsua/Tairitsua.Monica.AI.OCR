#!/usr/bin/env python3
"""Inspect local or pushed companion OCI images against the repository manifest."""

from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import re
import subprocess
import sys
from dataclasses import asdict, dataclass
from pathlib import Path


FULL_GIT_REVISION = re.compile(r"(?:[0-9a-fA-F]{40}|[0-9a-fA-F]{64})")
SHA256_DIGEST = re.compile(r"sha256:[0-9a-f]{64}")
RFC3339_TIMESTAMP = re.compile(
    r"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})"
)
IMAGE_MANIFEST_MEDIA_TYPES = {
    "application/vnd.docker.distribution.manifest.v2+json",
    "application/vnd.oci.image.manifest.v1+json",
}
IMAGE_INDEX_MEDIA_TYPES = {
    "application/vnd.docker.distribution.manifest.list.v2+json",
    "application/vnd.oci.image.index.v1+json",
}
IMAGE_CONFIG_MEDIA_TYPES = {
    "application/vnd.docker.container.image.v1+json",
    "application/vnd.oci.image.config.v1+json",
}
ATTESTATION_REFERENCE_TYPE = "attestation-manifest"
ATTESTATION_ARTIFACT_TYPE = "application/vnd.docker.attestation.manifest.v1+json"
SPDX_PREDICATE_TYPE = "https://spdx.dev/Document"
SLSA_PROVENANCE_PREDICATE_PREFIX = "https://slsa.dev/provenance/"


@dataclass(frozen=True)
class Finding:
    code: str
    message: str
    image: str


@dataclass(frozen=True)
class ImageIdentity:
    manifest_digest: str
    config_digest: str


@dataclass(frozen=True)
class RemoteTarget:
    repository: str
    bake_target: str
    tag_suffix: str
    platform: str

    def reference(self, version: str) -> str:
        return f"{self.repository}:{version}-{self.tag_suffix}"


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Inspect built OCI images declared by monica.manifest.json.")
    parser.add_argument("--root", required=True, type=Path, help="Repository root.")
    parser.add_argument(
        "--version",
        default=os.environ.get("RELEASE_VERSION"),
        help="Expected image version. Defaults to RELEASE_VERSION, then the manifest version.",
    )
    parser.add_argument(
        "--expected-revision",
        default=os.environ.get("EXPECTED_VCS_REF"),
        help="Expected full Git revision. Defaults to EXPECTED_VCS_REF.",
    )
    parser.add_argument(
        "--expected-created",
        default=os.environ.get("EXPECTED_BUILD_DATE"),
        help="Expected RFC 3339 creation timestamp. Defaults to EXPECTED_BUILD_DATE.",
    )
    parser.add_argument(
        "--target",
        action="append",
        default=[],
        dest="targets",
        help="Inspect only this manifest bake target. Repeat to select multiple targets.",
    )
    parser.add_argument(
        "--build-metadata",
        type=Path,
        help="Validate identities from this BuildKit Bake metadata file.",
    )
    parser.add_argument(
        "--remote",
        action="store_true",
        help="Verify pushed registry images instead of inspecting the local image store.",
    )
    parser.add_argument("--json", action="store_true", help="Emit machine-readable JSON.")
    return parser.parse_args()


def docker_inspect(reference: str) -> dict[str, object]:
    completed = subprocess.run(
        ["docker", "image", "inspect", reference],
        check=False,
        capture_output=True,
        text=True,
        timeout=60,
    )
    if completed.returncode != 0:
        detail = completed.stderr.strip() or completed.stdout.strip() or "unknown Docker error"
        raise ValueError(detail)
    payload = json.loads(completed.stdout)
    if not isinstance(payload, list) or len(payload) != 1 or not isinstance(payload[0], dict):
        raise ValueError("docker image inspect returned an unexpected payload.")
    return payload[0]


def imagetools_manifest(reference: str) -> dict[str, object]:
    completed = subprocess.run(
        [
            "docker",
            "buildx",
            "imagetools",
            "inspect",
            reference,
            "--format",
            "{{json .Manifest}}",
        ],
        check=False,
        capture_output=True,
        text=True,
        timeout=120,
    )
    if completed.returncode != 0:
        detail = completed.stderr.strip() or completed.stdout.strip() or "unknown Docker error"
        raise ValueError(detail)
    payload = json.loads(completed.stdout)
    if not isinstance(payload, dict):
        raise ValueError("docker buildx imagetools inspect returned an unexpected payload.")
    return payload


def require_sha256_digest(value: object, description: str) -> str:
    digest = str(value or "").strip()
    if SHA256_DIGEST.fullmatch(digest) is None:
        raise ValueError(f"{description} must be a full sha256 digest.")
    return digest


def _is_attestation_descriptor(descriptor: dict[str, object]) -> bool:
    annotations = descriptor.get("annotations")
    reference_type = (
        annotations.get("vnd.docker.reference.type")
        if isinstance(annotations, dict)
        else None
    )
    return (
        reference_type == ATTESTATION_REFERENCE_TYPE
        or descriptor.get("artifactType") == ATTESTATION_ARTIFACT_TYPE
    )


def _manifest_identity(manifest: dict[str, object], description: str) -> ImageIdentity:
    media_type = manifest.get("mediaType")
    if media_type not in IMAGE_MANIFEST_MEDIA_TYPES:
        raise ValueError(f"{description} must resolve to a supported image manifest.")
    manifest_digest = require_sha256_digest(
        manifest.get("digest"), f"{description} manifest digest"
    )
    config = manifest.get("config")
    if not isinstance(config, dict) or config.get("mediaType") not in IMAGE_CONFIG_MEDIA_TYPES:
        raise ValueError(f"{description} must reference a runnable image configuration.")
    config_digest = require_sha256_digest(
        config.get("digest"), f"{description} config digest"
    )
    return ImageIdentity(manifest_digest, config_digest)


def resolve_remote_identity(reference: str, platform: str) -> ImageIdentity:
    expected_os, expected_architecture = platform.split("/", 1)
    root = imagetools_manifest(reference)
    media_type = root.get("mediaType")
    if media_type in IMAGE_MANIFEST_MEDIA_TYPES:
        return _manifest_identity(root, reference)
    if media_type not in IMAGE_INDEX_MEDIA_TYPES:
        raise ValueError(f"{reference} must resolve to a supported image manifest or index.")

    descriptors = root.get("manifests")
    if not isinstance(descriptors, list):
        raise ValueError(f"{reference} image index must contain a manifests array.")
    runnable: list[dict[str, object]] = []
    for descriptor in descriptors:
        if not isinstance(descriptor, dict):
            raise ValueError(f"{reference} image index contains an invalid descriptor.")
        if _is_attestation_descriptor(descriptor):
            continue
        runnable.append(descriptor)

    if len(runnable) != 1:
        raise ValueError(
            f"{reference} must contain exactly one runnable manifest; found {len(runnable)}."
        )
    selected = runnable[0]
    selected_platform = selected.get("platform")
    if not isinstance(selected_platform, dict):
        raise ValueError(f"{reference} runnable manifest must declare its platform.")
    actual_os = selected_platform.get("os")
    actual_architecture = selected_platform.get("architecture")
    if actual_os != expected_os or actual_architecture != expected_architecture:
        raise ValueError(
            f"{reference} runnable platform must be '{platform}', "
            f"found '{actual_os}/{actual_architecture}'."
        )
    if selected.get("mediaType") not in IMAGE_MANIFEST_MEDIA_TYPES:
        raise ValueError(f"{reference} runnable descriptor must reference an image manifest.")

    selected_digest = require_sha256_digest(
        selected.get("digest"), f"{reference} runnable manifest digest"
    )
    child_reference = f"{reference.split('@', 1)[0]}@{selected_digest}"
    child = imagetools_manifest(child_reference)
    identity = _manifest_identity(child, child_reference)
    if identity.manifest_digest != selected_digest:
        raise ValueError(
            f"{reference} runnable descriptor digest does not match the resolved child manifest."
        )
    return identity


def resolve_remote_attestation_predicates(
    reference: str, runnable_manifest_digest: str
) -> frozenset[str]:
    """Resolve BuildKit attestations bound to one runnable registry manifest."""

    runnable_digest = require_sha256_digest(
        runnable_manifest_digest, f"{reference} runnable manifest digest"
    )
    root = imagetools_manifest(reference)
    if root.get("mediaType") not in IMAGE_INDEX_MEDIA_TYPES:
        raise ValueError(
            f"{reference} must resolve to an image index containing attestations."
        )
    descriptors = root.get("manifests")
    if not isinstance(descriptors, list):
        raise ValueError(f"{reference} image index must contain a manifests array.")

    attestation_descriptors: list[dict[str, object]] = []
    for descriptor in descriptors:
        if not isinstance(descriptor, dict):
            raise ValueError(f"{reference} image index contains an invalid descriptor.")
        if _is_attestation_descriptor(descriptor):
            attestation_descriptors.append(descriptor)
    if not attestation_descriptors:
        raise ValueError(f"{reference} does not contain a BuildKit attestation manifest.")

    predicates: set[str] = set()
    repository_reference = reference.split("@", 1)[0]
    for descriptor in attestation_descriptors:
        annotations = descriptor.get("annotations")
        if not isinstance(annotations, dict):
            raise ValueError(f"{reference} attestation descriptor lacks annotations.")
        bound_digest = require_sha256_digest(
            annotations.get("vnd.docker.reference.digest"),
            f"{reference} attestation subject digest",
        )
        if bound_digest != runnable_digest:
            raise ValueError(
                f"{reference} attestation is bound to '{bound_digest}', "
                f"not runnable manifest '{runnable_digest}'."
            )
        descriptor_digest = require_sha256_digest(
            descriptor.get("digest"), f"{reference} attestation manifest digest"
        )
        child_reference = f"{repository_reference}@{descriptor_digest}"
        child = imagetools_manifest(child_reference)
        if child.get("mediaType") not in IMAGE_MANIFEST_MEDIA_TYPES:
            raise ValueError(
                f"{child_reference} must resolve to an OCI or Docker image manifest."
            )
        resolved_digest = require_sha256_digest(
            child.get("digest"), f"{child_reference} resolved manifest digest"
        )
        if resolved_digest != descriptor_digest:
            raise ValueError(
                f"{reference} attestation descriptor digest does not match its manifest."
            )
        layers = child.get("layers")
        if not isinstance(layers, list) or not layers:
            raise ValueError(f"{child_reference} contains no attestation statements.")
        for layer in layers:
            if not isinstance(layer, dict):
                raise ValueError(f"{child_reference} contains an invalid layer descriptor.")
            layer_annotations = layer.get("annotations")
            predicate = (
                layer_annotations.get("in-toto.io/predicate-type")
                if isinstance(layer_annotations, dict)
                else None
            )
            if not isinstance(predicate, str) or not predicate:
                raise ValueError(
                    f"{child_reference} contains a statement without a predicate type."
                )
            predicates.add(predicate)

    if SPDX_PREDICATE_TYPE not in predicates:
        raise ValueError(f"{reference} does not contain the required SPDX SBOM attestation.")
    if not any(
        predicate.startswith(SLSA_PROVENANCE_PREDICATE_PREFIX)
        for predicate in predicates
    ):
        raise ValueError(f"{reference} does not contain the required SLSA provenance attestation.")
    return frozenset(predicates)


def load_build_identity(metadata: dict[str, object], bake_target: str) -> ImageIdentity:
    target = metadata.get(bake_target)
    if not isinstance(target, dict):
        raise ValueError(f"BuildKit metadata is missing target '{bake_target}'.")
    config_digest = require_sha256_digest(
        target.get("containerimage.config.digest"),
        f"BuildKit target '{bake_target}' config digest",
    )
    manifest_digest = require_sha256_digest(
        target.get("containerimage.digest"),
        f"BuildKit target '{bake_target}' manifest digest",
    )
    descriptor = target.get("containerimage.descriptor")
    if not isinstance(descriptor, dict):
        raise ValueError(f"BuildKit target '{bake_target}' descriptor is missing.")
    descriptor_digest = require_sha256_digest(
        descriptor.get("digest"),
        f"BuildKit target '{bake_target}' descriptor digest",
    )
    if descriptor_digest != manifest_digest:
        raise ValueError(
            f"BuildKit target '{bake_target}' descriptor and manifest digests differ."
        )
    return ImageIdentity(manifest_digest, config_digest)


def validate_revision(value: str | None) -> str:
    revision = (value or "").strip()
    if revision.casefold() in {"", "unknown", "unset", "none"}:
        raise ValueError("--expected-revision must identify the exact source revision.")
    if FULL_GIT_REVISION.fullmatch(revision) is None:
        raise ValueError("--expected-revision must be a full 40- or 64-character hexadecimal Git revision.")
    return revision


def validate_created(value: str | None) -> str:
    created = (value or "").strip()
    if created in {"", "1970-01-01T00:00:00Z"}:
        raise ValueError("--expected-created must identify the deterministic image creation time.")
    if RFC3339_TIMESTAMP.fullmatch(created) is None:
        raise ValueError("--expected-created must be a valid RFC 3339 timestamp.")
    try:
        parsed = dt.datetime.fromisoformat(created.replace("Z", "+00:00"))
    except ValueError as exc:
        raise ValueError("--expected-created must be a valid RFC 3339 timestamp.") from exc
    if parsed.tzinfo is None or parsed.utcoffset() is None:
        raise ValueError("--expected-created must include an RFC 3339 UTC offset.")
    return created


def validate(
    root: Path,
    *,
    version_override: str | None = None,
    expected_revision: str | None = None,
    expected_created: str | None = None,
    selected_targets: set[str] | None = None,
) -> list[Finding]:
    manifest = json.loads((root / "monica.manifest.json").read_text(encoding="utf-8-sig"))
    if not isinstance(manifest, dict) or manifest.get("schemaVersion") != 2:
        raise ValueError("monica.manifest.json must use schemaVersion 2.")
    version = version_override or manifest.get("version")
    repository_url = manifest.get("repositoryUrl")
    images = manifest.get("ociImages", [])
    if not isinstance(version, str) or not version.strip() or not isinstance(images, list):
        raise ValueError("Manifest version and ociImages are required.")
    revision = validate_revision(expected_revision)
    created = validate_created(expected_created)
    requested_targets = set(selected_targets or ())
    declared_targets: set[str] = set()

    findings: list[Finding] = []
    references: set[str] = set()
    for image in images:
        if not isinstance(image, dict):
            findings.append(Finding("MTI007", "Every OCI image declaration must be an object.", "monica.manifest.json"))
            continue
        repository = image.get("repository")
        companion = image.get("companionPackageId")
        targets = image.get("targets", [])
        if (
            not isinstance(repository, str)
            or not repository
            or not isinstance(companion, str)
            or not companion
            or not isinstance(targets, list)
            or not targets
        ):
            findings.append(
                Finding(
                    "MTI007",
                    "Every OCI image requires repository, companionPackageId, and a non-empty targets array.",
                    "monica.manifest.json",
                )
            )
            continue
        for target in targets:
            if not isinstance(target, dict):
                findings.append(Finding("MTI007", "Every OCI target must be an object.", repository))
                continue
            suffix = target.get("tagSuffix")
            accelerator = target.get("accelerator")
            platform = target.get("platform")
            bake_target = target.get("bakeTarget")
            if (
                not isinstance(suffix, str)
                or not suffix
                or accelerator not in {"cpu", "nvidia"}
                or platform not in {"linux/amd64", "linux/arm64"}
                or not isinstance(bake_target, str)
                or not bake_target
            ):
                findings.append(
                    Finding(
                        "MTI007",
                        "Every OCI target requires tagSuffix, a supported accelerator, and a supported platform.",
                        repository,
                    )
                )
                continue
            declared_targets.add(bake_target)
            if requested_targets and bake_target not in requested_targets:
                continue
            reference = f"{repository}:{version}-{suffix}"
            if reference.casefold() in references:
                findings.append(Finding("MTI007", "OCI target resolves to a duplicate image reference.", reference))
                continue
            references.add(reference.casefold())
            try:
                inspected = docker_inspect(reference)
            except (OSError, subprocess.SubprocessError, json.JSONDecodeError, ValueError) as exc:
                findings.append(Finding("MTI001", f"Image could not be inspected: {exc}", reference))
                continue
            config = inspected.get("Config", {})
            if not isinstance(config, dict):
                findings.append(Finding("MTI002", "Image Config is missing.", reference))
                continue
            expected_os, expected_architecture = platform.split("/", 1)
            actual_os = inspected.get("Os")
            actual_architecture = inspected.get("Architecture")
            if actual_os != expected_os or actual_architecture != expected_architecture:
                findings.append(
                    Finding(
                        "MTI008",
                        f"Image platform must be '{platform}', found '{actual_os}/{actual_architecture}'.",
                        reference,
                    )
                )
            user = str(config.get("User") or "").strip()
            if not user or user.casefold() in {"0", "root", "0:0", "root:root"}:
                findings.append(Finding("MTI003", "Runtime image must declare a non-root user.", reference))
            healthcheck = config.get("Healthcheck")
            if not isinstance(healthcheck, dict) or not healthcheck.get("Test"):
                findings.append(Finding("MTI004", "Runtime image must declare a health check.", reference))
            labels = config.get("Labels") or {}
            if not isinstance(labels, dict):
                labels = {}
            expected_labels = {
                "org.opencontainers.image.version": version,
                "org.opencontainers.image.revision": revision,
                "org.opencontainers.image.created": created,
                "io.monica.companion-package": companion,
                "io.monica.accelerator": accelerator,
                "io.monica.licenses.path": "/licenses",
            }
            if isinstance(repository_url, str):
                expected_labels["org.opencontainers.image.source"] = repository_url
            for name, expected in expected_labels.items():
                if labels.get(name) != expected:
                    findings.append(Finding("MTI005", f"Label '{name}' must be '{expected}'.", reference))
    unknown_targets = requested_targets - declared_targets
    if unknown_targets:
        unknown = ", ".join(sorted(unknown_targets))
        raise ValueError(f"Unknown manifest bake target(s): {unknown}.")
    return findings


def load_remote_targets(
    root: Path,
    *,
    version_override: str | None = None,
    selected_targets: set[str] | None = None,
) -> tuple[str, list[RemoteTarget]]:
    manifest = json.loads((root / "monica.manifest.json").read_text(encoding="utf-8-sig"))
    if not isinstance(manifest, dict) or manifest.get("schemaVersion") != 2:
        raise ValueError("monica.manifest.json must use schemaVersion 2.")
    version = version_override or manifest.get("version")
    images = manifest.get("ociImages")
    if not isinstance(version, str) or not version.strip() or not isinstance(images, list):
        raise ValueError("Manifest version and ociImages are required.")

    requested = set(selected_targets or ())
    declared: set[str] = set()
    references: set[str] = set()
    resolved: list[RemoteTarget] = []
    for image in images:
        if not isinstance(image, dict):
            raise ValueError("Every OCI image declaration must be an object.")
        repository = image.get("repository")
        targets = image.get("targets")
        if not isinstance(repository, str) or not repository or not isinstance(targets, list):
            raise ValueError("Every OCI image requires a repository and targets array.")
        for target in targets:
            if not isinstance(target, dict):
                raise ValueError("Every OCI target must be an object.")
            bake_target = target.get("bakeTarget")
            tag_suffix = target.get("tagSuffix")
            platform = target.get("platform")
            if (
                not isinstance(bake_target, str)
                or not bake_target
                or not isinstance(tag_suffix, str)
                or not tag_suffix
                or platform not in {"linux/amd64", "linux/arm64"}
            ):
                raise ValueError(
                    "Every OCI target requires bakeTarget, tagSuffix, and a supported platform."
                )
            if bake_target in declared:
                raise ValueError(f"Duplicate manifest bake target '{bake_target}'.")
            declared.add(bake_target)
            if requested and bake_target not in requested:
                continue
            resolved_target = RemoteTarget(repository, bake_target, tag_suffix, platform)
            reference = resolved_target.reference(version)
            if reference.casefold() in references:
                raise ValueError(f"Duplicate OCI image reference '{reference}'.")
            references.add(reference.casefold())
            resolved.append(resolved_target)

    unknown = requested - declared
    if unknown:
        raise ValueError(f"Unknown manifest bake target(s): {', '.join(sorted(unknown))}.")
    if not resolved:
        raise ValueError("No OCI image targets were selected for inspection.")
    return version, resolved


def load_build_metadata(path: Path) -> dict[str, object]:
    payload = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(payload, dict):
        raise ValueError("BuildKit Bake metadata must be a JSON object.")
    return payload


def validate_build_metadata(
    root: Path,
    metadata_path: Path,
    *,
    version_override: str | None = None,
    selected_targets: set[str] | None = None,
) -> None:
    _, targets = load_remote_targets(
        root,
        version_override=version_override,
        selected_targets=selected_targets,
    )
    metadata = load_build_metadata(metadata_path)
    for target in targets:
        load_build_identity(metadata, target.bake_target)


def validate_remote(
    root: Path,
    metadata_path: Path,
    *,
    version_override: str | None = None,
    selected_targets: set[str] | None = None,
) -> list[Finding]:
    version, targets = load_remote_targets(
        root,
        version_override=version_override,
        selected_targets=selected_targets,
    )
    metadata = load_build_metadata(metadata_path)
    findings: list[Finding] = []
    for target in targets:
        reference = target.reference(version)
        expected = load_build_identity(metadata, target.bake_target)
        try:
            actual = resolve_remote_identity(reference, target.platform)
        except (OSError, subprocess.SubprocessError, json.JSONDecodeError, ValueError) as exc:
            findings.append(
                Finding("MTI009", f"Registry image could not be resolved safely: {exc}", reference)
            )
            continue
        try:
            resolve_remote_attestation_predicates(reference, actual.manifest_digest)
        except (OSError, subprocess.SubprocessError, json.JSONDecodeError, ValueError) as exc:
            findings.append(
                Finding(
                    "MTI012",
                    f"Registry attestations could not be verified: {exc}",
                    reference,
                )
            )
        if actual.manifest_digest != expected.manifest_digest:
            findings.append(
                Finding(
                    "MTI010",
                    "Registry manifest digest does not match the tested BuildKit result: "
                    f"expected '{expected.manifest_digest}', found '{actual.manifest_digest}'.",
                    reference,
                )
            )
        if actual.config_digest != expected.config_digest:
            findings.append(
                Finding(
                    "MTI011",
                    "Registry config digest does not match the tested BuildKit result: "
                    f"expected '{expected.config_digest}', found '{actual.config_digest}'.",
                    reference,
                )
            )
    return findings


def main() -> int:
    args = parse_args()
    try:
        root = args.root.resolve()
        targets = set(args.targets)
        if args.remote and args.build_metadata is None:
            raise ValueError("--remote requires --build-metadata.")
        if args.build_metadata is not None:
            validate_build_metadata(
                root,
                args.build_metadata.resolve(),
                version_override=args.version,
                selected_targets=targets,
            )
        if args.remote:
            findings = validate_remote(
                root,
                args.build_metadata.resolve(),
                version_override=args.version,
                selected_targets=targets,
            )
        else:
            findings = validate(
                root,
                version_override=args.version,
                expected_revision=args.expected_revision,
                expected_created=args.expected_created,
                selected_targets=targets,
            )
    except (OSError, json.JSONDecodeError, ValueError) as exc:
        print(f"Image inspection failed: {exc}", file=sys.stderr)
        return 2
    if args.json:
        payload = {
            "status": "failed" if findings else "passed",
            "findings": [asdict(item) for item in findings],
        }
        print(json.dumps(payload, indent=2))
    elif findings:
        for finding in findings:
            print(f"[ERROR] {finding.code} {finding.image}: {finding.message}")
    else:
        location = "pushed" if args.remote else "local"
        print(f"[PASS] Inspected all declared {location} companion OCI images.")
    return 1 if findings else 0


if __name__ == "__main__":
    raise SystemExit(main())

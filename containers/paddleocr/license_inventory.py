"""Create a deterministic license inventory for Python distributions in an image."""

from __future__ import annotations

import argparse
import hashlib
import importlib.metadata
import json
import re
import shutil
from pathlib import Path, PurePosixPath


_SAFE_COMPONENT = re.compile(r"[^A-Za-z0-9._+-]+")


def _safe(value: str) -> str:
    normalized = _SAFE_COMPONENT.sub("-", value).strip(".-")
    if not normalized:
        raise ValueError("Package or license filename cannot be normalized safely")
    return normalized[:180]


def _sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        while chunk := stream.read(1024 * 1024):
            digest.update(chunk)
    return digest.hexdigest()


def collect(destination: Path, required: set[str]) -> None:
    destination.mkdir(parents=True, exist_ok=True)
    records: list[dict[str, object]] = []
    discovered: set[str] = set()
    incomplete: list[str] = []
    for distribution in sorted(
        importlib.metadata.distributions(),
        key=lambda item: (item.metadata.get("Name", "").casefold(), item.version),
    ):
        name = distribution.metadata.get("Name")
        if not name:
            continue
        canonical = re.sub(r"[-_.]+", "-", name).casefold()
        discovered.add(canonical)
        package_folder = destination / f"{_safe(name)}-{_safe(distribution.version)}"
        files: list[dict[str, object]] = []
        missing_files: list[str] = []
        for index, declared in enumerate(distribution.metadata.get_all("License-File") or []):
            relative = PurePosixPath(declared)
            if relative.is_absolute() or any(part in ("", ".", "..") for part in relative.parts):
                raise RuntimeError(f"Unsafe License-File metadata in {name}: {declared!r}")
            source = _locate_license_file(distribution, declared)
            if source is None:
                missing_files.append(declared)
                continue
            package_folder.mkdir(parents=True, exist_ok=True)
            target = package_folder / f"{index:02d}-{_safe(relative.name)}"
            shutil.copyfile(source, target)
            files.append(
                {
                    "declaredPath": declared,
                    "bundledPath": target.relative_to(destination).as_posix(),
                    "size": target.stat().st_size,
                    "sha256": _sha256(target),
                }
            )
        records.append(
            {
                "name": name,
                "version": distribution.version,
                "licenseExpression": distribution.metadata.get("License-Expression"),
                "legacyLicense": distribution.metadata.get("License"),
                "licenseFiles": files,
                "missingDeclaredLicenseFiles": missing_files,
            }
        )
        if missing_files:
            incomplete.append(f"{name} {distribution.version}: {', '.join(missing_files)}")

    missing = sorted(required - discovered)
    if missing:
        raise RuntimeError(f"Required Python distributions are missing: {missing}")
    if incomplete:
        raise RuntimeError(
            "Python distributions declare license files that could not be bundled: "
            + "; ".join(incomplete)
        )
    (destination / "python-distributions.json").write_text(
        json.dumps(
            {"schemaVersion": 1, "distributions": records},
            ensure_ascii=False,
            indent=2,
            sort_keys=True,
        )
        + "\n",
        encoding="utf-8",
    )


def _locate_license_file(
    distribution: importlib.metadata.Distribution, declared: str
) -> Path | None:
    normalized_declared = PurePosixPath(declared)
    entries = tuple(
        (PurePosixPath(str(entry)), entry)
        for entry in distribution.files or ()
    )

    def is_owned_metadata_path(entry: PurePosixPath, relative: PurePosixPath) -> bool:
        return (
            len(entry.parts) > 1
            and entry.parts[0].casefold().endswith(".dist-info")
            and PurePosixPath(*entry.parts[1:]) == relative
        )

    tiers = (
        (
            "PEP 639 license directory",
            lambda entry: is_owned_metadata_path(
                entry,
                PurePosixPath("licenses") / normalized_declared,
            ),
        ),
        (
            "legacy distribution metadata directory",
            lambda entry: is_owned_metadata_path(entry, normalized_declared),
        ),
        (
            "declared wheel path",
            lambda entry: entry == normalized_declared,
        ),
    )
    for tier_name, matches in tiers:
        candidates = sorted(
            {
                candidate
                for normalized, entry in entries
                if matches(normalized)
                and (candidate := Path(distribution.locate_file(entry)).resolve()).is_file()
                and candidate.stat().st_size > 0
            }
        )
        if len(candidates) > 1:
            name = distribution.metadata.get("Name", "<unknown>")
            rendered = ", ".join(str(path) for path in candidates)
            raise RuntimeError(
                f"Ambiguous License-File metadata in {name} for {declared!r} "
                f"at the {tier_name} tier: {rendered}"
            )
        if candidates:
            return candidates[0]
    return None


def _main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--destination", required=True, type=Path)
    parser.add_argument("--require", action="append", default=[])
    arguments = parser.parse_args()
    required = {
        re.sub(r"[-_.]+", "-", value).casefold() for value in arguments.require
    }
    collect(arguments.destination, required)
    return 0


if __name__ == "__main__":
    raise SystemExit(_main())

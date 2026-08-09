from __future__ import annotations

import unittest

from scripts import validate_repository


class RepositoryValidationTests(unittest.TestCase):
    def test_manifest_dependency_version_accepts_three_part_semver(self) -> None:
        self.assertTrue(validate_repository.is_valid_semver("1.0.0-rc.12"))

    def test_manifest_dependency_version_rejects_ranges_and_invalid_semver(self) -> None:
        for value in (
            "[1.0.0-rc.12]",
            "[1.0.0-rc.12, )",
            "[1.0.0-rc.12, 1.0.0-rc.12]",
            "1.0-rc.12",
        ):
            with self.subTest(value=value):
                self.assertFalse(validate_repository.is_valid_semver(value))


if __name__ == "__main__":
    unittest.main()

from __future__ import annotations

import unittest

from scripts import validate_repository


class RepositoryValidationTests(unittest.TestCase):
    def test_exact_dependency_version_accepts_exact_semver_range(self) -> None:
        self.assertEqual(
            validate_repository.exact_dependency_version("[1.0.0-rc.6]"),
            "1.0.0-rc.6",
        )

    def test_exact_dependency_version_rejects_non_exact_or_invalid_ranges(self) -> None:
        for value in (
            "1.0.0-rc.6",
            "[1.0.0-rc.6, )",
            "[1.0.0-rc.6, 1.0.0-rc.6]",
            "[1.0-rc.6]",
        ):
            with self.subTest(value=value):
                self.assertIsNone(validate_repository.exact_dependency_version(value))


if __name__ == "__main__":
    unittest.main()

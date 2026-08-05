from __future__ import annotations

import json
from pathlib import Path
import unittest


ROOT = Path(__file__).resolve().parents[2]
UI_ROOT = ROOT / "src" / "Tairitsua.Monica.AI.OCR.UI"


def _read(relative_path: str) -> str:
    return (UI_ROOT / relative_path).read_text(encoding="utf-8")


class OcrUiLayoutContractTests(unittest.TestCase):
    def test_bridge_uses_a_compact_shell_identity(self) -> None:
        program = (ROOT / "samples" / "Tairitsua.Monica.AI.OCR.Bridge" / "Program.cs").read_text(
            encoding="utf-8"
        )

        self.assertIn("monica.ConfigureApplication", program)
        self.assertIn('options.AppId = "monica-ocr"', program)
        self.assertIn('options.AppName = "Monica OCR"', program)

    def test_variable_card_grids_use_intrinsic_responsive_tracks(self) -> None:
        page = _read("Pages/UIOcrPage.razor.css")
        settings = _read("UIOcr/Components/OcrProcessorSettings.razor.css")
        execution = _read("UIOcr/Components/OcrExecutionPanel.razor.css")
        results = _read("UIOcr/Components/OcrResultExplorer.razor.css")

        self.assertIn(
            "repeat(auto-fit, minmax(min(100%, 23rem), 1fr))",
            page,
        )
        self.assertIn(
            "repeat(auto-fit, minmax(min(100%, 12rem), 1fr))",
            settings,
        )
        self.assertIn(
            "repeat(auto-fit, minmax(min(100%, 11rem), 1fr))",
            execution,
        )
        self.assertIn(
            "repeat(auto-fit, minmax(min(100%, 8rem), 1fr))",
            results,
        )
        self.assertIn("max-height: min(34vh, 28rem)", results)
        self.assertNotIn("repeat(4,", results)

    def test_same_row_setup_and_review_surfaces_stretch_without_fixed_heights(self) -> None:
        page = _read("Pages/UIOcrPage.razor.css")
        canvas = _read("UIOcr/Components/OcrDocumentCanvas.razor.css")
        document_input = _read("UIOcr/Components/OcrDocumentInput.razor.css")
        results = _read("UIOcr/Components/OcrResultExplorer.razor.css")

        self.assertEqual(2, page.count("align-items: stretch"))
        self.assertIn(".ocr-page__setup ::deep > *", page)
        self.assertIn("@media (min-width: 761px) and (max-width: 1200px)", page)
        self.assertIn("grid-column: 1 / -1", page)
        self.assertIn("display: grid", page)
        self.assertIn("align-content: start", document_input)
        self.assertIn("align-content: start", results)
        self.assertIn("width: auto", canvas)
        self.assertIn("height: auto", canvas)
        self.assertNotIn("\n  height: min(70vh, 58rem)", canvas)
        self.assertNotIn("min-height: 22rem;\n  max-height", canvas)

    def test_result_cards_activate_geometry_aware_review_and_hide_quadrilaterals(self) -> None:
        component = _read("UIOcr/Components/OcrResultElement.razor")

        self.assertEqual(2, component.count("State.Review.ActivateFromResults"))
        self.assertNotIn("State.Review.TogglePin", component)
        self.assertIn("HasNonStandardGeometry(element)", component)
        self.assertIn(
            "element.Polygon.Points.Count != StandardPolygonVertexCount",
            component,
        )
        self.assertIn('L["Results:NonStandardGeometry"', component)
        self.assertNotIn('L["Results:Vertices"', component)
        self.assertNotIn('<footer class="ocr-element__geometry">', component)

    def test_nonstandard_geometry_diagnostic_is_localized_in_every_catalog(self) -> None:
        for locale in ("en-US", "zh-CN"):
            catalog = json.loads(
                _read(f"Localization/OcrUIResource/{locale}.json")
            )
            results = catalog["Results"]

            self.assertIn("NonStandardGeometry", results)
            self.assertNotIn("Vertices", results)
            self.assertIn("{0}", results["NonStandardGeometry"])


if __name__ == "__main__":
    unittest.main()

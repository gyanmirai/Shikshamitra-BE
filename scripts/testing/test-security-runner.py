"""Check coverage enforcement with synthetic VSTest output."""

from io import BytesIO
from pathlib import Path
import runpy
import unittest
import xml.etree.ElementTree as ET


runner = runpy.run_path(str(Path(__file__).with_name("run-security-tests.py")))


def report(outcomes):
    root = ET.Element("TestRun", xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010")
    definitions = ET.SubElement(root, "TestDefinitions")
    results = ET.SubElement(root, "Results")
    for index, (name, outcome) in enumerate(outcomes):
        identifier = str(index)
        definition = ET.SubElement(definitions, "UnitTest", id=identifier)
        ET.SubElement(definition, "TestMethod", className="School.AccessTests, Tests", name=name)
        ET.SubElement(results, "UnitTestResult", testId=identifier,
                      testName="Display name mentions Revoke", outcome=outcome)
    return BytesIO(ET.tostring(root))


class CoverageTests(unittest.TestCase):
    def test_check_every_filter(self):
        names = runner["required_names"]("FullyQualifiedName~AccessTests.Verify|FullyQualifiedName~.Revoke")
        check = runner["check_results"]
        passed = [("Verify", "Passed"), ("Revoke", "Passed")]
        check(report(passed), names)
        for rows in ([], passed[:1], passed[:1] * 2, passed + [("Verify", "NotExecuted")],
                     passed + [("Revoke", "Failed")]):
            with self.subTest(rows=rows), self.assertRaises(ValueError):
                check(report(rows), names)

    def test_unsupported_filters_fail(self):
        for expression in ("", "FullyQualifiedName~", "Name~Verify", "FullyQualifiedName~Verify|"):
            with self.subTest(expression=expression), self.assertRaises(ValueError):
                runner["required_names"](expression)


if __name__ == "__main__":
    unittest.main()

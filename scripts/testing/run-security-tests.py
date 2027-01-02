"""Execute a Release security suite and require passing results for each VSTest filter."""

import argparse
import os
from pathlib import Path
import re
import subprocess
import tempfile
import xml.etree.ElementTree as ET


def required_names(expression):
    names = []
    for clause in expression.split("|"):
        match = re.fullmatch(r"FullyQualifiedName~([A-Za-z0-9_.]+)", clause)
        if not match:
            raise ValueError(f"Unsupported security test selector: {clause}")
        names.append(match[1].casefold())
    return names


def check_results(path, names):
    tree = ET.parse(path)
    methods = {}
    for definition in tree.findall(".//{*}UnitTest"):
        method = definition.find("{*}TestMethod")
        if method is not None:
            methods[definition.attrib["id"]] = (
                method.attrib["className"].split(",")[0] + "." + method.attrib["name"]
            ).casefold()
    results = tree.findall(".//{*}UnitTestResult")
    passed = set()
    for result in results:
        if result.get("outcome") != "Passed":
            raise ValueError("A security test failed, was skipped or did not finish.")
        passed.add(methods[result.attrib["testId"]])
    missing = [name for name in names if not any(name in method for method in passed)]
    if missing:
        raise ValueError("Missing security test coverage: " + ", ".join(missing))
    print(f"{len(results)} passed cases covered {len(names)} required selectors.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project")
    parser.add_argument("--filter", required=True)
    parser.add_argument("--report", choices=["application", "http"])
    args = parser.parse_args()
    names = required_names(args.filter)
    runner_temp = os.environ.get("RUNNER_TEMP")
    with tempfile.TemporaryDirectory(dir=runner_temp) as work:
        report = Path(work) / "security.trx"
        subprocess.run([
            "dotnet", "test", args.project, "-c", "Release", "--no-build",
            "--results-directory", work, "--logger", "trx;LogFileName=security.trx",
            "--filter", args.filter, "--", "RunConfiguration.TreatNoTestsAsError=true",
        ], check=True)
        check_results(report, names)
        if args.report:
            destination = Path(os.environ["RUNNER_TEMP"]) / "student-report-tests"
            destination.mkdir(exist_ok=True)
            report.replace(destination / (args.report + ".trx"))


if __name__ == "__main__":
    main()

#!/usr/bin/env python3
"""Generate the FitnessApp dependency inventory from its package managers and tracked declarations."""

import argparse
import json
import os
import re
import shutil
import subprocess
import tarfile
from datetime import datetime
from pathlib import Path
from tempfile import NamedTemporaryFile, TemporaryDirectory
from zoneinfo import ZoneInfo


def run(command, source, allowed=(0,)):
    process = subprocess.run(command, cwd=source, capture_output=True, text=True, timeout=300)
    if process.returncode not in allowed:
        raise RuntimeError(f"{command[0]} {command[1]} exited with code {process.returncode}.")
    return process.stdout


def nuget(source, *flags):
    command = ["dotnet", "package", "list", "--project", "FitnessApp.slnx", "--format", "json", "--output-version", "1"]
    result = run([*command, *flags], source)
    if re.search(r"\bNU(?:1301|1900|1905)\b", result):
        raise RuntimeError("The NuGet dependency data is incomplete.")
    return json.loads(result)["projects"]


def nuget_versions(projects):
    for project in projects:
        name = Path(project["path"]).stem
        for framework in project.get("frameworks", []):
            for kind in ("topLevelPackages", "transitivePackages"):
                for package in framework.get(kind, []):
                    yield name, kind, package


def npm_versions(source):
    node = shutil.which("node")
    npm = shutil.which("npm")
    if not npm and node:
        npm = str(Path(node).resolve().with_name("npm"))
    browser = source / "tests/FitnessApp.BrowserTests"
    lock = json.loads((browser / "package-lock.json").read_text())["packages"]
    direct = set(lock[""].get("dependencies", {})) | set(lock[""].get("devDependencies", {}))
    audit = json.loads(run([npm, "audit", "--json"], browser, allowed=(0, 1)))
    risks = audit["vulnerabilities"]
    for path, package in sorted(lock.items()):
        if not path:
            continue
        package_name = package.get("name", path.rsplit("node_modules/", 1)[-1])
        available = "–"
        if package_name in direct:
            available = json.loads(run([npm, "view", package_name, "version", "--json"], browser))
        risk = risks.get(package_name, {})
        yield package_name, package["version"], available, risk.get("severity", "–")


def build_report(source, revision, dirty=False):
    installed_projects = nuget(source, "--include-transitive")
    updated_projects = nuget(source, "--outdated")
    audited_projects = nuget(source, "--vulnerable", "--include-transitive")
    expected_projects = {project["path"] for project in installed_projects}
    if not expected_projects or any({project["path"] for project in data} != expected_projects
                                    for data in (updated_projects, audited_projects)):
        raise RuntimeError("The NuGet dependency reports cover different projects.")
    installed = list(nuget_versions(installed_projects))
    updates = {(project, package["id"]): package["latestVersion"]
               for project, _, package in nuget_versions(updated_projects)}
    advisories = {(project, package["id"]): package["vulnerabilities"]
                  for project, _, package in nuget_versions(audited_projects)}
    npm = list(npm_versions(source))
    today = datetime.now(ZoneInfo("Europe/Copenhagen")).strftime("%Y-%m-%d %H:%M")
    lines = ["# Fitness App – pakker og versioner", "", f"Genereret {today} dansk tid fra `{revision}`."
             + (" Denne oversigt medtager lokale filændringer." if dirty else ""), "",
             "Kolonnen **Nyere** viser tilgængelige opdateringer for direkte pakker. "
             "Kolonnen **Sikkerhed** viser kendte fund for den valgte version. "
             "En nyere version kan kræve en almindelig kompatibilitetskontrol.", "", "## Pakker med sikkerhedsfund", ""]
    vulnerable = {(package["id"], package["resolvedVersion"], item["severity"], item["advisoryurl"])
                  for project, _, package in installed for item in advisories.get((project, package["id"]), [])}
    npm_vulnerable = [(name, current, severity) for name, current, _, severity in npm if severity != "–"]
    if vulnerable or npm_vulnerable:
        lines.extend(f"- NuGet · `{name}` {version} · [{severity}]({url})"
                     for name, version, severity, url in sorted(vulnerable))
        lines.extend(f"- npm · `{name}` {current} · {severity}" for name, current, severity in npm_vulnerable)
    else:
        lines.append("NuGet og npm rapporterede ingen kendte sårbarheder.")
    lines.extend(["", "## NuGet", "", "| Projekt | Pakke | Version | Direkte | Nyere | Sikkerhed |",
                  "| --- | --- | --- | --- | --- | --- |"])
    for project, kind, package in sorted(installed, key=lambda value: (value[0], value[1], value[2]["id"].lower())):
        name = package["id"]
        is_direct = kind == "topLevelPackages"
        references = advisories.get((project, name), [])
        risks = ", ".join(f"[{item['severity']}]({item['advisoryurl']})" for item in references) or "–"
        lines.append(f"| {project} | `{name}` | {package['resolvedVersion']} | {'Ja' if is_direct else '–'} | "
                     f"{updates.get((project, name), '–')} | {risks} |")
    lines.extend(["", "## npm", "", "| Pakke | Version | Seneste direkte version | Sikkerhed |",
                  "| --- | --- | --- | --- |"])
    lines.extend(f"| `{name}` | {current} | {available} | {risk} |"
                 for name, current, available, risk in npm)
    lines.extend(["", "## Images og værktøjer", "", "| Kilde | Deklarerede versioner |", "| --- | --- |"])
    docker_bases = re.findall(r"^FROM\s+(\S+)", (source / "Dockerfile").read_text(), re.M)
    images = re.findall(r"^\s*image:\s*(\S+)", (source / "monitoring/compose.yaml").read_text(), re.M)
    tools = json.loads((source / "dotnet-tools.json").read_text())["tools"]
    sdk = json.loads((source / "global.json").read_text())["sdk"]
    actions = {match for workflow in (source / ".github/workflows").glob("*.yml")
               for match in re.findall(r"^\s*uses:\s*(\S+@\S+)", workflow.read_text(), re.M)}
    entries = {
        ".NET SDK": [f"{sdk['version']} ({sdk['rollForward']})"],
        ".NET-værktøjer": [f"{tool} {definition['version']}" for tool, definition in sorted(tools.items())],
        "FitnessApp-image": docker_bases,
        "Overvågning": images,
        "GitHub Actions": sorted(actions),
    }
    lines.extend(f"| {label} | " + ", ".join(f"`{value}`" for value in values) + " |"
                 for label, values in entries.items())
    return "\n".join([*lines, "", "OS-pakker og fund i byggede images fremgår af Trivy-scanningen. "
                      "Et flydende image-tag kan pege på en ny udgave uden ændring i denne fil.", ""])


def publish(output, content):
    output.parent.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(mode="w", encoding="utf-8", dir=output.parent, delete=False) as pending:
        pending.write(content)
    os.replace(pending.name, output)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument("--archive", action="store_true", help="Read a clean snapshot of the source checkout's HEAD.")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    source = args.source.resolve()
    revision = run(["git", "rev-parse", "--short=12", "HEAD"], source).strip()
    if args.archive:
        with TemporaryDirectory(prefix="fitness-dependencies-") as temporary:
            path = Path(temporary)
            archive = path / "repo.tar"
            run(["git", "archive", "--output", str(archive), revision], source)
            with tarfile.open(archive) as snapshot:
                snapshot.extractall(path, filter="data")
            report = build_report(path, revision)
    else:
        dirty = bool(run(["git", "status", "--porcelain"], source).strip())
        report = build_report(source, revision, dirty)
    publish(args.output, report)
    print("Dependency inventory generated.")


if __name__ == "__main__":
    main()

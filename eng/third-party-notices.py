#!/usr/bin/env python3
"""Generates (or checks) THIRD-PARTY-NOTICES.md for the packages the gateway ships.

Source of truth: obj/project.assets.json of the web project after `dotnet restore` (every NuGet package that
contributes runtime, native or resource assets to the published output, transitive ones included) and the license
metadata in each package's .nuspec in the local NuGet cache. Usage:

    python3 eng/third-party-notices.py            # rewrite THIRD-PARTY-NOTICES.md
    python3 eng/third-party-notices.py --check    # exit 1 when the committed file is out of date
"""
import json
import os
import pathlib
import re
import sys
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parent.parent
ASSETS = ROOT / "src/TheSqlODataMcp.Web/obj/project.assets.json"
OUTPUT = ROOT / "THIRD-PARTY-NOTICES.md"
NUGET = pathlib.Path(os.environ["NUGET_PACKAGES"]) if os.environ.get("NUGET_PACKAGES") else pathlib.Path.home() / ".nuget/packages"

# Components that are not NuGet packages or whose package metadata does not carry the real terms.
EXTRA = [
    ("SQLite", "Public domain", "https://www.sqlite.org/copyright.html",
     "The SQLite database engine is in the public domain. It reaches the gateway through SQLitePCLRaw "
     "(`SQLitePCLRaw.lib.e_sqlite3`, Apache-2.0)."),
    (".NET runtime and ASP.NET Core shared framework", "MIT", "https://github.com/dotnet/runtime/blob/main/LICENSE.TXT",
     "Self-contained artifacts bundle the .NET and ASP.NET Core runtimes; their own third-party notices are in the "
     "`THIRD-PARTY-NOTICES.TXT` of the `Microsoft.NETCore.App.Runtime` and `Microsoft.AspNetCore.App.Runtime` packages "
     "and are shipped next to this file as `DOTNET-RUNTIME-THIRD-PARTY-NOTICES.TXT` and "
     "`ASPNETCORE-RUNTIME-THIRD-PARTY-NOTICES.TXT` in the release archives."),
]


APPENDIX = {}


def shipped_packages():
    assets = json.loads(ASSETS.read_text(encoding="utf-8"))
    found = {}
    for target in assets["targets"].values():
        for key, value in target.items():
            if value.get("type") != "package":
                continue
            if not any(kind in value for kind in ("runtime", "native", "runtimeTargets", "resource")):
                continue
            name, version = key.split("/")
            found[(name.lower(), version)] = (name, version)
    return sorted(found.values(), key=lambda item: (item[0].lower(), item[1]))


def metadata(name, version):
    nuspec = NUGET / name.lower() / version / f"{name.lower()}.nuspec"
    if not nuspec.exists():
        return ("UNKNOWN", "", "")
    root = ET.parse(nuspec).getroot()
    ns = {"n": root.tag.split("}")[0].strip("{")}
    meta = root.find("n:metadata", ns)

    def text(tag):
        element = meta.find(f"n:{tag}", ns)
        return (element.text or "").strip() if element is not None else ""

    license_element = meta.find("n:license", ns)
    if license_element is not None and license_element.get("type") == "expression":
        license_text = (license_element.text or "").strip()
    elif license_element is not None:
        file_name = (license_element.text or "").strip()
        license_file = nuspec.parent / file_name
        license_text = f"license file {file_name}"
        if license_file.exists():
            APPENDIX[f"{name} {version}"] = license_file.read_text(encoding="utf-8", errors="replace").strip()
            license_text = f"license file of the package, reproduced in appendix A ({name})"
    elif text("licenseUrl"):
        license_text = text("licenseUrl")
    else:
        license_text = "UNKNOWN"
    url = text("projectUrl") or text("repository")
    repository = meta.find("n:repository", ns)
    if not url and repository is not None:
        url = repository.get("url", "")
    return (license_text, url, text("copyright"))


def render():
    lines = [
        "# Third-party notices",
        "",
        "thesqlodatamcp is licensed under the [Apache License 2.0](LICENSE). The release archives and container image also",
        "contain the third-party components below, each under its own license. The list is generated from the resolved",
        "NuGet graph by `eng/third-party-notices.py`; a stale file fails `eng/verify-third-party-notices.sh`. The copyright column",
        "is the line the package declares in its metadata (empty when it declares none); license terms are the SPDX license",
        "named in each row, with the full text of packages that ship their own license file in appendix A.",
        "",
        "## Components that are not NuGet packages",
        "",
    ]
    for name, license_text, url, note in EXTRA:
        lines += [f"- **{name}** — {license_text} — <{url}>. {note}"]
    lines += ["", "## NuGet packages shipped in the published output", "",
              "| Package | Version | License | Copyright | Project |", "| --- | --- | --- | --- | --- |"]
    unknown = []
    for name, version in shipped_packages():
        license_text, url, copyright_line = metadata(name, version)
        if license_text == "UNKNOWN":
            unknown.append(f"{name} {version}")
        link = f"<{url}>" if url else ""
        copyright_cell = " ".join(copyright_line.split()).replace("|", "/")
        lines.append(f"| {name} | {version} | {license_text} | {copyright_cell} | {link} |")
    lines.append("")
    if APPENDIX:
        lines += ["## Appendix A: license texts shipped inside packages", "",
                  "These packages carry their terms as a license file rather than an SPDX expression. The texts are",
                  "reproduced unmodified; the owner reviews them before each release.", ""]
        for package, text in sorted(APPENDIX.items()):
            lines += [f"### {package}", "", "```text", text, "```", ""]
    return "\n".join(lines), unknown


def main():
    if not ASSETS.exists():
        print("run `dotnet restore thesqlodatamcp.slnx` first", file=sys.stderr)
        return 2
    content, unknown = render()
    if unknown:
        print("packages without license metadata: " + ", ".join(unknown), file=sys.stderr)
        return 3
    if "--check" in sys.argv:
        current = OUTPUT.read_text(encoding="utf-8") if OUTPUT.exists() else ""
        if re.sub(r"\s+$", "", current) != re.sub(r"\s+$", "", content):
            print("THIRD-PARTY-NOTICES.md is out of date; run python3 eng/third-party-notices.py", file=sys.stderr)
            return 1
        print("THIRD-PARTY-NOTICES.md is current")
        return 0
    OUTPUT.write_text(content, encoding="utf-8")
    print(f"wrote {OUTPUT.relative_to(ROOT)} ({content.count(chr(10))} lines)")
    return 0


sys.exit(main())

#!/usr/bin/env python3
"""Generate the canonical ShouTech repository inventory and explicit path graph."""
from __future__ import annotations
import hashlib, json, re, subprocess
from collections import defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "docs" / "FILE_INDEX.md"
GRAPH = ROOT / "docs" / "FILE_DEPENDENCIES.json"
SKIP = {".git", ".vs", ".idea", ".cache", ".venv", "venv", "bin", "obj", "dist", "publish",
        "artifacts", "coverage", "TestResults", "__pycache__", ".pytest_cache", ".mypy_cache",
        ".ruff_cache", ".tox", "node_modules", "packages"}
GENERATED_INDEX_OUTPUTS = {"docs/FILE_INDEX.md", "docs/FILE_DEPENDENCIES.json"}
GENERATED_REPORTS = {
    "docs/FILE_INDEX.md",
    "docs/FILE_DEPENDENCIES.json",
    "docs/FILE_SEMANTIC_DEPENDENCIES.json",
    "docs/FILE_IMPACT_REPORT.md",
}
PURPOSE = {
    ".github": "CI workflows and repository automation",
    "app": "Desktop presentation layer and user interaction",
    "app/Localization": "Runtime localization and language selection",
    "app/Reporting": "Report presentation and document output",
    "app/Resources": "Localized resources, templates, icons and error catalogs",
    "app/Services": "Desktop-facing application service adapters",
    "app/Themes": "Shared WPF styles, templates and visual themes",
    "app/ViewModels": "Presentation state and view models",
    "app/Views": "WPF windows, pages and module views",
    "build": "Developer solution and build orchestration",
    "cfg": "Non-secret deployment and application defaults",
    "dba": "Canonical database definitions and forward-only migrations",
    "docs": "Architecture, engineering, product and user documentation",
    "sec": "Native security and licensing components",
    "src/Dom": "Business entities, value objects, enums and domain contracts",
    "src/App": "Application use cases and orchestration contracts",
    "src/Infra": "Database providers and infrastructure adapters",
    "src": "Layered domain, application and infrastructure libraries",
    "svc": "Independent Windows background worker",
    "tests": "Automated regression, contract and integration tests",
    "tools": "Developer tooling, migration runner and verification harnesses",
}
EXTENSION_ROLE = {
    ".cs": "C# source; inspect declarations and callers for semantic impact",
    ".xaml": "WPF UI or resource markup", ".csproj": ".NET project/build configuration",
    ".sln": ".NET solution definition", ".sql": "Database schema or migration SQL",
    ".json": "Structured configuration, localization, or data",
    ".yml": "Automation workflow or YAML configuration", ".yaml": "Automation workflow or YAML configuration",
    ".md": "Engineering or product documentation", ".py": "Developer automation or verification script",
    ".cpp": "Native C++ implementation or test", ".h": "Native C/C++ interface",
    ".hpp": "Native C/C++ interface", ".xml": "Structured application/build metadata",
    ".props": "MSBuild shared properties", ".targets": "MSBuild shared targets",
    ".resx": ".NET resources", ".shc": "ShouTech packaged chart/template data",
}
PATH_RE = re.compile(r'(?<![A-Za-z0-9_.-])(?:\.{0,2}/)?(?:[A-Za-z0-9_.@+-]+/)+[A-Za-z0-9_.@+-]+(?:\.[A-Za-z0-9_.+-]+)?')

def git(*args: str) -> bytes:
    return subprocess.check_output(["git", "-C", str(ROOT), *args], stderr=subprocess.STDOUT)

def tracked_files() -> list[str]:
    try:
        raw = git("ls-files", "-z").decode("utf-8")
    except (OSError, subprocess.CalledProcessError, UnicodeDecodeError) as exc:
        raise SystemExit("Unable to enumerate tracked repository files with Git") from exc
    # Never hash an index file into the index itself: that creates a recursive
    # checksum/size change every time the generated inventory is committed.
    return [
        p for p in raw.split("\0")
        if p and p not in GENERATED_INDEX_OUTPUTS
        and not any(part in SKIP for part in Path(p).parts)
    ]

def blob_ids() -> dict[str, str]:
    result = {}
    for entry in git("ls-files", "-s", "-z").decode("utf-8").split("\0"):
        if not entry:
            continue
        metadata, path = entry.split("\t", 1)
        result[path] = metadata.split()[1]
    return result

def validate_layout(files: list[str]) -> None:
    tracked = set(files)
    required = ("ShouTech.ERP.csproj", "App.xaml", "App.xaml.cs")
    missing = [p for p in required if p not in tracked or not (ROOT / p).is_file()]
    if missing:
        raise SystemExit("Canonical application/solution entry-point files are missing: " + ", ".join(missing))
    root_projects = sorted(p for p in tracked if "/" not in p and p.endswith(".csproj"))
    if root_projects != ["ShouTech.ERP.csproj"]:
        raise SystemExit("Expected only ShouTech.ERP.csproj at repository root; found: " + (", ".join(root_projects) or "(none)"))
    app_defs = sorted(p for p in tracked if Path(p).name == "App.xaml")
    if app_defs != ["App.xaml"]:
        raise SystemExit("Expected exactly one WPF application definition at App.xaml; found: " + (", ".join(app_defs) or "(none)"))
    forbidden = ("ShouTech.ERP.Com", "cod", "src/Domain", "src/ShouTech.Domain")
    present = [p for p in forbidden if p in tracked or any(f.startswith(p + "/") for f in tracked)]
    if present:
        raise SystemExit("Legacy repository wrappers must not be reintroduced: " + ", ".join(present))

def purpose_for(path: str) -> str:
    matches = [(prefix, desc) for prefix, desc in PURPOSE.items() if path == prefix or path.startswith(prefix + "/")]
    return max(matches, key=lambda item: len(item[0]))[1] if matches else "Repository root and build metadata"

def file_role(path: str) -> str:
    suffix = Path(path).suffix.lower()
    role = EXTENSION_ROLE.get(suffix, "Repository asset; inspect owning module documentation")
    if path.endswith("Tests.cs") or "/tests/" in path.lower():
        return "Automated test coverage; " + role
    return role

def describe_file(path: str, text: str | None) -> str:
    if text is None:
        return file_role(path)
    if path.endswith(".cs"):
        summaries = re.findall(r"<summary>\s*(.*?)\s*</summary>", text, re.S)
        for summary in summaries:
            clean = re.sub(r"///?\s?", "", summary)
            clean = re.sub(r"<[^>]+>", " ", clean)
            clean = " ".join(clean.split())
            if clean:
                return clean[:240]
        symbols = re.findall(
            r"\b(?:public|internal|protected)\s+(?:(?:static|abstract|sealed|partial|readonly)\s+)*(?:class|interface|enum|struct|record)\s+(\w+)",
            text,
        )
        if symbols:
            unique = list(dict.fromkeys(symbols))[:4]
            return "Declares " + ", ".join(unique) + (" and related implementation members" if len(symbols) > 4 else "")
        return "C# implementation; no XML summary or top-level type declaration detected"
    if path.endswith(".py"):
        match = re.search(r'^[rRuU]{0,2}"""(.*?)"""', text, re.S)
        if match:
            return " ".join(match.group(1).split())[:240]
    if path.endswith(".xaml"):
        match = re.search(r'x:Class="([^"]+)', text)
        if match:
            return "WPF markup for " + match.group(1)
    if path.endswith(".md"):
        heading = re.search(r"^#\s+(.+)$", text, re.M)
        if heading:
            return "Documentation: " + heading.group(1).strip()[:200]
    if path.endswith((".csproj", ".props", ".targets")):
        assembly = re.search(r"<AssemblyName>(.*?)</AssemblyName>", text)
        framework = re.search(r"<TargetFrameworks?>(.*?)</TargetFrameworks?>", text)
        parts = []
        if assembly:
            parts.append("assembly " + assembly.group(1))
        if framework:
            parts.append("target " + framework.group(1))
        if parts:
            return ".NET build configuration for " + ", ".join(parts)
    return file_role(path)

def read_text(path: str) -> str | None:
    try:
        data = (ROOT / path).read_bytes()
        if b"\0" in data[:8192]:
            return None
        return data.decode("utf-8")
    except (OSError, UnicodeDecodeError):
        return None

def explicit_dependencies(files: list[str]) -> dict[str, list[str]]:
    known = set(files)
    edges: dict[str, list[str]] = {}
    for source in files:
        text = read_text(source)
        if text is None:
            continue
        found = set()
        for match in PATH_RE.findall(text):
            candidate = match.replace("\\", "/").lstrip("./")
            if candidate in known and candidate != source:
                found.add(candidate)
        if found:
            edges[source] = sorted(found, key=str.casefold)
    return edges

def main() -> None:
    files = tracked_files()
    validate_layout(files)
    dirs: set[str] = set()
    for file in files:
        dirs.update(p.as_posix() for p in Path(file).parents if p.as_posix() != ".")
    metadata = []
    blobs = blob_ids()
    for path in sorted(files, key=str.casefold):
        data = (ROOT / path).read_bytes()
        text = None if b"\0" in data[:8192] else data.decode("utf-8", errors="replace")
        metadata.append({
            "path": path, "bytes": len(data),
            "lines": len(text.splitlines()) if text is not None else None,
            "sha256": hashlib.sha256(data).hexdigest(),
            "git_blob": blobs.get(path),
            "role": file_role(path), "area": purpose_for(path),
            "description": describe_file(path, text),
        })
    edges = explicit_dependencies(files)
    reverse: dict[str, list[str]] = defaultdict(list)
    for source, targets in edges.items():
        for target in targets:
            reverse[target].append(source)
    # Use the latest source commit, not a generated-index-only commit.
    # This keeps the source marker stable after the workflow commits its own outputs.
    commit = git(
        "log", "-1", "--format=%H", "--", ".",
        ":(exclude)docs/FILE_INDEX.md",
        ":(exclude)docs/FILE_DEPENDENCIES.json",
        ":(exclude)docs/FILE_SEMANTIC_DEPENDENCIES.json",
        ":(exclude)docs/FILE_IMPACT_REPORT.md",
    ).decode().strip()
    if not commit:
        commit = git("rev-parse", "HEAD").decode().strip()
    graph = {
        "schema_version": 1, "generated_from_commit": commit,
        "dependency_method": "Exact repository-relative path literals in tracked UTF-8 text files; not a semantic call graph.",
        "files": metadata, "explicit_path_dependencies": edges,
        "explicit_path_dependents": {k: sorted(v, key=str.casefold) for k, v in sorted(reverse.items())},
    }
    GRAPH.parent.mkdir(parents=True, exist_ok=True)
    GRAPH.write_text(json.dumps(graph, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    lines = [
        "# ShouTech ERP — Engineering File Index", "",
        "Generated by tools/gen_index.py; do not edit by hand.", "",
        f"- Source commit: {commit}", f"- Directories: {len(dirs)}", f"- Tracked files: {len(files)}",
        f"- Files with explicit path references: {len(edges)}",
        f"- Explicit path-reference edges: {sum(map(len, edges.values()))}", "",
        "## How to read this index", "",
        "- Size is the tracked working-tree file size in bytes; line count is omitted for binary files.",
        "- SHA-256 identifies exact working-tree content; Git blob identifies the indexed Git object.",
        "- Role is an extension/path-based classification, not a substitute for code review.",
        "- docs/FILE_DEPENDENCIES.json contains conservative exact path-literal links and reverse dependents.",
        "- docs/FILE_SEMANTIC_DEPENDENCIES.json adds best-effort Roslyn C# symbol binding and WPF XAML",
        "  class/resource/source links; unresolved framework symbols and dynamic runtime behavior can remain absent.",
        "- Before changing or deleting a file, inspect callers, project inclusion, resources, reflection, runtime",
        "  loading, tests, migrations, and deployment packaging.", "",
        "## Directory responsibilities", "", "| Directory | Responsibility |", "|---|---|",
    ]
    for folder in sorted(dirs, key=str.casefold):
        lines.append(f"| {folder}/ | {purpose_for(folder)} |")
    lines += ["", "## File inventory", "",
              "| File | Purpose / description | Responsibility area | Technical role | Size (bytes) | Lines | Explicit dependents |",
              "|---|---|---|---|---:|---:|---:|"]
    dependent_counts = {path: len(sources) for path, sources in reverse.items()}
    for item in metadata:
        count = str(item["lines"]) if item["lines"] is not None else "binary"
        description = item["description"].replace("|", "\\|")
        lines.append(f"| {item['path']} | {description} | {item['area']} | {item['role']} | {item['bytes']} | {count} | {dependent_counts.get(item['path'], 0)} |")
    lines += ["", "## Dependency graph", "",
              "The textual graph is docs/FILE_DEPENDENCIES.json. The Roslyn/XAML graph is",
              "docs/FILE_SEMANTIC_DEPENDENCIES.json and records bound C# symbol links plus XAML class,",
              "resource-key and source-path links. Both are best-effort; inspect runtime registrations and",
              "generated references before any destructive change.", ""]
    OUT.write_text("\n".join(lines), encoding="utf-8")
    print(f"Indexed {len(dirs)} folders and {len(files)} files; {len(edges)} files contain {sum(map(len, edges.values()))} explicit path references.")

if __name__ == "__main__":
    main()

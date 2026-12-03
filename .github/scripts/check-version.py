#!/usr/bin/env python3
"""Detect whether VERSION changed on push or should be released on workflow_dispatch."""

import os
import re
import subprocess
import sys

ZERO_SHA = "0" * 40
VERSION_PATTERN = re.compile(r"^[0-9]+(\.[0-9]+){1,3}(-[0-9A-Za-z.-]+)?$")


def run_git(*args: str, check: bool = True) -> subprocess.CompletedProcess:
    return subprocess.run(
        ["git", *args],
        check=check,
        text=True,
        capture_output=True,
    )


def normalize_version(raw: str) -> str:
    value = raw.strip()
    if value.lower().startswith("v"):
        value = value[1:].strip()
    return value


def read_current_version(version_file: str) -> str:
    if not os.path.isfile(version_file):
        raise SystemExit(f"Missing {version_file} file at repository root.")
    with open(version_file, "r", encoding="utf-8") as fh:
        version = normalize_version(fh.read())
    if not version or not VERSION_PATTERN.match(version):
        raise SystemExit(f"Invalid version in {version_file}: {version!r}")
    return version


def commit_exists(sha: str) -> bool:
    if not sha or sha == ZERO_SHA:
        return False
    res = run_git("cat-file", "-e", f"{sha}^{{commit}}", check=False)
    return res.returncode == 0


def tag_exists(tag: str) -> str | None:
    res = run_git("rev-parse", "-q", "--verify", f"refs/tags/{tag}", check=False)
    if res.returncode != 0:
        return None
    return res.stdout.strip()


def read_version_at(commit: str, version_file: str) -> str | None:
    res = run_git("show", f"{commit}:{version_file}", check=False)
    if res.returncode != 0:
        return None
    return normalize_version(res.stdout)


def write_output(key: str, value: str) -> None:
    output_path = os.environ.get("GITHUB_OUTPUT")
    if output_path:
        with open(output_path, "a", encoding="utf-8") as fh:
            fh.write(f"{key}={value}\n")


def write_summary(lines: list[str]) -> None:
    summary_path = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary_path:
        with open(summary_path, "a", encoding="utf-8") as fh:
            fh.write("\n".join(lines) + "\n")


def main() -> int:
    version_file = os.environ.get("VERSION_FILE", "VERSION")
    event_name = os.environ.get("GITHUB_EVENT_NAME", "push")
    before_sha = os.environ.get("GITHUB_BEFORE", "").strip()
    current_sha = os.environ.get("GITHUB_SHA", "").strip() or run_git("rev-parse", "HEAD").stdout.strip()
    force_release = os.environ.get("FORCE_RELEASE", "false").strip().lower() == "true"

    current_version = read_current_version(version_file)
    tag = f"v{current_version}"
    existing_tag_sha = tag_exists(tag)

    if event_name == "workflow_dispatch":
        if force_release:
            changed = True
            reason = f"Manual dispatch with force_release=true for {tag}"
        elif existing_tag_sha is None:
            changed = True
            reason = f"Manual dispatch and tag {tag} does not exist yet"
        else:
            changed = False
            reason = f"Tag {tag} already exists (set force_release=true to overwrite assets)"
    else:
        compare_sha: str | None = None
        if commit_exists(before_sha):
            compare_sha = before_sha
        else:
            parent_res = run_git("rev-parse", "-q", "--verify", f"{current_sha}~1", check=False)
            if parent_res.returncode == 0:
                compare_sha = parent_res.stdout.strip()

        if compare_sha is None:
            changed = True
            reason = f"Initial commit introduces {version_file}={current_version}"
        else:
            previous_version = read_version_at(compare_sha, version_file)
            if previous_version is None:
                changed = True
                reason = f"{version_file} added with version {current_version}"
            elif previous_version != current_version:
                changed = True
                reason = f"{version_file} changed: {previous_version} -> {current_version}"
            else:
                changed = False
                reason = f"{version_file} unchanged ({current_version})"

        if changed and existing_tag_sha is not None and existing_tag_sha != current_sha:
            raise SystemExit(
                f"{reason}, but tag {tag} already exists at {existing_tag_sha} "
                f"(current commit is {current_sha}). Please use a new version."
            )

    changed_str = "true" if changed else "false"
    print(f"version={current_version}")
    print(f"tag={tag}")
    print(f"changed={changed_str}")
    print(f"reason={reason}")

    write_output("version", current_version)
    write_output("tag", tag)
    write_output("changed", changed_str)
    write_output("reason", reason)

    write_summary([
        "### Version Check",
        f"- **Version**: `{current_version}` (`{tag}`)",
        f"- **Changed**: `{changed_str}`",
        f"- **Reason**: {reason}",
    ])
    return 0


if __name__ == "__main__":
    sys.exit(main())

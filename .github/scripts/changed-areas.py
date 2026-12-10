#!/usr/bin/env python3
"""Says whether a push changed anything the .NET build and test suites can notice.

Usage: git diff --name-only --no-renames <before> <after> | changed-areas.py

Reads the changed file paths on standard input, one per line. Prints `true` when the .NET side of
the CI run (the build, the OpenAPI check and every test suite) has to run, and `false` when every
changed file is one that no .NET project builds from and no test reads. The reason goes to
standard error, so it shows in the log.

A file is skipped only when it is on the lists below. Anything else, including a file this script
has never heard of, means `true`: a missing entry costs minutes, a wrong one skips a test.

What the lists rest on:

  - The web apps and the documentation site build with npm and are checked by their own jobs. The
    .NET projects do not build from them (the built pages in `wwwroot` are not committed).
  - Some .NET tests do read files from those folders, so those files are NOT skipped: the OpenAPI
    document (`docs/openapi/`), the Discord account-linking docs page, the fact-sentence file and
    the style sheet of the moderator web app, and `PRIVACY_POLICY.md`. Add a file to READ_BY_TESTS
    when a test starts reading one.
  - Empty input means `true`: with nothing to go on, run everything.
"""

import re
import sys

# Folders that npm builds, or that only hold documentation or notes.
WEB_AND_DOC_FOLDERS = (
    "docs/",
    "src/Modbot.Web/",
    "src/Modbot.My.Web/",
    "src/Modbot.Cloud/Web/",
    "src/Modbot.Landing/Web/",
    ".agent/",
    ".playwright-mcp/",
)

# Files inside those folders (or Markdown files anywhere) that a .NET test reads.
READ_BY_TESTS_FOLDERS = ("docs/openapi/",)
READ_BY_TESTS_FILES = {
    "docs/content/docs/discord/account-linking.mdx",
    "src/Modbot.Web/src/components/factSentence.tsx",
    "src/Modbot.Web/src/index.css",
    "PRIVACY_POLICY.md",
}

# The files at the top of the repository that no build reads.
ROOT_FILES = {"LICENSE", ".gitattributes", ".gitignore", ".github/FUNDING.yml"}

ROOT_FILE = re.compile(r"^[^/]+$")


def needs_dotnet(path):
    """True when this one changed file can change what the .NET side builds or tests."""
    if path in READ_BY_TESTS_FILES or path.startswith(READ_BY_TESTS_FOLDERS):
        return True
    if path in ROOT_FILES or path.startswith(WEB_AND_DOC_FOLDERS):
        return False
    if path.endswith(".md"):
        return False
    # A picture at the top of the repository is a README screenshot; one under src/ may be embedded.
    if path.endswith(".png") and ROOT_FILE.match(path):
        return False
    return True


def main():
    paths = [line.strip() for line in sys.stdin if line.strip()]
    if not paths:
        print("true")
        print("No changed files were listed, so everything runs.", file=sys.stderr)
        return
    needed = [path for path in paths if needs_dotnet(path)]
    if needed:
        print("true")
        shown = ", ".join(needed[:5]) + (f" and {len(needed) - 5} more" if len(needed) > 5 else "")
        print(f"{len(needed)} of {len(paths)} changed files can affect the .NET side: {shown}", file=sys.stderr)
    else:
        print("false")
        print(f"All {len(paths)} changed files are docs or web files that no .NET test reads.", file=sys.stderr)


if __name__ == "__main__":
    main()

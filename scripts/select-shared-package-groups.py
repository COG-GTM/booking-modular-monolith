import subprocess
import sys
from pathlib import Path
from xml.etree import ElementTree


VERSION_FILES = {
    "messages": "src/Contracts/Booking.Contracts.Messages/Booking.Contracts.Messages.csproj",
    "grpc": "src/Contracts/Grpc/Booking.Grpc.Contracts.csproj",
    "building-blocks": "src/BuildingBlocks/Directory.Build.props",
}


def read_version(xml):
    project = ElementTree.fromstring(xml)
    version = project.findtext("./PropertyGroup/Version")
    if not version:
        version = project.findtext("./PropertyGroup/VersionPrefix")
        suffix = project.findtext("./PropertyGroup/VersionSuffix")
        if version and suffix:
            version = f"{version}-{suffix}"
    if not version:
        raise ValueError("Expected explicit NuGet package version.")
    return version


def changed_groups(base, root):
    subprocess.run(["git", "cat-file", "-e", f"{base}^{{commit}}"], cwd=root, check=True)
    prior_files = subprocess.check_output(
        ["git", "ls-tree", "-r", "--name-only", base, "--", *VERSION_FILES.values()],
        cwd=root, text=True,
    ).splitlines()
    for group, path in VERSION_FILES.items():
        current = read_version((root / path).read_bytes())
        prior = read_version(subprocess.check_output(["git", "show", f"{base}:{path}"], cwd=root)) if path in prior_files else None
        if current != prior:
            yield group, current


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(f"Usage: {sys.argv[0]} <base-commit>")
    for name, version in changed_groups(sys.argv[1], Path(__file__).resolve().parents[1]):
        print(name, version)

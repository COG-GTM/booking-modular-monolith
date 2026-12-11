import subprocess
import sys
import tarfile
import tempfile
from pathlib import Path


VERSION_PROJECTS = {
    "messages": "src/Contracts/Booking.Contracts.Messages/Booking.Contracts.Messages.csproj",
    "grpc": "src/Contracts/Grpc/Booking.Grpc.Contracts.csproj",
    "building-blocks": "src/BuildingBlocks/Core/BuildingBlocks.Core.csproj",
}


def evaluate_version(project, property_name, sdk_directory):
    if not project.is_file():
        return None
    version = subprocess.check_output(
        ["dotnet", "msbuild", str(project), "-nologo", "-p:Configuration=Release", f"-getProperty:{property_name}"],
        cwd=sdk_directory, text=True,
    ).strip()
    if not version:
        raise ValueError(f"No {property_name} evaluated for {project}.")
    return version


def changed_groups(base, root):
    if base == "0" * 40:
        _, *parents = subprocess.check_output(
            ["git", "rev-list", "--parents", "-n", "1", "HEAD"], cwd=root, text=True,
        ).split()
        base = parents[0] if parents else subprocess.check_output(
            ["git", "mktree"], cwd=root, input="", text=True,
        ).strip()
    selected = {}
    current_versions = {}
    with tempfile.TemporaryDirectory() as archived, tempfile.TemporaryFile() as archive:
        subprocess.run(["git", "archive", "--format=tar", base], cwd=root, stdout=archive, check=True)
        archive.seek(0)
        with tarfile.open(fileobj=archive) as tree:
            tree.extractall(archived, filter="data")
        for group, path in VERSION_PROJECTS.items():
            property_name = "Version" if group == "messages" else "PackageVersion"
            project = root / path
            current = evaluate_version(project, property_name, project.parent)
            if current is None:
                raise FileNotFoundError(root / path)
            current_versions[group] = current
            prior = evaluate_version(Path(archived) / path, property_name, project.parent)
            if current != prior:
                selected[group] = current
    if "building-blocks" in selected and "messages" not in selected:
        yield "messages-dependency", current_versions["messages"]
    yield from selected.items()


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(f"Usage: {sys.argv[0]} <base-commit>")
    for name, version in changed_groups(sys.argv[1], Path(__file__).resolve().parents[1]):
        print(name, version)

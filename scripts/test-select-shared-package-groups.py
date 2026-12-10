import runpy
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch


selector = runpy.run_path(str(Path(__file__).with_name("select-shared-package-groups.py")))


class PackageSelectionTests(unittest.TestCase):
    def test_only_changed_versions_are_selected(self):
        paths = selector["VERSION_FILES"]
        previous = {
            paths["messages"]: b"<Version>1.0.0</Version>",
            paths["grpc"]: b"<Version>1.0.0</Version>",
            paths["building-blocks"]: b"<VersionPrefix>1.0.0</VersionPrefix><VersionSuffix>preview.1</VersionSuffix>",
        }

        def xml(properties):
            return b"<Project><PropertyGroup>" + properties + b"</PropertyGroup></Project>"

        def git_output(args, **kwargs):
            if args[1] == "ls-tree":
                return "\n".join(previous)
            return xml(previous[args[-1].removeprefix("base:")])

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for filename, properties in previous.items():
                path = root / filename
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(xml(properties + b"<RepositoryUrl>https://github.com</RepositoryUrl>"))

            with patch.object(subprocess, "run"), patch.object(subprocess, "check_output", side_effect=git_output):
                self.assertEqual(list(selector["changed_groups"]("base", root)), [])

                (root / paths["grpc"]).write_bytes(xml(b"<Version>1.1.0</Version>"))
                (root / paths["building-blocks"]).write_bytes(
                    xml(b"<VersionPrefix>1.0.0</VersionPrefix><VersionSuffix>preview.2</VersionSuffix>")
                )
                self.assertEqual(
                    list(selector["changed_groups"]("base", root)),
                    [("grpc", "1.1.0"), ("building-blocks", "1.0.0-preview.2")],
                )


if __name__ == "__main__":
    unittest.main()

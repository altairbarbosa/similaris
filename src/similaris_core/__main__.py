"""Starts the media command line and the WinUI editor adapter."""

import sys
from pathlib import Path

# PyInstaller runs this file as a script, while Python normally runs it as a module.
if __package__:
    from . import cli, editor
else:
    from similaris_core import cli, editor


def main() -> int:
    if len(sys.argv) == 3 and sys.argv[1] == "--edit-image":
        editor.run_edit(Path(sys.argv[2]))
        return 0
    return cli.main()


if __name__ == "__main__":
    raise SystemExit(main())

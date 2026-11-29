"""Keep Tkinter importable in PyInstaller's headless Windows build process."""

import sys
from pathlib import Path


def pre_find_module_path(hook_api):
    library_dir = Path(sys.base_prefix) / "Lib"
    hook_api.search_dirs = [str(library_dir), *sys.path]

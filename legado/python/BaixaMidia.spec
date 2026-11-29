# PyInstaller build definition. Run: pyinstaller --clean --noconfirm BaixaMidia.spec
from pathlib import Path
import sys
import shutil
import PyInstaller
from PyInstaller.utils.hooks import collect_all

project = Path(SPECPATH)
datas, binaries, hiddenimports = collect_all("yt_dlp")
ctk_datas, ctk_binaries, ctk_hiddenimports = collect_all("customtkinter")
datas += ctk_datas
binaries += ctk_binaries
hiddenimports += ctk_hiddenimports

# The build may run without an interactive Windows desktop, so PyInstaller's
# Tk availability probe can fail even though this is a normal Windows Python
# install. Collect Tk explicitly and let its runtime hook point at bundled Tcl.
hiddenimports += ["tkinter", "_tkinter"]
python_root = Path(sys.base_prefix)
tcl_root = python_root / "tcl"
for pattern, destination in (("tcl8.*", "_tcl_data"), ("tk8.*", "_tk_data")):
    matches = list(tcl_root.glob(pattern))
    if matches:
        datas.append((str(matches[0]), destination))
for dll in ("tcl86t.dll", "tk86t.dll"):
    dll_path = python_root / "DLLs" / dll
    if dll_path.is_file():
        binaries.append((str(dll_path), "."))

tk_runtime_hook = Path(PyInstaller.__file__).parent / "hooks" / "rthooks" / "pyi_rth__tkinter.py"

# Bundle FFmpeg/FFprobe when they are available on the build computer.
for executable in ("ffmpeg", "ffprobe"):
    found = shutil.which(executable)
    if found:
        binaries.append((found, "."))

a = Analysis(
    [str(project / "main.py")],
    pathex=[str(project)],
    binaries=binaries,
    datas=datas,
    hiddenimports=hiddenimports,
    hookspath=[str(project / "hooks")],
    hooksconfig={},
    runtime_hooks=[str(tk_runtime_hook)],
    excludes=["pytest"],
    noarchive=False,
    optimize=1,
)
pyz = PYZ(a.pure)
exe = EXE(
    pyz,
    a.scripts,
    a.binaries,
    a.datas,
    [],
    name="BaixaMidia",
    debug=False,
    bootloader_ignore_signals=False,
    strip=False,
    upx=True,
    console=False,
    disable_windowed_traceback=False,
    argv_emulation=False,
    target_arch=None,
    codesign_identity=None,
    entitlements_file=None,
)

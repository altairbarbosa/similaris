# WinUI 3 Migration

Similaris uses WinUI 3 for the desktop interface and Python for local image
and video processing.

## Architecture

- `src/Similaris.WinUI` owns navigation and presentation. Feature-specific
  code for the editor and photo review lives in `Features`.
- `Infrastructure/Python/PythonCoreRunner.cs` owns process startup,
  cancellation, and translating console output into progress events.
- `src/similaris_core` contains the command-line entry point and separates
  comparison, duplicate organization, media conversion, and editing.
  Local tool and model discovery lives in `runtime.py`.
- The WinUI interface calls the core through its process adapter. The Python
  processing modules can also run through the CLI without WinUI.
- During development, the WinUI app looks for `.venv-windows\Scripts\python.exe`
  and runs the `similaris_core` package.
- For Store/package builds, `scripts/build_python_core.bat` creates
  `dist\python-core\SimilarisCore\SimilarisCore.exe`; the WinUI project copies
  that folder into the app output under `Python\`.

## Requirements

- Visual Studio 2022 or newer with Windows App SDK / WinUI development tools.
- .NET SDK compatible with `net10.0-windows10.0.26100.0`.
- Windows 10 2004 or newer for the runtime target.
- Python 3 for building the bundled core.

## Development Run

From the repository root:

```powershell
python -m venv .venv-windows
.\.venv-windows\Scripts\python.exe -m pip install -r src/similaris_core/requirements.txt
dotnet run --project .\src\Similaris.WinUI\Similaris.WinUI.csproj
```

This runs the WinUI app and uses the local Python source core.

## Package-Oriented Build

```powershell
.\scripts\build_winui3.ps1 -Configuration Release -Package
```

The script first builds `SimilarisCore.exe` with PyInstaller, then publishes the
WinUI project for `win-x64`. The first run downloads FFmpeg and Real-ESRGAN into
the local `.build-tools` cache.

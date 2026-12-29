# ROBOFLOW v0.1
<img width="1917" height="992" alt="image" src="https://github.com/user-attachments/assets/9641192d-20b4-472f-b8b7-875d7a52c9a7" />

A lightweight Windows file-transfer GUI built around the Windows Robocopy engine.

## Current scope

- Multi-select individual files
- Add multiple folders
- Drop files and folders into the source list
- Choose a destination folder
- Copy items sequentially through Robocopy
- Configurable Robocopy thread count
- Asynchronous process output
- Live Robocopy per-file progress
- Cancel the active transfer
- Bounded retry settings and restartable mode

## Requirements

- Windows 10 version 1809 or later (Windows 11 recommended)
- .NET 10 SDK
- Windows App SDK 1.7 runtime to run the ordinary framework-dependent build output
- Visual Studio 2026 with the WinUI / Windows App SDK workload, or equivalent build tools

## Build

Open `Roboflow/Roboflow.csproj` in Visual Studio and build for `x64`. The project defaults to x64 when no platform is specified.

Or from a Developer PowerShell:

```powershell
dotnet restore .\Roboflow\Roboflow.csproj
dotnet build .\Roboflow\Roboflow.csproj -c Debug -p:Platform=x64
```

The x64 executable is `Roboflow/bin/Debug/net10.0-windows10.0.19041.0/Roboflow.exe` for a default build, or under `Roboflow/bin/x64/Debug/` when explicitly building with `-p:Platform=x64`. Keep the supporting files alongside the executable. It can be launched with any working directory; setting a shortcut's **Start in** field is not required. For ARM64, build with `-p:Platform=ARM64`.

### Portable ZIP release

To publish into a separate folder without replacing existing archives, pass `-OutputDirectory "dist/release-candidate/portable"`.

Run `.\scripts\publish-portable.ps1` from PowerShell to create a self-contained x64 ZIP under `dist/portable`. It contains the .NET and Windows App SDK runtimes, so users can extract the entire archive and launch `Roboflow.exe` without separately installing those runtimes. To publish ARM64 instead, run `.\scripts\publish-portable.ps1 -Architecture ARM64`; both architectures can be built with `-Architecture x64,ARM64`.

The ordinary build output remains framework-dependent and needs the matching Windows App SDK runtime. The portable publish uses Microsoft's supported self-contained deployment setting; see [the self-contained deployment guide](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps). A matching `.sha256` file is written for each ZIP.

## License

ROBOFLOW is released under the MIT License. See [LICENSE](LICENSE).

## Privacy

ROBOFLOW does not include app-level telemetry, analytics, crash-upload, automatic-update, or network-request code. It does not send selected paths, file names, sizes, transfer output, or file contents to a remote service.

Selected paths and names are kept in memory for the source list, safety checks, size scan, Robocopy arguments, and transfer output. The size scan reads file and directory metadata; Robocopy reads source files to copy them to the destination selected by the user. ROBOFLOW does not persist its source list, output log, scan results, or transfer history.

Windows may collect operating-system diagnostics according to the device's Windows settings and policies. Windows Error Reporting can collect crash dumps; ROBOFLOW does not configure or disable that OS feature. See [Microsoft's Windows App testing documentation](https://learn.microsoft.com/en-us/windows/apps/develop/testing#telemetry-and-crash-reporting).

## Important v0.1 behavior

- Folder selections are copied into a same-named folder under the chosen destination.
- Individual files are copied directly into the chosen destination.
- The app blocks source/destination overlap after resolving existing link paths, and blocks multiple sources targeting the same path.
- Existing file destinations and existing folder merges require confirmation before copying.
- Robocopy is launched from the Windows system directory, and arguments are passed without invoking a shell.
- Junctions are excluded, and symbolic link targets are not followed during a copy.
- Pending transfer output is bounded; older lines may be omitted if output arrives faster than the UI can display it.
- Robocopy exit codes 0 through 7 are treated as successful/non-fatal; negative codes and 8 or higher indicate a failure.
- The progress bar reflects Robocopy's current-file percentage while copying. Between source items it reflects queue completion; the queue ETA is an estimate based on completed source items.
- Cancel stops the active Robocopy process. Files already copied remain in place.
- Each source row shows its transfer state. Failed, interrupted, and not-started items can be retried with **Retry Incomplete**; completed items are left out of that retry.
- This version is copy-only. It does not mirror or delete destination content.
- No hash verification is performed yet.

## Roadmap

1. Transfer queue with per-item progress
2. Better throughput and ETA reporting
4. Optional hash verification
5. Move, sync and mirror modes with explicit safety gates
6. Persistent transfer profiles and history

# ROBOFLOW v0.1

Initial public release of ROBOFLOW, a Windows desktop file-copy app built around Robocopy.

## Downloads

- `ROBOFLOW-v0.1-win-x64.zip` for 64-bit Intel and AMD Windows PCs
- `ROBOFLOW-v0.1-win-arm64.zip` for Windows on ARM
- Each ZIP has a matching `.sha256` checksum file

Extract the full ZIP and run `Roboflow.exe`. These packages include the .NET and Windows App SDK runtimes.

## Features

- Add multiple files and folders with the pickers or by dropping them into the source list
- Select a destination folder
- Scan and display source size and file counts
- Copy with Robocopy, with configurable worker threads and live per-file progress
- Cancel a transfer, review per-item results, and retry incomplete items
- Path overlap checks, existing-destination confirmation, and bounded transfer output
- No app-level telemetry, analytics, or automatic update service

## Scope and limitations

- Copy only; no move, mirror, or destination cleanup mode
- Cancelling may leave files already copied at the destination
- No hash verification is performed
- Queue ETA is approximate, especially when source items vary significantly in size
- The release executable is not code signed

ROBOFLOW is licensed under the MIT License. See [LICENSE](LICENSE).

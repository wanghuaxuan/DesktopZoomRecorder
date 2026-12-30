# Release Procedure

This project publishes Windows x64 installer releases to GitLab.

## Version inputs

- Version tag format: `vX.Y.Z`
- Installer output: `installer-output/DesktopZoomRecorderSetup-vX.Y.Z-win-x64.exe`
- Publish directory: `publish/DesktopZoomRecorder-vX.Y.Z-installer-files`
- Inno Setup script: `installer.iss`

## Steps

1. Update `installer.iss`:
   - `MyAppVersion` to `X.Y.Z`
   - `OutputBaseFilename` to `DesktopZoomRecorderSetup-vX.Y.Z-win-x64`
   - `[Files] Source` to `publish\DesktopZoomRecorder-vX.Y.Z-installer-files\*`
2. Build and publish installer files:
   ```powershell
   dotnet publish -c Release -r win-x64 --self-contained true -o publish\DesktopZoomRecorder-vX.Y.Z-installer-files
   ```
3. Copy `ffmpeg.exe` into the installer files. The app first resolves `ffmpeg.exe` from its installed base directory, so this makes the installer independent of system `PATH`:
   ```powershell
   Copy-Item (where.exe ffmpeg | Select-Object -First 1) publish\DesktopZoomRecorder-vX.Y.Z-installer-files\ffmpeg.exe
   ```
4. Build the installer with Inno Setup:
   ```powershell
   iscc installer.iss
   ```
   If `iscc` is not in `PATH`, use the full path to `ISCC.exe`.
5. Commit the source changes:
   ```powershell
   git add .
   git commit -m "release: vX.Y.Z"
   ```
6. Tag and push:
   ```powershell
   git tag vX.Y.Z
   git push origin main
   git push origin vX.Y.Z
   ```
7. Create the GitLab release and upload the installer:
   ```powershell
   glab release create vX.Y.Z installer-output\DesktopZoomRecorderSetup-vX.Y.Z-win-x64.exe --name "vX.Y.Z" --notes "Desktop Zoom Recorder vX.Y.Z"
   ```

   If the GitLab upload endpoint rejects large files with `413 Request Entity Too Large`, use the package registry upload mode:
   ```powershell
   glab release create vX.Y.Z installer-output\DesktopZoomRecorderSetup-vX.Y.Z-win-x64.exe --name "vX.Y.Z" --notes "Desktop Zoom Recorder vX.Y.Z" --use-package-registry --package-name DesktopZoomRecorder
   ```

## Tooling

- .NET SDK
- Inno Setup 6 (`winget install JRSoftware.InnoSetup`)
- GitLab CLI `glab` (`winget install GLab.GLab`)

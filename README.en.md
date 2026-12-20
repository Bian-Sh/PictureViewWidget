# PictureViewWidget

[简体中文](README.md) · English

**Turn a local image folder into a borderless photo frame on your Windows desktop.** Open multiple widgets, each with its own slideshow and saved crop for each photo. Images are read in place, without importing or overwriting them.

[Install and run](#install-and-run) · [Quick reference](#quick-reference) · [Manage albums](#manage-albums) · [Build from source](#build-from-source)

![Two desktop widgets side by side, with navigation arrows and a crop minimap on the left](docs/images/widget-preview.jpg)

*The left widget is zoomed in and hovered over; the right widget independently shows another photo.*

## Install and run

Download `PictureViewWidget-Setup-X.Y.Z-win-x64.msi` from [GitHub Releases](https://github.com/Bian-Sh/PictureViewWidget/releases/latest). The installer includes .NET and the image decoders. The installed app has multiple files and does not require a separate runtime.

1. Double-click the MSI and follow the Windows prompts. Open `PictureViewWidget` from the desktop shortcut or Start menu. On first launch, the widget shows a built-in color chart and a camera icon.
2. Right-click the image and choose **Select an image folder**. Select a folder to start browsing.
3. Press `Ctrl+,` to open **Album settings** and configure subfolder scanning, the slideshow interval, and exclusions. Press `Ctrl+N` to open another widget.

Before upgrading, quit the app from the system tray, then install the newer MSI. Upgrades keep your album settings. To uninstall, turn off **Start when I sign in to Windows** from the tray if enabled, quit the app, then uninstall it in Windows **Installed apps**. The first MSI release was not code-signed.

### MSI error `2932`

- **Symptom:** The MSI displays `The error code is 2932` and does not finish installing.
- **Cause:** On one computer running 360 Security Guard, its system-file protection blocked `msiexec.exe` from writing the shortcut icon cache file, `WidgetIcon.exe`, under `C:\Windows\Installer`. Check the protection log before attributing `2932` to antivirus software in other environments.
- **Resolution:** Confirm the MSI came from GitHub Releases. Run `Get-FileHash -Algorithm SHA256 -LiteralPath 'path-to-installer.msi'` and compare the result with `SHA256SUMS.txt` on the release page. If the protection log matches this issue and your security software offers a one-time approval, allow only this installation and retry. Otherwise, [build a version that runs without installation](#build-from-source) or contact your administrator. Do not disable protection or allowlist the entire system directory.

## Quick reference

Keyboard shortcuts work when the widget has focus. Hover over the widget to show its controls. A slideshow with multiple browsable photos pauses on hover and starts a fresh interval when the cursor leaves.

| To do this | Use |
| --- | --- |
| Show the previous or next image | Click either side arrow, or press `←` / `→` |
| Skip the current image | Right-click and choose **Exclude current image**. The original file stays in place; undo the exclusion in **Album settings** |
| Zoom and pan | Scroll to zoom around the cursor; drag with the left mouse button to pan while zoomed in |
| Zoom to a selection | Drag with `Alt` and the left mouse button; press `Esc` while dragging to cancel |
| Navigate with the minimap | When the minimap appears in the lower right after zooming in, hover to preview, click to apply, or drag with the left mouse button to pan |
| Restore the full image | Press `Home`, or right-click and choose **Reset view** |
| Move or resize the widget | Drag the bottom handle or drag the widget with the middle mouse button; drag the dotted grip in the lower right to resize |
| Open a new widget or album settings | Press `Ctrl+N` or `Ctrl+,`, or use the context menu |
| Close this widget | Press `Ctrl+W`, click the dot to the right of the bottom handle, or choose **Close this widget**. This does not delete the album |

**Always on top:** Right-click and choose **Always on top** → **Keep widget on top**. This is off by default and saved per widget. By default, pinned widgets move behind full-screen apps on the same display, then return to the top when you leave full screen. Enable **Stay on top of full-screen apps** to change this. Windows may still limit this behavior for exclusive full-screen apps.

**Rounded corners:** Under **Appearance**, choose **Square corners**, **Small rounded corners**, or **Large rounded corners**. Choose **Custom corners** to preview a custom radius as you move the slider. **Save** applies it to this widget; **Cancel** restores the original radius. Square corners are the default.

**Language:** The **Language** context menu offers Simplified Chinese, English, Japanese, and Traditional Chinese.

**System tray:** Widgets do not appear on the taskbar. Double-click the PictureViewWidget icon in the Windows notification area to show a widget. Right-click to create a widget, open a saved album, or quit. The **Album settings** submenu lets you choose an open widget. The app stays in the tray after you close the last widget. If you do not see the icon, check the hidden icons menu.

## Manage albums

![Album settings showing photo thumbnails, crop values, exclusions, and slideshow controls](docs/images/album-settings.en.png)

*The rabbit photo is excluded from the album but remains in its original location.*

- **Slideshow and refresh:** Set **Include subfolders**, **Autoplay slideshow**, and the interval for each album. The default interval is 5 seconds and can be set from 1 to 3,600 seconds. When files change, right-click the widget and choose **Rescan folder**.
- **Previews and crops:** Hover over a thumbnail to see a larger preview and its file name. Sort by file name or exclusion status. The **Crop** column shows actual zoom and any saved zoom relative to fit. Hover over it to see the source pixel bounds. The crop is saved separately for each photo.
- **Bulk exclusion:** Drag down the row headers, use `Shift` for a range or `Ctrl` for individual rows, or use **Select all** and **Invert selection**. Press `Space` to toggle exclusion for the selected rows and click **Save** to apply. No files are deleted.
- **Find or delete a file:** With one item selected, choose **Show file** to locate it in File Explorer. Deletion requires confirmation and only moves files to the Windows Recycle Bin; the app does not permanently delete files if it cannot confirm recycling. This takes effect immediately, even if you cancel album settings.
- **Reopen an album:** Choose **Open a saved album** from the context menu to open or switch to an existing widget. On startup, the app restores only the configured albums that were open when it last quit. If none need restoring, it stays in the tray. Widgets without a selected folder are not saved.

## Image formats and local data

| Scope | Details |
| --- | --- |
| Verified formats | JPEG, PNG, BMP, GIF, TIFF, ICO, WebP, AVIF, QOI |
| Other formats the app attempts to decode | HEIF / HEIC, PSD, JPEG XL, and some camera RAW formats. Support depends on the file encoding and bundled decoders |
| Display limits | Animated or multi-page files show only the first frame or page. Very large images may be downscaled proportionally or exceed decoder limits. Unreadable images are skipped and marked in the preview table |

- Album paths, exclusions, window positions, and crops are stored in `%LOCALAPPDATA%\PictureViewWidget\albums.json`. Backing up the configuration does not copy the original photos. If you move a folder or migrate to another computer, select its new location in the widget.
- **Start when I sign in to Windows** is an app-wide setting, off by default. It is available only from the system tray icon's context menu, not in **Album settings**. Keep the app in a fixed location before enabling it.

## Build from source

The app uses **C# / WPF**, **.NET 10**, and **Magick.NET**. Tests use **xUnit**. Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) on Windows, then run the following from the repository root:

```powershell
dotnet run --project src/PictureViewWidget
dotnet test PictureViewWidget.slnx
```

For an isolated test profile, pass `--data-dir`. This does not read your default albums or change Windows sign-in settings:

```powershell
dotnet run --project src/PictureViewWidget -- --data-dir .\outputs\local-profile
```

To build a self-contained Windows x64 app without an installer:

```powershell
$stamp = Get-Date -Format 'yyyy-MM-dd_HHmmss'
dotnet publish src/PictureViewWidget -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o ".\outputs\${stamp}-win-x64"
```

Keep all files in the output folder and run `PictureViewWidget.exe` from there. The app source is in [`src/PictureViewWidget`](src/PictureViewWidget) and the tests are in [`tests/PictureViewWidget.Tests`](tests/PictureViewWidget.Tests). See the [design notes (Chinese)](docs/design.md) for interaction and state details.

## Package and release

Use PowerShell 7 from the repository root. The project's tool manifest pins the WiX version:

```powershell
dotnet tool restore
$tag = 'v0.1.0'
$stamp = Get-Date -Format 'yyyy-MM-dd_HHmmss'
$output = "outputs/${stamp}-${tag}"
./installer/release-package.ps1 -Tag $tag -Directory $output
./installer/release-package.ps1 -Tag $tag -Directory $output -VerifyOnly
```

`-VerifyOnly` also works with a downloaded MSI that includes the desktop shortcut. Put the MSI and `SHA256SUMS.txt` in the same folder. The script verifies the MSI version against the tag, the architecture, essential files, the desktop shortcut, and the SHA-256 checksum. When a new stable `vX.Y.Z` tag is pushed to GitHub, the [release workflow](.github/workflows/release.yml) checks out that commit, runs the tests, builds the MSI, and publishes it with its checksum file. Branch pushes do not publish a release. Put the Chinese release notes in the annotated tag. You can also run the workflow manually to build a `0.0.0` verification package without creating a GitHub Release.

## Photo credits

The screenshots were rendered offline by the app. The sample photos are from Pexels: [dogs](https://images.pexels.com/photos/1108099/pexels-photo-1108099.jpeg?auto=compress&w=1440), [cat](https://images.pexels.com/photos/1170986/pexels-photo-1170986.jpeg?auto=compress&w=1440), and [rabbit](https://images.pexels.com/photos/326012/pexels-photo-326012.jpeg?auto=compress&w=1440), used under the [Pexels license](https://www.pexels.com/license/).

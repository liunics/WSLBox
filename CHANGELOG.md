# Changelog

**English** · [简体中文](CHANGELOG.zh-CN.md)

## 1.8.2

- Show the box name and Linux identity on separate lines. The second line uses username@distribution, and both lines count toward the minimum box width.
- Optionally show the distribution icon in Folder settings. The icon is hidden by default.
- Click the title text to copy the current folder’s Linux path. The confirmation stays in the bottom status bar.

## 1.8.1

- Use a number field with up and down buttons to set icon columns.
- Choose rounded or square corners for each box. Rounded is the default.
- Resize from either free side or bottom corner. When a box touches a screen edge, only the opposite corner shows a resize handle.
- Keep boxes inside the screen work area after dragging, including when edge snapping is turned off.

## 1.8.0

- Use a square icon grid with adjustable column count and spacing. Drag the box edges to resize in whole cells and save the layout. List view keeps its own dimensions.
- Choose solid or dashed grid lines. Adjacent files share a border, and empty areas stay clear.
- Keep operation messages in a dedicated status row at the bottom of each expanded box.

## 1.7.2

- Fix boxes set to Keep at bottom sometimes appearing above other windows after a monitor is disconnected or reconnected.

## 1.7.1

- Fix Linux apps being unable to find external tools or read settings configured in the login environment. Apps opened from WSLBox now inherit login environment variables while continuing to use WSLg.

## 1.7.0

- Choose a Windows folder directly in Folder settings. The box uses the selected WSL distribution and its default Linux apps to open files.
- Return from Trash to the folder you were browsing without waiting for the file list to reload.

## 1.6.5

- Apply the Windows tool-window style to desktop boxes to keep them out of Snap Assist suggestions.
- Use Linux GIO attributes to filter hidden files and editor backups, including entries listed in a directory’s .hidden file.

## 1.6.4

- Fix an intermittent flash or jump toward the right edge of the screen when closing a box or exiting WSLBox.

## 1.6.3

- Restore boxes that Windows minimizes when their display is disconnected, then place them at the top center of the primary display. Reconnecting the original display restores their previous position and size.

## 1.6.2

- Check for updates manually or opt into startup checks. Open the update notification to see the new version and install it as WSLBox.exe, with the startup shortcut updated when enabled.

## 1.6.1

- Fix box placement when a display is disconnected or reconnected. Boxes temporarily move to the top center of the primary display and return to their previous position and size when the original display reconnects.

## 1.6.0

- Show the WSL distribution and Linux user below each box title.
- Add back and forward buttons and refine the collapse and expand icons.
- Open the current or selected folder in the Windows default terminal and copy Linux paths from the file menu.
- Offer a manual X11 retry after a detected Linux application startup failure.
- Show the About window on the Windows taskbar.

## 1.5.1

- Report early Linux application startup failures with the exit status and any captured error details.

## 1.5.0

- Use native Windows Shell drag and clipboard commands, with file names in live drag feedback.
- Refresh ordinary folders incrementally and load thumbnails for visible items.
- Keep scrollbars at the right edge without covering file names.
- Open Help and Shortcuts in a separate window with a taskbar entry.
- Keep box shortcuts local to the focused window and improve Trash navigation and selection.

## 1.4.0

- Add an optional Trash tab with restore and permanent deletion, and share navigation history with ordinary folders.
- Choose the WSL user per box or use the distribution’s default user.
- Show shortcuts, videos and audio as separate categories when matching files exist.
- Add per-box window stacking modes: keep at bottom, normal and always on top.
- Adjust background transparency from 0% to 100% with a slider and one-percentage-point controls.
- Use Windows system styling for box menus and settings dialogs.

## 1.3.0

- Add compact, standard and roomy icon spacing per box alongside the three icon sizes.
- Resize boxes by dragging the right edge, bottom edge or bottom-right corner.
- Cancel drops into the source folder and highlight the destination folder until the transfer finishes.
- Retry copy and cut when Windows temporarily cannot open the clipboard.
- Group application commands at the bottom of the tray and box menus, with file actions in the selected-file context menu.

## 1.2.0

- Float status messages over the file view without reserving a footer row.
- Add an optional temporary hover preview for collapsed boxes, with automatic collapse when the pointer leaves.
- Overlay scrollbars without reserving an extra column, keeping the file layout stable.
- Use distinct vector controls for list and icon views.
- Align neighboring boxes using their actual displayed window boundaries.

## 1.1.0

- Add a per-box Show hidden files option and Ctrl+H shortcut.
- Add an optional global Start at login setting.

## 1.0.0

Initial public release.

- Display WSL2 folders in Windows desktop boxes and open files with their default Linux applications through WSLg.
- Choose a WSL distribution and folder using a dropdown and folder picker.
- Create multiple independent boxes and save their folders, positions, sizes and display preferences.
- Adjust background transparency, switch between icon and list views, sort and filter files, lock boxes, and collapse or expand them.
- Maximize and restore boxes, snap them to screen edges, and align neighboring boxes.
- Double-click empty Windows desktop space to hide or show boxes; restore boxes below other applications while preserving the foreground window.
- Display Linux file icons, launcher icons and thumbnails.
- Drag and drop, copy, cut and paste files between Windows and WSL, with progress and file-conflict dialogs.
- Rename files in place, create folders, choose a Linux application with Open with, and set default applications.
- Move deleted files to Linux Trash. Permanent deletion requires confirmation; unsupported trash operations preserve files and show an error.
- Use the native Windows file context menu with Linux actions grouped separately.
- Navigate with mouse back/forward buttons or keyboard shortcuts, and return to the configured folder after browsing subfolders.
- Copy Linux paths and find file, navigation and window shortcuts in grouped help tables.
- Choose English, Simplified Chinese or the system language as a global preference.
- Support configured Fcitx, Fcitx5 and IBus input methods while keeping applications usable when no input method is available.
- Open Linux applications independently of remote-desktop session settings, without requiring a full Linux desktop.
- Provide a project link, manual update checking and optional environment diagnostics.
- Improve responsiveness when opening files and loading folders, icons and thumbnails, and keep saved layouts stable when closing boxes.

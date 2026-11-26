---
status: accepted
---

# Windows Context Menu + Named Pipe IPC for File Skills

We trigger file Skills from anywhere in File Explorer or on the Desktop via a Windows context menu entry (plus drag-and-drop onto the Pet) that forwards selected file paths and the current cursor screen position to the resident ClovePet instance over a local Named Pipe, rather than hooking Desktop `SysListView32` icon coordinates.

## Considered Options

- **Desktop icon coordinate hooking (`SysListView32`)**: Only works for files on the Desktop, breaks frequently across Windows 11 builds, DPI scaling, and desktop customization tools, and requires invasive cross-process memory reads.
- **Context menu + Named Pipe IPC + Drop-to-Pet**: Works uniformly across both Desktop and File Explorer directories, incurs zero background polling or Explorer memory overhead, and provides exact cursor coordinates so the Pet can run/pounce to the click location for its skill animation.

## Consequences

- Context menu integration will roll out in two phases: an unsigned `HKCU` registry menu during development, followed by a signed MSIX Sparse Package + COM `IExplorerCommand` for native top-level Windows 11 modern context menu integration at release.
- ClovePet must run as a single resident instance hosting a lightweight Named Pipe listener.

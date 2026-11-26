---
status: accepted
---

# Event-Driven Win32 Window Perception with Zero-Poll Idle

We use Win32 `SetWinEventHook` to maintain an in-memory `Desktop Snapshot` updated only when desktop windows actually move, resize, change focus, minimize, restore, or open/close, rather than polling `EnumWindows` every frame.

## Considered Options

- **Per-frame `EnumWindows` polling**: Simple to implement, but enumerating all top-level windows and querying DWM attributes 30–60 times per second causes constant background CPU churn that violates our <1% idle CPU target.
- **Event-driven `SetWinEventHook` + targeted low-frequency sync**: Zero polling while the Pet is idle or sleeping; when the Pet is actively climbing or anchored to a specific window, only that single window handle is queried at 10–15 Hz for tight visual alignment.

## Consequences

- Hidden or cloaked Windows 11 UWP windows must be filtered via `DwmGetWindowAttribute` (`DWMWA_CLOAKED`) when updating the snapshot.
- Hook callbacks must remain lightweight and non-blocking, marshaling updates safely onto the main loop.

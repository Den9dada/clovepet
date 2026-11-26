---
status: accepted
---

# Tight-Fit Floating Window and GL Compatibility Renderer

We chose a tight-fit floating window (sizing the main Godot window to wrap only the Pet and its local effect area, moving the OS window across screens) paired with the `GL Compatibility` renderer and dynamic frame-rate scaling, rather than a fullscreen transparent overlay on `Forward Plus (D3D12)`.

## Considered Options

- **Fullscreen transparent overlay (`Forward Plus / D3D12`)**: Simpler global 2D physics and fullscreen particles, but allocates a full virtual-desktop transparent framebuffer whose VRAM, DWM compositing bandwidth, and GPU usage scale poorly on 4K and multi-monitor Windows setups.
- **Tight-fit floating window (`GL Compatibility`)**: Constant, minimal VRAM and DWM compositing footprint regardless of monitor count or resolution, aligning with ClovePet's primary goal of <1% CPU, <2% GPU, and <100 MB RAM while idle.

## Consequences

- Cross-screen or large-area effects (such as speech bubbles, radial menus, or remote VFX) must be hosted in lightweight, on-demand auxiliary popup windows rather than drawn on a single fullscreen canvas.
- Godot 4.7's `project.godot` must be switched from the default `Forward Plus` renderer to `GL Compatibility`.
- If a future 3D Avatar requires advanced lighting beyond `GL Compatibility`, rendering backend selection will be revisited as an opt-in mode rather than paying the cost upfront for 2D/pixel-art users.

# VS GamePad Controls

Client-side Vintage Story mod that adds basic PlayStation-style gamepad controls.

## Controls

- Cross: jump
- Circle: toggle sitting
- Square: drop one item from the active hotbar slot
- Triangle: toggle inventory, including creative/storage inventory closing
- L1 / R1: cycle hotbar slot
- L2 / R2: right/left mouse
- Options: escape menu
- D-pad up: cycle camera mode
- D-pad down: screenshot
- Right stick: mouse/camera movement

## Build

This project expects Vintage Story 1.21.6 to be installed at:

```text
/home/tamsynn/.local/share/vintagestory
```

Build and package the mod with:

```bash
dotnet build --no-restore
```

The build target writes `gamepadcontrols.zip` to the local Vintage Story Mods folder.

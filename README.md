# AutoRetargetter

Retarget Sekiro animations from one character to another and export game-ready Havok 2016 `.hkx` files.
You don't need the Havok SDK, an FBX round trip, or 3ds Max.

Load a source and a target character (anibnd/chrbnd). The tool maps the bones, previews both skinned
meshes side by side, and writes a `.hkx` you can drop straight into the target's anibnd.

## Features

- **Auto bone mapping.** Bones are matched by exact name, then by case-insensitive, normalized and
  fuzzy name. Fuzzy matches stay on the same side and need a compatible parent. You can edit any row
  by hand and save the mapping as a preset.
- **Retargeting that matches the manual workflow.** Rotations are copied parent-local (world space
  where the parents differ). Bone lengths are the target's own; the root chain is scaled by the
  hip-height ratio. Unmapped bones (weapons, wires, storage) come from a base animation of the target.
- **Per-bone base pose.** Select bones in the Bone Mapping table and make them follow any animation
  of the target (a held frame of your choice, played alongside or looped from a start frame) instead
  of the retargeted motion, for the whole animation or only a frame range (blended in and out).
  Useful when a limb looks odd after retargeting but natural in one of the target's own animations.
- **Per-bone scale.** Resize any bone (and its mesh and children), e.g. a shorter `L_Yari`. Hidden
  props stay hidden.
- **Weapon visibility is kept.** Props that FromSoftware hides with scale 0.001 / 0.0001 stay hidden.
- **Draw and sheathe.** The target's katana is drawn and sheathed when the source's is (the hand katana
  and the sheathed one, e.g. `Sheath_Katana` / `Katana_Storage`, swap visibility like in the source).
- **Two-hand grip.** Where the source holds the katana with both hands, the target's left hand is put on
  the handle by arm IK (upper arm + forearm, elbow kept on its side), fading in and out.
- **Weapon size.** Keep the target's katana, scale it to the source's katana (lengths measured on both
  models), or use your own scale.
- **Root motion.** Choose keep, extract from a bone, bake into the root, or remove. **Follow rotation**
  moves the Master bone's turn into the root motion yaw, so cameras that follow root motion rotate
  (for example in Souls AI Studio).
- **Elden Ring Nightreign characters.** Players such as `c0000` load with all their animations from the
  split `c0000_aXx.anibnd` files. The animation list can be filtered by TAE category (`a020`, `a030`…).
- **Dark Souls III characters as sources.** DS3's Havok 2014 packfiles are read directly (game files
  unpacked with UXM), so DS3 animations can be retargeted onto Sekiro or Elden Ring characters.
  Exporting to a DS3 character is not supported.
- **Mix characters.** A combo can mix animations of several source characters (e.g. c1310 and c5400 onto
  c7110), each retargeted with its own bone map, plus the target character's own animations played as
  they are.
- **After Effects style editing.** Every sequence item is a timeline layer: drag its edges to trim,
  Alt+drag to slip. Drag any number field left/right to change it.
- **Combo sequences.** Chain several animations, each with its own start/end frame, blend frames and
  loop setting.
- **Pose tweaks.** Click a bone in the viewport and rotate it with sliders or a Blender-style rotation
  gizmo. The change applies to all frames (Absolute) or only to the current frame. Undo/redo works
  for every edit.
- **Viewport.** OpenGL preview with textured FLVER meshes, skeleton overlay, timeline and frame-range
  markers.
- **Export options.** Frame range, FPS resampling, origin reset and batch export. The output is
  `hkaSplineCompressedAnimation` with `hkaDefaultAnimatedReferenceFrame` root motion.
- **CLI.** Commands for inspecting and batch-processing animations (`dump`, `skel`, `compare`, `motion`,
  `retarget`, `seq`, `export`, …).

## Requirements

- Windows 10/11 with the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- A GPU with OpenGL 3.3+
- Sekiro: Shadows Die Twice, used to read `oo2core_6_win64.dll` (Kraken DCX) and the models/textures
  from the game's `chr` folder. Extracted files work too.

## Build & run

On Windows, double-click `build.bat`: it builds into `out\app` and starts the app. From PowerShell:

```powershell
.\build.ps1              # build into out\app
.\build.ps1 -Run         # build and start
.\build.ps1 -Test        # run the unit tests first
.\build.ps1 -Zip 0.3.0   # also package out\AutoRetargetter-v0.3.0-win-x64.zip
```

Or with the .NET CLI:

```bash
dotnet build AutoRetargetter.sln -c Release
dotnet run --project src/AutoRetargetter.App -c Release
```

Run the tests with `dotnet test`. Tests that need game files are skipped when the files are missing.
See [tests/README.md](tests/README.md) to set up `tests/TestData`.

## Quick start

1. **Load source**: the character the animations come from, e.g. `c7110.anibnd.dcx`.
2. **Load target**: the character you want to animate, e.g. `c5400.anibnd.dcx`.
3. Click **Auto-map** and review the bone mapping table. Unmapped rows are highlighted.
4. Pick the source animation and click **Add to sequence**. Add more for a combo.
5. Pick a **base animation** of the target. This is the export template, and the source of pose
   and scale for unmapped bones. Use one that has root motion, e.g. `a000_003000` (if it has none,
   another target animation is used as the template so root motion is still written).
   To give some bones their own base, select their rows, pick an animation and mode next to
   **Base pose:** and click **Follow base**. **Reset base** goes back to the project's base.
6. Check the result in the viewport, then tweak bones if needed.
7. On the **Export** tab, set the frame range, root motion mode and Follow rotation, then click
   **Export**.

You can save the whole setup (characters, mapping, sequence, tweaks, export options) as an `.arproj`
project.

## Project layout

| Path | What it is |
|---|---|
| `src/AutoRetargetter.Core` | All logic: HKX read/write, skeletons, retargeting, sequencing, export, FLVER/textures |
| `src/AutoRetargetter.App` | WPF desktop app + OpenGL viewport |
| `src/AutoRetargetter.Cli` | Command-line tools |
| `tests/AutoRetargetter.Tests` | xUnit tests |
| `external/SoulsAssetPipeline` | Havok tagfile library and SoulsFormats (third party) |

[ARCHITECTURE.md](ARCHITECTURE.md) covers the internals and the Sekiro file-format notes.

## Credits

- [SoulsAssetPipeline / SoulsFormats](https://github.com/Meowmaritus/SoulsAssetPipeline) by Meowmaritus
  et al. (Havok tagfile library, BND/DCX/FLVER/TPF)
- AnimationMirror2016, for the patched Havok 2016 binary writer
- [OpenTK](https://opentk.net/), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)

## License

GPL-3.0, because the project includes SoulsAssetPipeline (GPL-3.0). See [LICENSE](LICENSE).

Sekiro and its assets belong to FromSoftware / Activision. This repository does not include game files.

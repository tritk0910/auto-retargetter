# AutoRetargetter — architecture

Retargets Sekiro (Havok 2016, `TAG0` binary tagfile, `SDKV 20160200`) animations between
characters, combines animations into combo sequences, and writes game-ready `.hkx` files.
No Havok SDK, no FBX round trip.

## Projects

| Project | Target | Role |
|---|---|---|
| `src/AutoRetargetter.Core` | net9.0 | All logic. Compiles the Havoc tagfile library (SoulsAssetPipeline, GPL-3.0) from `external/` with a patched binary writer (`HavocPatched/`, from AnimationMirror2016). References `external/.../SoulsFormats` for BND4/DCX/FLVER. |
| `src/AutoRetargetter.App` | net9.0-windows (WPF) | Desktop UI + OpenGL viewport. |
| `src/AutoRetargetter.Cli` | net9.0 | Analysis / batch commands (`dump`, `skel`, `compare`, `track`, `motion`, `retarget`, `seq`, `chr`). |
| `tests/AutoRetargetter.Tests` | net9.0 xUnit | Tests on `tests/TestData` (+ game files when installed). |

## Pipeline (Core)

```
CharacterAssets.Load(anibnd | chrbnd | folder | skeleton.hkx [, compendium])
   → Skeleton, compendium, animation list, FLVER bytes (from chrbnd next to the anibnd)
AnimationClip (Frames[frame][bone] parent-local BoneTransform, RootMotion samples x,y,z,yaw)
   ├─ Sequencer.Build(SequenceEntry[])          combo: start/end frame, blend frames, weight, loop
   ├─ BoneMapper.AutoMap(src, dst) → BoneMap    exact → ignore-case → normalized → fuzzy (same side, compatible parent)
   ├─ Retargeter.Retarget(clip, dstSkel, map, RetargetOptions{BaseAnimation, BaseMode, HeightScale})
   ├─ PoseAdjuster.Apply(clip, Adjustments)     manual rotation tweaks: absolute (all frames) or one frame
   ├─ ClipProcessor.Process(clip, ExportOptions) trim → resample fps → root motion → origin
   └─ HkxExporter.Export(clip, templateHkx, compendium, out)
        template = a vanilla animation of the TARGET character (the "base animation");
        its graph/types/compendium reference (TCRF) are kept, data/binding/root motion replaced.
RetargetProject = façade over all of the above + JSON save/load (.arproj).
FlverModel.Load(flverBytes, skeleton) = CPU mesh for preview; bone indices already mapped to skeleton bones.
```

### Retarget rules (validated against a manual 3ds Max/Havok retarget of c7110 → c5400)
* Rotation `Local` (copy parent-local rotation) is what the manual workflow produces for bones with
  matching parents (≈0.1° difference). `World` is used automatically when the mapped parents differ.
* Translation `Target` (keep target bone lengths) for everything except the root chain (Master and its
  direct children, e.g. foot IK targets / Root), which use `SourceScaled` (× hip-height ratio).
* Unmapped target bones (weapons, wires, storage…) come from the base animation (`BasePoseMode`).
* The manual workflow left helper bones (twist, knee, skirt…) at rest; we transfer them. Set a bone to
  `RotationMode.Base` to reproduce the old behaviour.
* When the user edits a mapping row, set `Match = MatchKind.Manual` so presets/refresh keep it.
* Scale = weapon visibility. FromSoftware hides props with scale 0.001 / 0.0001 (e.g. c5400 `L_Yari`,
  `Katana_Storage`, `world_Yari`). Scale always comes from the target's base animation (also in
  `ReferencePose` mode); `CopyScale` (off by default) copies source scale, but bones hidden in the base
  animation, or hidden in the source, never change visibility (`KeepHiddenBones`).

### Output format
`hkaSplineCompressedAnimation`, one track per skeleton bone, 256 frames/block, degree-1 splines with one
control point per frame (exact through every frame), positions/scale 16-bit, rotations THREECOMP48.
Root motion: `hkaDefaultAnimatedReferenceFrame`, one sample per frame, re-based to 0 at frame 0.
Sample = (x, y, z) in the clip's start frame + yaw (radians around +Y), the DS Anim Studio / SAP convention.

### Follow rotation (`ExportOptions.FollowRotation`)
Vanilla Sekiro animations turn the character with the `Master` bone and keep the root motion yaw at 0
(e.g. c7110 a000_003008: Master turns +15°, a000_003026: +1070°). Follow rotation takes the bone's yaw
relative to frame 0 (swing-twist around +Y, unwrapped), adds it to the root motion yaw and pre-rotates the
root bones by the inverse: world pose is unchanged, but the root motion (and a camera following it) turns.
Retargeting already keeps the turn (Master rotation copied, root motion cloned).

## Sekiro file notes
* Vanilla `.hkx` reference `cXXXX.compendium` (inside the anibnd) → loading needs it.
* Vanilla `.dcx` in `chr\` use Kraken → `oo2core_6_win64.dll` from the Sekiro folder (`OodleLocator`).
* Model: `cXXXX.chrbnd.dcx`, looked up next to the anibnd, then in the game's `chr` folder (mod folders
  often only contain the anibnd).
* Textures (preview): FLVER material → `mtdllmaterialbnd.mtdbnd.dcx` (texture paths, `g_AlphaRef`) →
  DDS in `chr\cXXXX.texbnd.dcx` (the chr id from the texture path, e.g. c5409 for c5400) or
  `parts\common_body.tpf.dcx` (FC_A_0000_*). Uploaded compressed (BC1/BC7) to the GPU (`TextureLibrary`).
* `a000_003026` etc.: `aXXX_YYYYYY` naming; anibnd IDs `1000000000 + YYYYYY` for a000.

### Mixed sequences (`SequenceItem.FromTarget`)
A sequence item can be an animation of the TARGET character, played as is. When the sequence has one,
`BuildRetargetedRaw` puts every item on the target skeleton first (source items retargeted whole, target items
unchanged) and bakes the combo there; without one it bakes on the source skeleton and retargets once, as
before. `BuildSourceClip` gives target items a stand-in on the source skeleton (the nearest source item's
pose, held) so the source preview stays frame-aligned. `Sequencer.Layout` / `RetargetProject.SequenceLayout`
give each item's output frames and clip frames with the same timing as `Sequencer.Build`; the timeline
draws one layer per item from it (trim edges, Alt = slip; the frame scale is frozen during a drag).

### Pose adjustments (`PoseAdjuster`, `RetargetProject.Adjustments`)
Manual rotation tweaks on the retargeted clip, saved in the .arproj and applied by `BuildRetargeted`
(so preview and export use them; `BuildRetargetedRaw` is the clip without them). Each tweak: bone, Euler
degrees (X→Y→Z), space (Local = bone axes, World = model axes around the bone pivot) and `Frame`
(null = absolute, all frames; otherwise only that frame of the retargeted clip, stacked on the absolute one).
Batch export does not apply them (they belong to the current animation).
The app re-applies tweaks on the cached raw clip without re-retargeting. Viewport picking
(`ViewportPicker`): joints within 18 px; an isolated joint under the cursor wins, otherwise the bone whose
descendants cover the clicked area (face → Face_Root/Head, hand → Hand); unmapped/hidden bones rank last;
clicking the same spot cycles; `[` / `]` = parent / first child.

### Undo / gizmo (app)
`MainViewModel.Undo.cs`: snapshot undo (JSON of Adjustments, BoneMap, Export, Retarget) recorded before each
edit; same-key edits within 1.2 s and gestures (gizmo drag, bulk mapping edits) are one step; cleared on
new/open project. Sequence edits are undoable too; character loading is not.
`RotateGizmo`: three rings (Local = bone axes, World = model axes carried through export yaw) + sphere
outline, 85 px on screen. Dragging along the grabbed ring's screen tangent: one ring radius ≈ 1 rad
(Ctrl = 5° steps, Esc = cancel). The rotation is composed into the adjustment being edited (absolute or
frame key) and stored back as Euler degrees (`PoseAdjustment.ToEulerDegrees`).

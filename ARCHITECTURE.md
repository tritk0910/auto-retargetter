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
  direct children, e.g. foot IK targets / Root), which use `SourceScaled` (× hip-height ratio). The
  lengths come from the base animation's first frame when there is one: weapon bones have a meaningless
  reference-pose offset (c7110 `R_Katana` sits 1.7 m from `R_Hand` in the reference pose; the grip offset
  of ~0.1 m only exists in animations).
* Unmapped target bones (weapons, wires, storage…) come from the base animation (`BasePoseMode`).
* Per-bone base: `BoneMapEntry.BaseAnimation` / `BaseMode` / `BaseFrame` (null = the project's / frame 0) give a
  Base bone its own target animation, play mode and start frame (FirstFrame holds it, FollowTime / Loop play from it), loaded through `RetargetOptions.ResolveBaseAnimation`. Scale (visibility)
  still comes from the project's base animation. The left-hand grip IK is skipped when the left hand,
  forearm or upper arm follows a base pose. Saved in projects and presets.
* Base frame range: `BaseFrom` / `BaseTo` / `BaseBlend` limit a bone's own base to those output frames.
  `Retargeter.ApplyBaseRanges` runs on the finished clip (`RetargetProject.WithBaseRanges`, after the sequence
  is built, so frames are the timeline's; per animation in batch export): slerp/lerp towards the base pose with
  weight 1 inside the range, smoothstep over BaseBlend frames outside. The base animation's time starts at
  BaseFrom. Ranged bones keep their rotation mode (a Base bone gets back its auto-map mode) and are skipped
  by the per-frame own-base logic.
* Same skeleton with "pass through" on: `Retargeter.PassThrough` copies the source animation unchanged except
  bones set to `RotationMode.Base`, which take their (own or project) base pose. Auto-map never sets Base on
  a same-skeleton map, so an untouched map is still an exact copy.
* Per-bone scale: `BoneMapEntry.Scale` multiplies the bone's scale after everything else (weapon visibility
  included), only while it is visible (`IsHidden`), so stored / sheathed props stay hidden. Pass-through
  applies it and the weapon scale too.
* Export template: when the base animation file has no `hkaDefaultAnimatedReferenceFrame` (58 of c7400's
  157 animations, e.g. `a000_000000`), `ExportTo` uses another target animation that has one.
* The manual workflow left helper bones (twist, knee, skirt…) at rest; we transfer them. Set a bone to
  `RotationMode.Base` to reproduce the old behaviour.
* Bones whose rest orientation differs by more than 30° and whose parents differ use `WorldDelta` (copy
  the change from rest), and their children `World`: Sekiro `Jaw`, bow helpers, and the Elden Ring hip
  carrier below. `Source`/`SourceScaled` translation is measured from the source bone the target parent maps
  to, so it also works when the source has extra bones in between.
* Hip carrier: Sekiro `Master → Root → Pelvis/Spine`, Elden Ring / Nightreign `Master → RootPos → Pelvis`
  and `RootPos → RootRotY → RootRotXZ → Spine`. Auto-map maps the target carrier to the bone the source
  spine hangs off (`Root ← RootRotXZ`, `RootPos ← Root` the other way), marked fuzzy. Without it the hips
  never move up or down (crouches float).
* A source bone without a track in the clip (Elden Ring partial animations: 42 of 150 bones in c0000
  a000_027060, no fingers / helpers) is treated as unmapped: the target bone comes from the base
  animation instead of the source's reference T-pose. A combo with such items is retargeted item by item.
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

### Elden Ring Nightreign / split anibnds
* Players (`c0000`) keep the skeleton and the TAE files in `c0000.anibnd.dcx` and the animations in
  `c0000_a0x … c0000_a9x`, `c0000_a00_hi/md/lo.anibnd.dcx`, each with its own compendium (`a0x.compendium`…).
  `CharacterAssets.LoadBnd` reads them all (an animation in several keeps the first: hi before md before lo)
  and stores the compendium per animation (`AnimationSourceFile.Compendium`; export uses
  `CompendiumPathFor(template)`). Giving one of the split files loads the main one.
* TAE category = the `aXXX` prefix (`AnimationSourceFile.Category`): `a20.tae` (TAE id 2020) holds the
  `a020_*` animations. The app filters the animation list by it.
* The c0000 chrbnd FLVER has bones only (the body is in `parts`), so the viewport shows the skeleton.
* Nightreign ships `oo2core_9_win64.dll`; `OodleLocator` accepts 6, 8 or 9.

### Dark Souls III / Havok 2014 packfiles (`Havok/Packfile.cs`)
* DS3 hkx files are binary **packfiles** (`57E0E057 10C0C010`, `hk_2014.1.0-r1`, 64-bit little-endian), not
  tagfiles, and Havoc only reads tagfiles. `Packfile` reads the `__data__` section with its local / global /
  virtual fixups and reads objects at the fixed hk2014 x64 member offsets: `hkaSkeleton`, `hkaAnimationBinding`,
  `hkaSplineCompressedAnimation` (same spline data as 2016, decoded by `SplineCodec`),
  `hkaInterleavedUncompressedAnimation`, `hkaDefaultAnimatedReferenceFrame`. It produces `Skeleton` /
  `AnimationClip` directly; `CharacterAssets`, `Skeleton.Load` and `AnimationClip.Load` pick it by the magic.
* Read only: a DS3 character can be a source. `ExportTo` refuses a packfile template (target) with a clear message.
* Checked: every animation of c0000 (4237, split anibnds), c5280 and a dozen other DS3 characters decodes.

### Blend window (timeline / sequence grid)
* TAE-style: item i blends in over output frames [from, to]. `from` = item i's start on the timeline = the
  previous item's end (the previous item plays alone before it, and keeps playing past its end frame during the
  blend, drawn as a fading tail in its row); `to` = `BlendEnd`. `MainViewModel.SetBlendWindow` sets the previous
  item's `EndFrame` (`prevSeg.ClipFrame(from)`) and this item's `BlendFrames` (`(to - from) / seg.Scale`); neither
  moves the previous item's start or changes this item's scale, so the segments stay valid during a drag.
  Clamped by `TimelineSegment.ClampBlend` (at least one frame of the previous item, not past its clip end unless
  it loops, at most this item's played length).
* Timeline: the blend bar is the upper part of the row; drag its left edge (the right edge stays put), its right
  edge, or the bar (both). The grid's Blend / → columns edit the same frames.

### Mixed sequences (`SequenceItem.FromTarget`)
A sequence item can be an animation of the TARGET character, played as is. When the sequence has one,
`BuildRetargetedRaw` puts every item on the target skeleton first (source items retargeted whole, target items
unchanged) and bakes the combo there; without one it bakes on the source skeleton and retargets once, as
before. `BuildSourceClip` gives target items a stand-in on the source skeleton (the nearest source item's
pose, held) so the source preview stays frame-aligned. `Sequencer.Layout` / `RetargetProject.SequenceLayout`
give each item's output frames and clip frames with the same timing as `Sequencer.Build`; the timeline
draws one layer per item from it (trim edges, Alt = slip; the frame scale is frozen during a drag).

### Several source characters (`RetargetProject.Sources`, `SequenceItem.SourceIndex`)
A project has one or more source characters (`SourceSlot`: path, compendium, bone map, height scale). In the
`.arproj` the first keeps the original fields (`SourcePath`, `SourceCompendium`, `BoneMap`,
`Retarget.HeightScale`) and the others are in `ExtraSources`, so older projects load unchanged.
`ActiveSource` is the one being edited: `Source`, `BoneMap`, `LoadSource`, `AutoMap`, `SameSkeleton` and
the app's Source panel / Bone Mapping tab / height scale / batch export refer to it. Building uses each
item's own source: a sequence with items of any source but the first is "mixed" (every item retargeted with
its own character's map, then baked on the target skeleton). `BuildSourceClip(i)` gives each used source an
aligned preview clip; the viewport draws the source of the item playing at the current frame, and picking one
of its bones switches the mapping tab to that source. Removing a source removes its items and clears undo.

### Weapon: two-hand grip and size (`WeaponFit`, `RetargetSettings.LeftHandGrip/WeaponSize`)
`R_Katana` is a child of `R_Hand` on every sword user, so the right hand always holds it. The left hand is
not attached: with different arm lengths it drifts off the handle. After retargeting a clip,
`WeaponFit.ApplyLeftHandGrip` looks at the SOURCE: a frame is a grip when the left wrist is within 0.15 m
(fading out by 0.25 m) of the weapon's X axis over the handle. The weight is closed and blurred over a few
frames. On grip frames the target's left hand goal is the source's wrist offset in weapon space (along
the blade × target/source weapon length incl. the weapon scale, across it × height scale), and its
orientation relative to the weapon is the source's. Two-bone IK on the hand's parent and grandparent
(forearm, upper arm) keeps the elbow in its current bend plane.

Weapon length = extent along the longest bone-space axis of the vertices skinned (≥ 0.5) to the weapon bone
in the character's FLVER (1st..99th percentile; c7110 1.84 m, c1310 1.68 m, c5400 1.28 m), measured once
per character. `MatchSource` multiplies the target weapon bone's scale by source/target length (hidden stays
hidden). The katana mesh is skinned to that bone, so the game should scale it too (not yet checked in game).

Draw / sheathe (`WeaponVisibilityFromSource`, on by default): the game swaps the katana in the hand
(`R_Katana`) and the sheathed one (c7110 `Sheath_Katana`, c5400 `Katana_Storage`; `WeaponFit.StorageBones`
finds them by name) with scale 1 / 0.001. Scale otherwise comes from the base animation, which never
changes, so these bones take the source's visibility instead (× the weapon scale). A source without a
sheathed bone (c1310) gives the target's sheathed bone the opposite of its hand katana.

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

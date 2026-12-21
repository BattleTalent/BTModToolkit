# Generic Retarget Preview

Unity 2020.3 editor prototype for Generic-to-Generic rotation and fixed
parent-local position retargeting.

## Open

Use **Tools > Mod Toolkit > Generic Retarget Preview**.

## Source Body Definitions

1. In ProjSAO, select `Assets/Resources/CharacterGen/Goat_Meme.prefab` (or another
   complete native character).
2. Use **Tools > Mod Toolkit > Retargeting > Export Source Body Definition**.
   Save the JSON file. This reads the prefab without spawning a character or
   changing its skeleton.
3. Import the JSON into MTK, preferably under an editor-only folder such as
   `Assets/Editor/RetargetSources/`.
4. Assign it to **Source Definition** in Generic Retarget Preview.

The exporter reads the native muscle table and resolves animation counterparts.
Required flags and reasons come from GenericCharacterSetup's runtime contract,
not a separate hardcoded MTK list. Optional bones are not all marked mandatory.

The window separates **Required Body Mappings**, **Optional Body Mappings** and
**Additional Animation Mappings**:

- Fixed Source paths are read-only and use complete model-relative paths.
- Click a body name to locate it in both models. This distinguishes `GOAT_` from
  its coincident child `GOAT_ Pelvis`.
- Click **Choose Target** to search target paths, or select a target joint and
  click **Assign Selected** on the desired row.
- Status is **Ready**, **Missing** or **Invalid**. Hover to see the issue or
  requirement reason.
- The warning below the body table lists each unresolved required muscle ID and
  its specific issue, without requiring a hover. Target conflicts show both
  mapping labels, entry numbers and full source/target paths; missing or invalid
  paths name the exact bone and skeleton scope. Selecting an invalid body row
  also displays its diagnostic inline. **Check For Publish** uses the same
  details before reporting general animation-mapping errors.
- Old mappings are matched by source path. Assignments update the original
  entry, retaining its label, weight, rotation and position offsets.
- Unassigning disables a mapping without discarding its calibration.
- **Show All Mappings (Advanced / Duplicate Repair)** exposes underlying
  entries for manual duplicate repair. Fixed Source paths remain read-only.
- Incomplete drafts can be saved. **Check For Publish** fails until a valid
  definition and all required mappings are present. It does not build/export
  assets or certify physical/gameplay behavior.
- The definition reference is editor-only. `RetargetProfile.mappings` remains
  the single runtime mapping table.

The Source Model must contain the exported required paths. Extra FBX visual
nodes are allowed. Missing paths indicate the wrong model or root scope.
Overlapping joints open a candidate menu instead of silently selecting a parent.

Definitions use schema version 1 and setup contract `GenericQuadrupedV1`.
Unknown versions, duplicate muscle IDs/paths and invalid relative paths are
rejected. Re-export after changing the native source skeleton or setup policy.

## Animation Preview

1. Assign a source model asset and a target model asset from the Project window.
   Imported FBX models are recommended. Prefabs are accepted, but only their
   transforms, mesh filters, mesh renderers and skinned mesh renderers are copied.
   Scripts, Animators, physics components and animation events are not executed.
2. Select an optional source Generic animation clip.
3. Keep **Sampling Root** at Model Root unless the clip's Transform paths are
   relative to a nested object. Missing curve paths are reported before playback.
4. Set **Source Skeleton** and **Target Skeleton** to restrict mappings and bone
   overlays. These are independent of the animation sampling root.
5. In **Reference Pose** mode, align both animals' facing directions using
   **Character Orientation**. This changes a unit-scale preview alignment parent,
   not the original model or its importer.
6. Select bones in the dropdowns or click their projected joints. Adjust both
   **Local Position** and **Local Rotation** if the target joint is too high or
   too low. Capture the source and target poses after editing. Local Position is
   parent-local reference calibration; it is not automatic Goat bone-length
   conversion.
7. Use **Add Selected Pair** to map bones. **Suggest Names** adds only unique
   normalized-name matches; it does not infer anatomy. Inspect every suggestion.
8. Select a mapping to expose **Target Local Position Offset**. Use this for a
   fixed playback correction such as `(0, 0.08, 0)` when a target joint remains
   low after retargeting. The offset uses target-parent local axes, is multiplied
   by mapping weight, and is applied from the saved reference position every
   evaluation, so it does not accumulate.
9. Leave Reference Pose mode, play or scrub the source clip, and inspect the
   target. The optional target-local rotation offset is applied after the
   calibrated reference rotation. Position offsets use the same fixed-reference
   rule. Weight zero leaves both offsets inactive.
10. Use **Check**, then **Save** or **Save As**. Place `DogRetargetProfile.asset`
   under `Assets/Build/<Mod>/CharacterProfiles/`. The address helper adds the active prefix,
   producing `Character/Profiles/WMD_DogRetargetProfile` for prefix `WMD_`.
   In RoleModInfo set `retargetProfile` to `WMD_DogRetargetProfile`, without the
   path or extension. The game loads it on demand rather than storing a direct
   Object reference.

Drag either preview to orbit both cameras together. Scroll over either preview
to zoom that panel independently; each panel frames its own model bounds so
source and target bones stay easy to inspect even when model sizes differ.
Frame Both resets the shared orbit and both panel zoom levels.

## Safety And Lifetime

- Rendering occurs in an isolated preview scene, not the user's scene.
- Visual hierarchies are rebuilt without instantiating gameplay behaviours.
- Skin bone references point to preview bones, never to source-asset bones.
- Each evaluation restores both complete reference transform snapshots before
  sampling and solving. Scrubbing is independent of the previous evaluation.
- Bone and model scales are preserved. Animated source scale is ignored.
- Reference local positions and fixed target local position offsets are
  supported. Animated source position curves are intentionally not transferred;
  root displacement remains controlled by the in-place option.
- The runtime profile type contains only paths, poses, mappings, offsets and
  weights. Editor-only model and preview-clip references are excluded from the
  runtime class layout.
- Source root displacement is locked by default. Turning off the lock displays
  source displacement but does not transfer translation to the target.
- Closing the window, compiling scripts, or entering Play Mode releases preview
  objects and update callbacks. An unsaved draft is retained in Unity SessionState
  for the current editor session; save a profile for durable storage.
- Saved configurations use model-relative Transform paths. Duplicate sibling
  names and names containing `/` are rejected as ambiguous.
- Missing mappings are reported and skipped so they can be repaired in the UI.
  Duplicate target writers are also reported; the first valid writer is used.

## Solver

For each mapped joint, calibration records the source and target reference
rotations in a common character frame. At evaluation:

```text
sourceDelta = sourceCurrent * inverse(sourceReference)
targetDesired = sourceDelta * targetReference * targetLocalOffset
```

These expressions are in calibrated character space, not raw local Euler angles.
The driver converts desired rotations back to world space and writes targets in
parent-first order. It snapshots all source rotations before writing targets.
The runtime-independent core lives in `Scripts/Retargeting`; the editor owns
preview objects, sampling, reference-pose capture, UI, and disposal.

## Scope

This prototype does not provide IK, ground contact, foot locking, automatic
chain-length reconciliation, animated non-root position transfer, root-motion
translation, animation export, or dynamic ragdoll/physics simulation. The
game-side `GenericCharacterSetup` now creates a target physical character using
the native game's muscle system. The editor preview remains animation-only.
The old direct Anim-to-Ragdoll pose copier is no longer used by the
Generic NPC setup.
Extra unmapped joints
keep their reference local pose and follow mapped ancestors. A mapping between
two animal rigs still requires anatomically corresponding joints and compatible
reference stances. Non-uniform/negative scale and shear need separate testing.

## Generic NPC Physics

The game uses native source muscle IDs and the retarget mappings to construct
the target ragdoll. It requires mappings for pelvis, spine, head, and all major
four-limb joints, including both forearms. Missing required physical mappings
produce a clear generation error instead of leaving the native source body in
the template.

For overrides, use **Create > Generic Ragdoll Profile** and save
the asset under the same `CharacterProfiles/` folder. Set RoleModInfo's optional
`genericRagdollProfile` to its prefixed name. It controls target muscle paths,
masses, capsule radius ratios, joint angular limits and optional target IK.
Leave the field empty for automatic target-sized physics. IK is disabled by
default. Physics, contact, grabbing, death and recovery require game testing.
Source transforms, target animation transforms and target physical transforms
remain independent; the source contains no native ragdoll.

## Character Profile Folder

Store RetargetProfile, GenericRagdollProfile and AIPreset assets together under
`Assets/Build/<Mod>/CharacterProfiles/`. AddressableHelper maps this folder to
`Character/Profiles/`, with the active mod prefix applied to asset names.
RoleModInfo's retargetProfile and genericRagdollProfile remain short prefixed
names without a path or extension. aiPreset remains a direct asset reference;
moving the asset with Unity preserves its GUID and existing role/Lua references.
Only ItemInfoConfig and other entry configuration belong in Config/.

Use **Tools > Mod Toolkit > Migrate Character Profiles** to move legacy Retarget
folders and character profile assets from Config through Unity's AssetDatabase.
The tool refuses destination collisions, preserves GUIDs, refreshes registered
Addressables, and reports moved assets and addresses under
`work/character-profiles/migration-report.json`. Rebuild affected mod bundles
after migration: old catalogs still contain the previous resource addresses.

## Validation

Use **Tools > Mod Toolkit > Retargeting > Run Validation**, or:

```text
Unity.exe -batchmode -nographics -quit -projectPath <ModProj>
  -executeMethod CrossLink.EditorTools.Retargeting.RetargetPreviewValidation.RunBatch
  -logFile <log>
```

The suite verifies reference identity, differing joint axes, parent-first writes,
unchanged target bone lengths, repeatability, display-frame independence,
zero weights, invalid paths, visual-only FBX cloning, clip scrubbing, root lock,
profile serialization, and source-asset/scene isolation. The existing
`Toolkit/Prefabs/Skin/Warrior_Rig.fbx` is used read-only as a geometry fixture,
with an in-memory synthetic Generic clip. No test model or clip is imported.
Results are written outside Assets to `work/retarget-preview/validation.json`.

The synthetic tests do not establish Goat gameplay compatibility. Real Goat
source animations and the intended target animal still need visual review.

`RetargetPreviewValidation.RunGraphicsBatch` additionally renders both models
and writes `work/retarget-preview/source-target.png`; run without `-nographics`.

`RetargetPreviewWindowSmoke.RunBatch` opens a test window, verifies real GUI
repaints in reference and animated modes, closes it, and exits the editor.
Run without `-quit` and without `-nographics`. It restores the previous draft
SessionState and writes `work/retarget-preview/window-smoke.json`.

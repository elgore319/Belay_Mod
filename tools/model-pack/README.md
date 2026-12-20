# Packed models (detailed teammate looks)

The mod can draw a look with a detailed, rigged model instead of the built-in climber geometry
(`Players/Avatar/PackedModel.cs`, posed by `GameModelAvatar` like the game's own models). The original
built-in models stay: `Avatars/NewModels = false` in the mod's config switches back to them, and any look
without a packed model keeps its built-in one.

1. Make a rigged humanoid GLB (e.g. Meshy image-to-3D from the reference renders, then Meshy's auto-rigger).
   Reference renders: `tools/avatar-preview` with `LOOK=<n>`, figure `apose`, `FLAT=1`.
2. Pack it: `python3 -I glb_to_crew.py model.glb ../../src/Belay/Models/<name>.crewmodel --tex 256`
   (`<name>` from `LoreLooks.PackedName`: climber, researcher, maintenance, pier-worker, scavenger, expedition,
   infested). The packer renames the rig's bones to fixed names and fails if it can't find arms, legs or hips.
3. Preview: `THREE_PATH=.../three.min.js node render_packed.js <name>.crewmodel out.png` (same camera and
   lights as the built-in climber previews).
4. Build: every `src/Belay/Models/*.crewmodel` is embedded in the DLL.

Packed models ignore the outfit color swatches and headgear picks (their colors are in the texture).

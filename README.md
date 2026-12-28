# Vulcan

Vulcan is a runtime part-welding plugin for Kerbal Space Program (1.12.5 / Unity 2019.4, with compatibility for KSP Retooled 1.13.1 / Unity 6). In KSP, every part on a vessel is simulated as an independent Unity Rigidbody joined by PhysX joints; vessels with hundreds or thousands of parts become CPU-bound in physics integration, joint solving, and per-part draw calls. 

Vulcan collapses an arbitrary connected subtree of parts in the VAB/SPH into a single native KSP Part while preserving visual fidelity, attachment nodes, colliders, TweakScale Rescaled scaling, part/texture variants (stock, B9PartSwitch, Reforged, Technicolor), procedural meshes, ConformalDecals, unified cabin window lights, and an opt-in set of aggregated functional modules. Welding executes in-session without restarting the game and persists cleanly across restarts as standard GameData assets.

The plugin has no third-party runtime dependencies.

## How To Use

Enable advanced mode of the editor's part catalogue. In it, find an orange tab with an anvil icon. Find an area designated "Vulcan weld zone" at the bottom of that tab. Pick up an assembly you're willing to weld (the root part must have at least one open node) and drop it into that area. Decide on its name, description, editor tabs it should be included in, what nodes to preserve, whether to simplify colliders and what modules to preserve. Weld it. The result should immediately appear in all editor tabs you selected.

As of v0.3.10.0, Vulcan can reliably weld all stock parts except fairings and struts, and virtually all regular modded parts. Please note that while it is possible to preserve a limited selection of the member parts' modules in the resulting weld, animated parts (rollout solar panels/radiators, landing legs, engines) and functional parts (crew spaces, science experiments, panel solar panels/radiators) will lose their animations/functions and become structural dummies. 
Support for the following mods has been verified:

-Retooled 1.13.0;

-B9 PartSwitch;

-TweakScale Rescaled;

-StretchScale;

-Janitor's Closet;

-VABOrganizer;

-kOS and MechJeb2 (welded parts have an option to preserve their respective partmodules);

-Procedural Parts and Procedural Wings;

-Conformal Decals;

-Simple Repaint, Resurfaced, Reforged Redux.

## Core design choice

Prior KSP welding approaches generally either stacked raw MODEL {} nodes in a .cfg (which breaks on variant switches, runtime materials, non-uniform scaling, and procedural parts) or exported a baked monolithic model file (which duplicates stock geometry/textures on disk and loses shader/material fidelity).

Vulcan uses a hybrid declarative blueprint:
standard stock and modded parts are stored as a transform + hierarchy + material diff relative to each source part's partPrefab. No stock geometry or GameDatabase textures are duplicated on disk; source prefabs are cloned and patched at load time.
Procedural geometry and projected decals (which have no static prefab mesh) are serialized into a compact per-part binary mesh archive (.vmesh).
Runtime-generated textures (e.g., Reforged bakes, ModuleConformalText SDF textures) are read back from the GPU, SHA-256 deduplicated, and stored as PNGs under PluginData/vtex/ (avoiding GameDatabase boot preloading).

All blueprint metadata is stored inside a ModuleVulcanWeld ConfigNode on the generated PART config under GameData/zzzzVulcanParts/Parts/.

### TL;DR
Instead of reconstructing the welded part from individual configs, Vulcan captures it directly from Unity's live scene and material state, giving near-automatic compatibility with variants, custom textures, and shaders without duplicating stock assets.

## Credits & Acknowledgements
### Prior Art & Inspiration
Vulcan is a clean-room implementation informed by earlier KSP tooling and prior art:
- **[Weldatron](https://github.com/Phantomical/Weldatron)** by Phantomical — inspiration for runtime editor welding UX and in-session `PartLoader` registration concepts.
- **[Craft2FBX](https://github.com/JonnyOThan/Craft2FBX)** by JonnyOThan — reference for extracting live mesh and material state from KSP's Unity scene graph.

### Testing & Bug Reports
A large number of edge cases and incompatibilities has been tracked down and fixed thanks to the volunteer testers who ran the early versions of the mod in their games and provided log files and feedback:
- *ajay*
- *phuoainfheaus*
- *corrupted*
- *blahaj.mov*

## License

Licensed under the MIT License. See [LICENSE](LICENSE) for details.

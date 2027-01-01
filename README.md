# Sinterweld (formerly Vulcan)

Sinterweld is a runtime part-welding plugin for Kerbal Space Program (1.12.5 / Unity 2019.4, with compatibility for KSP Retooled 1.13.x / Unity 6). In KSP, every part on a vessel is simulated as an independent Unity Rigidbody joined by PhysX joints; vessels with hundreds or thousands of parts become CPU-bound in physics integration, joint solving, and per-part draw calls.

Sinterweld collapses an arbitrary connected subtree of parts in the VAB/SPH into a single native KSP Part while preserving visual fidelity, attachment nodes, colliders, TweakScale Rescaled scaling, part/texture variants (stock, B9PartSwitch, Reforged, Technicolor), procedural meshes, ConformalDecals, unified cabin window lights, and an opt-in set of aggregated functional modules. Welding executes in-session without restarting the game and persists cleanly across restarts as standard GameData assets.

The plugin has no third-party runtime dependencies.

## How To Use

Enable advanced mode of the editor's part catalogue. In it, find a teal tab with a blowtorch flame icon. Find an area designated "WELD ZONE" at the bottom of that tab. Pick up an assembly you're willing to weld (the root part must have at least one open node) and drop it into that area. Decide on its name, description, editor tabs it should be included in, what nodes to preserve, whether to simplify colliders and what modules to preserve. Weld it. The result should immediately appear in all editor tabs you selected.

## Support & Compatibility
As of v0.4.0, Sinterweld can reliably weld all stock parts except fairings and struts, and virtually all regular modded parts. Please note that while it is possible to preserve a limited selection of the member parts' modules in the resulting weld, animated parts (rollout solar panels/radiators, landing legs, engines) and functional parts (crew spaces, science experiments, panel solar panels/radiators) will lose their animations/functions and become structural dummies.

Support for the following mods has been verified:

<details>
<summary><strong>Mod &amp; Part Compatibility</strong> (click to expand)</summary>

| Mod / System | What Support Entails | Limitations / Notes |
| --- | --- | --- |
| **Stock &amp; DLC Parts** *(1.12.5, Making History, Breaking Ground)* | Full visual, variant, collider, drag-cube, physics, resource, attach-node, and radial `stackSymmetry` preservation (incl. engine plates); nested welding; unified cabin window lights (Light action group); posed robotics baked in place; Breaking Ground `Robotics` category support; Career R&amp;D auto-unlock; optional (default OFF) aggregation for lifting surfaces, resource intakes, reaction wheels, unmanned probe control, SAS, antennas, RTGs, active radiators, and cargo inventories. | Struts, fuel lines, and stock procedural fairings are blocked. Unlisted functional modules (engines, control surfaces, wheels, solar panels, actuated robotics, animations, hatches/IVA) are stripped into a static shell. |
| **General Part Mods** *(ReStock, Near Future, SSPXR, HabTech2, OPT, etc.)* | Captured directly from the live render hierarchy (active meshes, transforms, shaders, keywords, textures); animated/skinned parts bake in their current pose. Emits `PART:NEEDS[...]` guards when ModuleManager is installed. | Mod-specific functional modules not listed above are stripped into a static shell. |
| **KSP Retooled (1.13.x / Unity 6)** | Cross-compatible binary; supports Retooled's `PartLoader` signature, texture/icon APIs, and Unity 6 component stripping order. | Compiled against stock 1.12.5 DLLs for dual compatibility. |
| **TweakScale Rescaled** *(+ StretchScale)* | Preserves rescaled visuals, attach nodes, and scaled mass/cost; optionally adds a live `free`-scale TweakScale module so welded parts can be rescaled immediately in-session. | Soft-reflection integration (no hard dependency). |
| **B9 Part Switch** *(+ Firespitter / IFS)* | Captures active mesh, texture, and shader subtypes; filters out B9PS hidden placeholder attach nodes (`radius < 0.05`). | Subtypes are baked static at weld time. |
| **Textures Unlimited / TURD / Reforged Redux / SimpleRepaint / Shabby** | Captures custom shaders, keywords, material parameters, and runtime textures (`PluginData/stex`). Detects runtime-split meshes (e.g., Reforged Redux per-panel splits) and bakes them via `.swmesh`. | Recoloring is baked static at weld time. |
| **Technicolor** | Reads `ModuleTechnicolor` zone swatches applied via Shabby `MaterialPropertyBlock` and bakes `_TC1*`/`_TC2*` properties directly onto welded materials. | Swatches are baked static at weld time. |
| **Deferred Rendering** | Resolves `Deferred` replacement shaders directly and waits for `MainMenu` initialization before rebuilding deferred parts. | — |
| **Procedural Parts** *(+ RO Tanks)* | Bakes procedural meshes and colliders into `.swmesh` with UVs/materials intact; replaces degenerate coplanar mesh colliders with safe box colliders. | Shape is locked after welding. Procedural fairings and CarnationREX variable parts are blocked. |
| **B9 Procedural Wings** | Bakes wing geometry, vertex colors, `uv2`, textures, and colliders to `.swmesh`; defers rebuild until `MainMenu` for late-loaded non-Deferred shaders (`KSP/Specular Layered`); optional lift aggregation with incidence/dihedral support. | Control surfaces are baked static and excluded from lift aggregation. |
| **Conformal Decals** | Captures projected target meshes in double precision with outward surface bias, projection uniforms, render queues, and GPU-only runtime textures (incl. custom text fonts); replays uniforms on spawn and survives nested welds. | Only captures projections onto meshes inside the welded subtree. |
| **SSTU / `.smf` BlendShape Models** | Captures BlendShape weights before baking so inflated/deployed `.smf` parts weld in their active state; detects runtime-instantiated submodels (`SSTUModularPart`) for `.swmesh` capture. | Inflation/animation states are frozen in their welded pose. |
| **MechJeb 2** | Optional (default OFF): preserves a `MechJebCore` module (`MODULE:NEEDS[MechJeb2]`). | — |
| **kOS** | Optional (default OFF): combines all welded `kOSProcessor` units into one processor with summed disk space, best power rates, boot file, and `KOSNameTag` (`MODULE:NEEDS[kOS]`). | Merged into a single processor per welded part. |
| **Janitor's Closet** | Hot-syncs newly welded and deleted parts into JC's filter caches in-session so welds appear immediately in the editor. | — |
| **CraftManager** | Hot-syncs newly welded and deleted parts into CraftManager's part cache in-session so saved crafts load immediately without false missing-part errors. | — |
| **Waterfall** *(+ Stock FX)* | Filters out FX/plume shaders during capture so active exhaust hierarchies aren't baked as geometry. | Plumes are stripped along with engine modules. |

</details>

## Core Design Choice

Prior KSP welding approaches generally either stacked raw MODEL {} nodes in a .cfg (which breaks on variant switches, runtime materials, non-uniform scaling, and procedural parts) or exported a baked monolithic model file (which duplicates stock geometry/textures on disk and loses shader/material fidelity).

Sinterweld uses a hybrid declarative blueprint:
standard stock and modded parts are stored as a transform + hierarchy + material diff relative to each source part's partPrefab. No stock geometry or GameDatabase textures are duplicated on disk; source prefabs are cloned and patched at load time.
Procedural geometry and projected decals (which have no static prefab mesh) are serialized into a compact per-part binary mesh archive (`.swmesh`; legacy `.vmesh` archives remain supported).
Runtime-generated textures (e.g., Reforged bakes, ModuleConformalText SDF textures) are read back from the GPU, SHA-256 deduplicated, and stored as PNGs under `PluginData/stex/` (avoiding GameDatabase boot preloading; legacy `PluginData/vtex/` textures remain supported).

All blueprint metadata is stored inside a `ModuleSinterweld` ConfigNode on the generated `PART` config under `GameData/zzzzSinterweldParts/Parts/` (legacy parts welded with Vulcan under `GameData/zzzzVulcanParts/` remain backwards-compatible).

### TL;DR
Instead of reconstructing the welded part from individual configs, Sinterweld captures it directly from Unity's live scene and material state, giving near-automatic compatibility with variants, custom textures, and shaders without duplicating stock assets.

## Credits & Acknowledgements
### Prior Art & Inspiration
Sinterweld is a clean-room implementation informed by earlier KSP tooling and prior art:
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

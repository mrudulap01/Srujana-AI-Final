# Phase 5: Anatomy & Package Loader Decision

## 1. Comparison: Member 4's `PatientModelLoader` vs Integrated `PackageScopeAnatomy`

| Aspect | Member 4 `PatientModelLoader` (`Assets/Scripts/Simulation/Anatomy/PatientModelLoader.cs`) | Integrated `PackageScopeAnatomy` (`Assets/Scripts/Surgical/PackageScopeAnatomy.cs`) + `PatientModelPackageLoader` |
|---|---|---|
| **Input & Metadata** | Reads `centerlines.json` (`CenterlineFile.Parse`) and `metadata.json` for one chosen `KidneySide` (`Right` or `Left`). | `PatientModelPackageLoader` reads `metadata.json`, downloads/loads all GLBs via `glTFast`, runs `MirrorCheck`, populates `StructurePanel` & `SyntheticDataBanner`. `PackageScopeAnatomy` reads `centerlines.json`. |
| **GLB Loading & X-Flip** | Uses `GlbMeshReader.Read()` directly on `stone_*.glb`, applying `coordinate_system.unity_from_glb` (`(-1, 1, 1)`) **once** and reversing triangle winding when `det < 0`. Does **not** load kidneys/tumour/cyst meshes. | Uses `glTFast >= 4.0` (`ModelLoader`) which imports all GLBs and flips `X` **once** (`(-x, y, z)`). `PackageScopeAnatomy` flips `centerlines.json` points once with `(-x, y, z)`. |
| **Lumen Walls & PathNetwork** | Builds inward-facing `Lumen_Ureter`, `Lumen_<calyx>`, `Lumen_Hub` (via `LumenBuilder`), automatically widens/lengthens calyces containing target stones (`EncloseStone`), registers `LumenGuard.Current` (`ILumenBounds`) so fragments stay inside the lumen, and creates `PathNetwork` + `CenterlinePath`s. | Builds double-sided trimmed tubes + holed pelvis sphere + `PathNetwork`, without `LumenGuard` (`ILumenBounds`) or stone-enclosure widening. |
| **Stones & Fragmentation** | Centres stone mesh vertices on pivot (`bounds.center`), adds convex `MeshCollider`, `StoneInfo`, `StoneBody` (voxel grid for laser damage & Voronoi splitting), sets layer `Stone`, and verifies mesh volume vs `metadata.json` (<= 5% warning) and centroid distance (`<= 2 mm` warning). | Centres stone mesh vertices & adds convex `MeshCollider` on layer `Stone`, without `StoneBody` or `StoneInfo`. |
| **UI & Session Flow** | Draws an IMGUI synthetic banner (`showBanner`) at bottom-left; has no backend/session/structure-panel awareness. | Integrates with `SessionContext`, `StructurePanel` toggles, `SyntheticDataBanner`, `PersistentResearchDisclaimer`, `EndoscopeCameraRig`, and `SimulationSessionRecorder`. |

## 2. Single-Source-of-Truth Decision

In `SurgicalEnvironment`:
1. **`PatientModelPackageLoader` (Member 3 / glTFast)** remains the package orchestrator and owner of **kidney, tumour, and cyst display**, `StructurePanel`, `SyntheticDataBanner`, `MirrorCheck`, and `SessionContext` flow.
2. **Member 4's `PatientModelLoader`** (invoked via a thin adapter inside `PackageScopeAnatomy` when `useMember4Loader == true`, default `true`) is the **single owner** of:
   - The navigable `PathNetwork` and `CenterlinePath` branches (`LumenBuilder`)
   - The navigable lumen wall meshes + colliders (layer `Anatomy`) and `LumenGuard.Current` (`ILumenBounds`)
   - All navigable **stones** on the active kidney side (layer `Stone`, centered pivot, convex `MeshCollider`, `StoneInfo`, `StoneBody`)
3. **No Duplicate Stones or Duplicate Lumen**:
   - After `PatientModelLoader.Load()` builds the stones for the active side, `PackageScopeAnatomy` deactivates (`SetActive(false)`) any matching `LOADED_<stoneId>` GameObjects created by `PatientModelPackageLoader` (as well as any `type == "stone"` root on that active side), so each stone is instantiated and rendered **exactly once** (with `StoneBody` + `StoneInfo`).
   - `PackageScopeAnatomy` does **not** build its own lumen tubes when `useMember4Loader` succeeds, so lumen walls exist **exactly once**.
   - `PatientModelLoader.showBanner` is set to `false` in `SurgicalEnvironment` so it does not duplicate/overlap `SyntheticDataBanner`.
4. **Single X-Axis Flip**:
   - `glTFast` flips kidney/tumour/cyst GLBs once (`(-x, y, z)`).
   - `CenterlineFile.Parse` and `GlbMeshReader.Read` inside `PatientModelLoader` apply `unity_from_glb = [-1, 1, 1]` once under an identity `(0,0,0)` parent `PackageNavigableScope`.
   - No parent transform applies any additional scale or rotation flip.
5. **Fallback Switch**:
   - `PackageScopeAnatomy.useMember4Loader` (`bool`, serialized, default `true`) allows reverting to `PackageScopeAnatomy`'s legacy tube/stone setup if needed, and packages without `centerlines.json` (e.g., `STUDY-TS-EXAMPLE`) skip scope/lumen creation while leaving `PatientModelPackageLoader`'s display intact.

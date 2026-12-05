# Contract 2: Coordinate system (Member 2 ↔ Member 3, Member 1 informed)

**Status:** PROPOSED by Member 2. Member 3 to confirm. Version 1.0.

## Decision: Member 2 bakes the conversion into the GLB

Member 3 receives meshes that already display correctly in Unity. No per-axis fiddling in Unity. The numbers are recorded in `metadata.json` so nothing is implicit.

## The three coordinate systems

| System | Handedness | +X | +Y | +Z | Unit |
|---|---|---|---|---|---|
| **Patient / NIfTI (RAS+)** | right-handed | patient **R**ight | **A**nterior | **S**uperior | mm |
| **glTF / GLB (as written by Member 2)** | right-handed | patient **left** | **up** (superior) | **anterior** (patient faces +Z) | m |
| **Unity (after glTFast import)** | left-handed | patient **right** | **up** (superior) | **anterior** (forward) | m |

## Mapping (no mirroring of anatomy)

Patient (x_R, y_A, z_S) in mm →

| Stage | Formula |
|---|---|
| **GLB vertex** (what Member 2 writes) | `( -x_R, z_S, y_A ) × 0.001` |
| **After glTFast import** (glTFast ≥ 4.0 inverts the **X** axis) | `( x_R, z_S, y_A )` in Unity metres |

So in Unity: **+X = patient right, +Y = superior (up), +Z = anterior.** Patient's right kidney is at **+X**. Left kidney at −X.

The GLB mapping is a proper rotation (determinant +1), so the file is a normal right-handed glTF with the patient facing +Z, which is what the glTF spec expects ("the front of a glTF asset faces +Z"). Triangle winding is therefore **not** flipped in the file; glTFast flips it on import when it inverts X.

### IMPORTANT: glTFast version dependency

This mapping is correct for **Unity glTFast 4.0 or newer** (package `com.unity.cloud.gltfast`, or the original `com.atteneder.gltfast`). The glTFast upgrade guide states that from 4.x the handedness conversion inverts X, whereas older versions inverted Z (models then appear rotated 180° about Y). **Do not use glTFast < 4.0.** If Member 3 sees the model rotated 180° about the vertical axis (right kidney at −X, patient facing −Z), the old importer is in use.

Source: Unity glTFast docs, Upgrade Guides, section "Upgrade to 4.x → Coordinate system conversion change".
**Not yet verified in a running Unity project.** Member 2 validated the GLB files against the Khronos glTF spec and tested the maths, but has not imported them into Unity. Member 3's mirror-check below is the real test.

## Origin and placement

- All structures from one patient share **one common origin**: the NIfTI world origin (0,0,0 mm) converted as above. Relative positions between kidneys, stones and ureters are therefore preserved automatically.
- The model is **not** recentred in the file. `metadata.json → coordinate_system.model_centroid_m` gives the centroid in Unity metres so Member 3 can recentre the parent object for the camera if desired (apply the same offset to every child).
- Member 3: instantiate each GLB with **identity** transform (position 0, rotation 0, scale 1) under one parent.

## Scale

- 1 Unity unit = 1 metre. A 100 mm kidney is 0.1 units. This is real physical scale (important for instrument sizing: a ureteroscope is ~8–9 Fr ≈ 2.7–3 mm diameter).
- Very small objects can cause precision/clip-plane problems. Member 3 should set the endoscope camera near clip plane around 0.0005 m or smaller.

## Mirror-check test (do this first, with Member 3)

Use `test_data/synthetic_case_001` exported by `build_package`. It is deliberately asymmetric:

| Structure | Side | Expected in Unity |
|---|---|---|
| Larger kidney (~91 mL) | patient right | **+X** side |
| Smaller kidney (~64 mL) | patient left | **−X** side |
| 2 stones (one tiny) | right kidney | inside the +X kidney |
| 1 stone | left kidney | inside the −X kidney |

If Member 3 sees the larger kidney on −X, or stones outside their kidney, the mapping is mirrored: stop and report it.

## Display note

In Unity, a camera looking along +Z (towards anterior) views the patient from behind. For a conventional anterior view (like standing in front of the patient), place the camera at +Z looking toward −Z. The data are not mirrored in either case.

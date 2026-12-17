# SurgiTwin Integrated Unity Project (`unity\integrated`)

Base project: `unity\member4` (Unity `6000.3.28f1`, branch `member-4-/simulation`, commit `08adb0f`), merged with Member 3's scripts, scenes, materials, models, UI, and `StreamingAssets` from `unity\member3`.

---

## 1. Folder Ownership Rules

| Owner | Owned Folders / Files inside `Assets\` | Rule |
|---|---|---|
| **Member 4 (Dhaval)** | `Assets\Scripts\Simulation\` (`Core\`, `Instruments\`, `Navigation\`, `Basket\`, `Events\`, `Fragmentation\`, `Laser\`), `Assets\Scenes\Sandbox.unity`, `Assets\Scenes\SampleScene.unity`, `Assets\Models\TestAnatomy\`, `Assets\Prefabs\Anatomy\`, `Assets\Prefabs\Instruments\`, `Assets\Materials\Anatomy_Wall.mat`, `Scope_Mat.mat`, `Stone_Mat.mat` | **Member 3 never edits `Scripts\Simulation\`** (or M4's test anatomy/scope prefabs). |
| **Member 3 (Mrudula)** | `Assets\Scripts\Camera\`, `Assets\Scripts\Core\`, `Assets\Scripts\Integration\`, `Assets\Scripts\Patient\`, `Assets\Scripts\UI\`, `Assets\Scripts\Utilities\`, `Assets\Scripts\Visualization\`, `Assets\Scenes\MainMenu.unity`, `PatientSelection.unity`, `Step1_Check.unity`, `SurgicalEnvironment.unity`, `Assets\Materials\KidneyTransparent.mat`, `Assets\Models\patient_model_test\`, `Assets\StreamingAssets\`, `Assets\TextMesh Pro\`, `Assets\Textures\`, `Assets\UI\` | **Member 4 never edits Member 3's script folders or scenes.** |
| **Shared / Base Template** | `Assets\InputSystem_Actions.inputactions`, `Assets\Readme.asset`, `Assets\Settings\`, `Assets\TutorialInfo\`, `ProjectSettings\`, `Packages\` | Kept from Member 4 base, with `com.unity.cloud.gltfast: 6.21.0` added from Member 3. |

---

## 2. How to Re-Sync Member 4 Updates

Use the PowerShell sync script from the workspace root or `unity\tools\`:

```powershell
# Default is -DryRun (shows what robocopy would mirror without modifying files)
.\unity\tools\sync_member4.ps1 -DryRun

# Optional: specify a different branch
.\unity\tools\sync_member4.ps1 -Branch "member-4-/simulation" -DryRun

# Apply sync (mirrors ONLY Assets\Scripts\Simulation and any new M4-only Assets subfolders + .meta files)
.\unity\tools\sync_member4.ps1 -DryRun:$false
```

`sync_member4.ps1` clones/fetches `https://github.com/Dhaval-code17/SurgiTwin.git` into `%TEMP%\m4_clone` and never modifies Member 3's folders.

---

## 3. Known Merge & Compile-Risk Findings

1. **Manifest merge (`Packages\manifest.json`):**
   - Added `"com.unity.cloud.gltfast": "6.21.0"` from Member 3 (required by `ModelLoader.cs` and `PatientModelPackageLoader.cs`).
   - Kept Member 4's extra packages (`com.unity.ai.assistant: 2.22.0-pre.1`, `com.unity.ai.inference: 2.6.1`, `com.unity.pipeline: 1.0.0`) and `packages-lock.json` intact.
2. **Skipped `.meta` files & template duplicates:**
   - Skipped `Assets\InputSystem_Actions.inputactions*`, `Assets\Readme.asset*`, `Assets\Settings\*`, `Assets\TutorialInfo\*`.
   - Kept Member 4's top-level folder `.meta` files (`Materials.meta`, `Models.meta`, `Prefabs.meta`, `Scenes.meta`, `Scripts.meta`, `Tests.meta`) because they already existed with different GUIDs.
3. **Assembly Definitions (`.asmdef`):**
   - Neither `member3` nor `member4` defines any `.asmdef` files; all runtime scripts compile into Unity's default `Assembly-CSharp` assembly (no cross-assembly visibility blockers).
4. **Namespaces & Duplicate Types:**
   - Member 3 namespaces: `SurgiTwin.CameraControl`, `SurgiTwin.Core`, `SurgiTwin.Integration`, `SurgiTwin.Patient`, `SurgiTwin.UI`, `SurgiTwin.Visualization`.
   - Member 4 namespaces: `SurgiTwin.Simulation.Core`, `SurgiTwin.Simulation.Instruments`, `SurgiTwin.Simulation.Navigation`.
   - Zero duplicate class/struct/enum names across Member 3's scripts and Member 4's `Scripts\Simulation` (the only duplicates in the raw repos were Unity template `TutorialInfo\Scripts\Readme.cs` and `ReadmeEditor.cs`, which were skipped).
5. **Cross-references:**
   - Currently zero direct C# type or namespace references between Member 3's scripts and `Scripts\Simulation`. Integration wiring (connecting `PatientModelPackageLoader` / `SurgicalEnvironment` to `ScopeController` / `TestAnatomyBuilder`) remains to be authored in a dedicated bridge/integration layer without modifying `Scripts\Simulation` ownership.
6. **Runtime Layer / Scene Notes:**
   - `TestAnatomyBuilder.cs` expects Unity layers `"Anatomy"` and `"Stone"` in `ProjectSettings\TagManager.asset`; `member4`'s `ProjectSettings` was kept as base.
   - `member3`'s `EditorBuildSettings.asset` scenes (`MainMenu`, `PatientSelection`, `SurgicalEnvironment`, `Step1_Check`) were not merged into `ProjectSettings\EditorBuildSettings.asset` (since `member4`'s `ProjectSettings` is the base); add them via **File > Build Profiles** in the Unity Editor if launching from `MainMenu`.

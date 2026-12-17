# Member 4 Request — Double-Sided Runtime Fallback for `TestAnatomyBuilder`

## Background & Finding
In `unity/integrated`, we checked the anatomy wall materials used by Module 4 simulation scripts:

1. **Material asset (`unity/integrated/Assets/Materials/Anatomy_Wall.mat`):**  
   Updated directly in the asset from `_Cull: 2` (Front / single-sided) to `_Cull: 0` (Render Face = **Both** / Cull Off, with `m_DoubleSidedGI: 1`).
2. **Runtime fallback (`Assets/Scripts/Simulation/Core/TestAnatomyBuilder.cs`, line 351):**  
   Inside `#if UNITY_EDITOR`, `GetMaterial("Anatomy_Wall", ...)` loads `Assets/Materials/Anatomy_Wall.mat`.  
   In a standalone Player build (`#else`), `GetMaterial(...)` creates a runtime URP Lit material (`new Material(Shader.Find("Universal Render Pipeline/Lit"))`) with default single-sided culling (`_Cull = 2`), which makes external camera views (or inverted regions) cull the back faces of tubes.

*(We did not edit `Assets/Scripts/Simulation/Core/TestAnatomyBuilder.cs` or `unity/member4`.)*

## Requested One-Line Change for Member 4
In `Assets/Scripts/Simulation/Core/TestAnatomyBuilder.cs` inside `GetMaterial(string matName, Color color)` (right around line 356, after creating/loading `mat`), set `_Cull` to `0` (`UnityEngine.Rendering.CullMode.Off`) when building `Anatomy_Wall`:

```csharp
if (matName == "Anatomy_Wall") mat.SetInt("_Cull", 0);
```

This guarantees `Anatomy_Wall` renders both sides (`Cull Off`) both in the Editor and in standalone runtime builds.

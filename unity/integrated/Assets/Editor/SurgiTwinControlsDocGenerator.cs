using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using SurgiTwin.Simulation.Instruments;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SurgiTwin.EditorTools
{
    /// <summary>
    /// Generates docs/CONTROLS.md directly via reflection from real Key and Key[] fields
    /// on MonoBehaviours in SurgiTwin.Simulation and Assembly-CSharp so docs cannot drift.
    /// </summary>
    public static class SurgiTwinControlsDocGenerator
    {
        private struct BindingRow
        {
            public string keyName;
            public string component;
            public string field;
            public string mode;
            public string description;
            public string sharedNote;
        }

        private static readonly Dictionary<string, (string mode, string desc, string shared)> Metadata =
            new Dictionary<string, (string, string, string)>
            {
                { "ScopeController.advanceKey", ("Scope / Guidewire", "Advance ureteroscope (or advance guidewire when Guidewire Mode `K` is active)", "Shared with Guidewire Mode while `GuidewireController.IsModeActive`") },
                { "ScopeController.retractKey", ("Scope / Guidewire", "Withdraw ureteroscope (or withdraw guidewire; pulling basket to depth <= 1 cm retrieves held fragments)", "Shared with Guidewire Mode while `GuidewireController.IsModeActive`") },
                { "ScopeController.rollLeftKey", ("Scope Navigation", "Roll scope shaft counter-clockwise (-)", "Unique") },
                { "ScopeController.rollRightKey", ("Scope Navigation", "Roll scope shaft clockwise (+)", "Unique") },
                { "ScopeController.bendUpKey", ("Scope Navigation", "Deflect distal tip upward (+)", "Unique") },
                { "ScopeController.bendDownKey", ("Scope Navigation", "Deflect distal tip downward (-)", "Unique") },
                { "ScopeController.straightenKey", ("Scope Navigation", "Straighten bending section smoothly toward 0 deg", "Unique") },
                { "ScopeController.stopKey", ("Scope Navigation", "Emergency stop advancing/withdrawal speed to 0", "Unique") },
                { "ScopeController.fineKey", ("Modifier (All Modes)", "Fine control multiplier (0.2x scope, 0.25x laser/basket/guidewire)", "Modifier") },
                { "ScopeController.trunkKey", ("Path Selection", "Switch active path to main ureteric trunk (when tip is near pelvis junction)", "Unique") },
                { "ScopeController.branchKeys[0]", ("Path Selection", "Enter Upper calyx branch (when tip is near pelvis junction)", "Unique") },
                { "ScopeController.branchKeys[1]", ("Path Selection", "Enter Middle calyx branch (when tip is near pelvis junction)", "Unique") },
                { "ScopeController.branchKeys[2]", ("Path Selection", "Enter Lower calyx branch (when tip is near pelvis junction)", "Unique") },

                { "LaserMachine.readyKey", ("Laser Mode", "Toggle laser armed state (`READY` / `STANDBY`)", "Unique") },
                { "LaserMachine.extendKey", ("Laser Mode (fibreInChannel)", "Extend laser fibre out of working channel", "Intentionally shared with `BasketController.extendKey` (single working channel)") },
                { "LaserMachine.retractKey", ("Laser Mode (fibreInChannel)", "Retract laser fibre into working channel", "Intentionally shared with `BasketController.retractKey` (single working channel)") },
                { "LaserMachine.fireKey", ("Laser Mode (fibreInChannel)", "Hold to deliver laser pulses while `READY`", "Intentionally shared with `BasketController.closeKey` (single working channel)") },

                { "BasketController.swapKey", ("Channel Swap", "Swap working channel instrument between laser fibre and retrieval basket", "Unique") },
                { "BasketController.extendKey", ("Basket Mode (!fibreInChannel)", "Extend retrieval basket sheath & cage", "Intentionally shared with `LaserMachine.extendKey` (single working channel)") },
                { "BasketController.retractKey", ("Basket Mode (!fibreInChannel)", "Retract retrieval basket into working channel", "Intentionally shared with `LaserMachine.retractKey` (single working channel)") },
                { "BasketController.openKey", ("Basket Mode (!fibreInChannel)", "Hold to open wire basket cage", "Unique") },
                { "BasketController.closeKey", ("Basket Mode (!fibreInChannel)", "Hold to close basket wires & grip fragments inside cage", "Intentionally shared with `LaserMachine.fireKey` (single working channel)") },

                { "GuidewireController.toggleKey", ("Accessories", "Toggle Guidewire control mode (places guidewire on first activation)", "Unique (moved from `G` to `K` in Phase 3 to avoid `EndoscopeCameraRig` conflict)") },
                { "AccessSheathController.toggleKey", ("Accessories", "Place or remove ureteral access sheath (enlarges max extractable size & outflow annulus)", "Unique") },
                { "DJStentController.toggleKey", ("Accessories", "Place or remove Double-J ureteral stent along main trunk", "Unique") },
                { "IrrigationSystem.toggleKey", ("Irrigation", "Toggle irrigation fluid pump ON / OFF", "Unique") },
                { "IrrigationSystem.pressureDownKey", ("Irrigation", "Decrease irrigation pump pressure by 1 step (-10 cmH2O)", "Unique") },
                { "IrrigationSystem.pressureUpKey", ("Irrigation", "Increase irrigation pump pressure by 1 step (+10 cmH2O)", "Unique") },

                { "EndoscopeCameraRig.toggleEffectsKey", ("Camera & Display", "Toggle simulated endoscope vignette & irrigation tint overlay", "Unique") },
                { "SessionRecorder.saveKey", ("Recording / Replay", "Save local simulated JSON session archive to `persistentDataPath`", "Unique") }
            };

        [MenuItem("SurgiTwin/Generate Controls Doc", false, 310)]
        public static void GenerateControlsDoc()
        {
            var rows = new List<BindingRow>();

            CollectFromAssembly(typeof(ScopeController).Assembly, rows);
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.GetName().Name == "Assembly-CSharp")
                {
                    CollectFromAssembly(asm, rows);
                    break;
                }
            }

            rows.Sort((a, b) =>
            {
                int m = string.CompareOrdinal(a.mode, b.mode);
                return m != 0 ? m : string.CompareOrdinal(a.component + "." + a.field, b.component + "." + b.field);
            });

            string docsDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "..", "docs"));
            Directory.CreateDirectory(docsDir);
            string outPath = Path.Combine(docsDir, "CONTROLS.md");

            var sb = new StringBuilder();
            sb.AppendLine("# SurgiTwin Simulator Keyboard & Mouse Controls");
            sb.AppendLine();
            sb.AppendLine("> **Auto-generated:** Created by `SurgiTwin.EditorTools.SurgiTwinControlsDocGenerator.GenerateControlsDoc` via reflection from real `Key` / `Key[]` component fields in `SurgiTwin.Simulation` and `Assembly-CSharp`, ensuring bindings cannot drift from code. Validated against `InputKeyConflictTests`.");
            sb.AppendLine();
            sb.AppendLine("## 1. Component Key Bindings (Reflected from Code)");
            sb.AppendLine();
            sb.AppendLine("| Key | Mode / Context | Component & Field | Action | Sharing Status |");
            sb.AppendLine("|---|---|---|---|---|");

            foreach (BindingRow r in rows)
            {
                sb.AppendLine($"| `{r.keyName}` | {r.mode} | `{r.component}.{r.field}` | {r.description} | {r.sharedNote} |");
            }

            sb.AppendLine();
            sb.AppendLine("## 2. Direct Input System Bindings (Non-Field)");
            sb.AppendLine();
            sb.AppendLine("| Input | Mode / Context | Component | Action |");
            sb.AppendLine("|---|---|---|---|");
            sb.AppendLine("| `Tab` | Camera & Display | `EndoscopeCameraRig` | Swap main 3D viewport and circular distal endoscope PIP view |");
            sb.AppendLine("| `Left Mouse` | Laser Mode (not over UI) | `LaserMachine` | Hold to fire laser pulses while `IsReady && fibreInChannel` |");
            sb.AppendLine("| `Left Mouse Drag` / `Scroll` | External View | `OrbitCameraController` | Orbit / zoom external kidney & ureter 3D camera |");
            sb.AppendLine();
            sb.AppendLine("## 3. Intentionally Shared Keys (Mutually Exclusive Modes)");
            sb.AppendLine();
            sb.AppendLine("- **`E` / `Q` / `F`** are shared between **Laser Mode** (`LaserMachine`, when `fibreInChannel == true`) and **Basket Mode** (`BasketController`, when `IsBasketActive == true`) because the flexible ureteroscope has a single working channel (`B` swaps active tool).");
            sb.AppendLine("- **`W` / `S`** are shared between **Scope Navigation** (default) and **Guidewire Mode** (only while `GuidewireController.IsModeActive == true`, toggled by `K`). While `IsModeActive` is enabled, `ScopeController.inputEnabled` is temporarily suppressed so advancing the wire does not push the scope.");
            sb.AppendLine("- **`LaserTestDriver.fireKey` (`Key.T`)** is a standalone debug-driver component excluded from conflict scanning during automated production checks (`showDebugHud` test helper only).");

            File.WriteAllText(outPath, sb.ToString());
            Debug.Log($"[ControlsDocGenerator] Wrote {rows.Count} reflected bindings + 3 direct bindings to '{outPath}'.");
        }

        private static void CollectFromAssembly(Assembly asm, List<BindingRow> rows)
        {
            foreach (Type t in asm.GetTypes())
            {
                if (!typeof(MonoBehaviour).IsAssignableFrom(t) || t.IsAbstract) continue;
                if (t.Name == "LaserTestDriver") continue;

                FieldInfo[] fields = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                foreach (FieldInfo f in fields)
                {
                    if (!f.IsPublic && f.GetCustomAttribute<SerializeField>() == null) continue;

                    if (f.FieldType == typeof(Key))
                    {
                        Key val = ReadDefaultKey(t, f);
                        if (val == Key.None) continue;
                        AddRow(rows, val.ToString(), t.Name, f.Name);
                    }
                    else if (f.FieldType == typeof(Key[]))
                    {
                        Key[] arr = ReadDefaultKeys(t, f);
                        if (arr == null) continue;
                        for (int i = 0; i < arr.Length; i++)
                        {
                            if (arr[i] == Key.None) continue;
                            AddRow(rows, arr[i].ToString(), t.Name, $"{f.Name}[{i}]");
                        }
                    }
                }
            }
        }

        private static void AddRow(List<BindingRow> rows, string keyName, string component, string field)
        {
            string lookup = component + "." + field;
            if (Metadata.TryGetValue(lookup, out var meta))
            {
                rows.Add(new BindingRow
                {
                    keyName = keyName,
                    component = component,
                    field = field,
                    mode = meta.mode,
                    description = meta.desc,
                    sharedNote = meta.shared
                });
            }
            else
            {
                rows.Add(new BindingRow
                {
                    keyName = keyName,
                    component = component,
                    field = field,
                    mode = "Other",
                    description = $"Input key on `{component}.{field}`",
                    sharedNote = "Unannotated"
                });
            }
        }

        private static Key ReadDefaultKey(Type componentType, FieldInfo field)
        {
            var go = new GameObject("TempDocInspect_" + componentType.Name);
            go.SetActive(false);
            try
            {
                Component comp = go.AddComponent(componentType);
                return (Key)field.GetValue(comp);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        private static Key[] ReadDefaultKeys(Type componentType, FieldInfo field)
        {
            var go = new GameObject("TempDocInspect_" + componentType.Name);
            go.SetActive(false);
            try
            {
                Component comp = go.AddComponent(componentType);
                return (Key[])field.GetValue(comp);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }
    }
}

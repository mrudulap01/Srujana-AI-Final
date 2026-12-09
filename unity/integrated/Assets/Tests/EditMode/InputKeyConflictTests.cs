using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using SurgiTwin.Simulation.Instruments;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SurgiTwin.Tests.EditMode
{
    public class InputKeyConflictTests
    {
        // Explicitly allow-listed keys that are shared by mutually exclusive modes (fibre vs basket).
        private static readonly HashSet<Key> AllowedSharedKeys = new HashSet<Key>
        {
            Key.E, // Extend fibre (LaserMachine) / Extend basket (BasketController)
            Key.Q, // Retract fibre (LaserMachine) / Retract basket (BasketController)
            Key.F  // Fire laser (LaserMachine) / Close & grip basket (BasketController)
        };

        [Test]
        public void SimulationKeyFields_NoUnlistedDuplicatesAcrossComponents()
        {
            Assembly simAsm = typeof(ScopeController).Assembly;
            var usages = new Dictionary<Key, List<string>>();
            var types = simAsm.GetTypes();

            foreach (Type t in types)
            {
                if (!typeof(MonoBehaviour).IsAssignableFrom(t) || t.IsAbstract) continue;

                // Exclude dev-only standalone LaserTestDriver unless conflicting with itself
                if (t.Name == "LaserTestDriver") continue;

                FieldInfo[] fields = t.GetFields(BindingFlags.Public | BindingFlags.Instance);
                foreach (FieldInfo f in fields)
                {
                    if (f.FieldType == typeof(Key))
                    {
                        object instance = CreateTempInstance(t);
                        Key k = (Key)f.GetValue(instance);
                        CleanupTempInstance(instance);
                        RecordKey(usages, k, $"{t.Name}.{f.Name}");
                    }
                    else if (f.FieldType == typeof(Key[]))
                    {
                        object instance = CreateTempInstance(t);
                        Key[] arr = (Key[])f.GetValue(instance);
                        CleanupTempInstance(instance);
                        if (arr != null)
                        {
                            for (int i = 0; i < arr.Length; i++)
                            {
                                RecordKey(usages, arr[i], $"{t.Name}.{f.Name}[{i}]");
                            }
                        }
                    }
                }
            }

            var conflicts = new List<string>();
            foreach (KeyValuePair<Key, List<string>> kv in usages)
            {
                if (kv.Key == Key.None) continue;
                if (kv.Value.Count > 1 && !AllowedSharedKeys.Contains(kv.Key))
                {
                    conflicts.Add($"{kv.Key}: [{string.Join(", ", kv.Value)}]");
                }
            }

            Assert.IsEmpty(conflicts, "Unlisted duplicate key binding(s) found: " + string.Join("; ", conflicts));
        }

        private static object CreateTempInstance(Type componentType)
        {
            var go = new GameObject("TempKeyInspect_" + componentType.Name);
            go.SetActive(false); // prevent Awake/OnEnable side-effects
            return go.AddComponent(componentType);
        }

        private static void CleanupTempInstance(object compObj)
        {
            if (compObj is Component c && c != null && c.gameObject != null)
            {
                UnityEngine.Object.DestroyImmediate(c.gameObject);
            }
        }

        private static void RecordKey(Dictionary<Key, List<string>> map, Key key, string label)
        {
            if (!map.TryGetValue(key, out List<string> list))
            {
                list = new List<string>();
                map[key] = list;
            }
            list.Add(label);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace SurgiTwin.Simulation.Validation
{
    [Serializable]
    public class ExperimentRecord
    {
        public string stoneType = "COM_synthetic";
        public float meanHu = 1000f;
        public float densityKgM3 = 2000f;
        public float initialMassMg;
        public float initialVolumeMm3;
        public string laserProfile = "Ho:YAG";
        public float pulseEnergyJ = 0.8f;
        public float frequencyHz = 10f;
        public float pulseDurationUs = 300f;
        public float energyDeliveredJ;
        public float massLossMg;
        public float volumeLossMm3;
        public float timeToFirstFragmentationS = -1f; // < 0 means fragmentation not observed
        public string repeatId = "R1";
    }

    /// <summary>
    /// CSV loader/serializer for bench stone-ablation and fragmentation calibration protocols.
    /// Accepts either initial_mass_mg or initial_volume_mm3 (and mass_loss_mg or volume_loss_mm3).
    /// </summary>
    public static class ExperimentCsvLoader
    {
        public const float DefaultDensityKgM3 = 2000f; // 2.0 mg/mm3 placeholder

        public static List<ExperimentRecord> LoadFromFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new FileNotFoundException("Experiment CSV file not found.", path);
            return Parse(File.ReadAllText(path));
        }

        public static List<ExperimentRecord> Parse(string csvText)
        {
            if (string.IsNullOrWhiteSpace(csvText))
                throw new FormatException("Experiment CSV is empty.");

            var lines = SplitLines(csvText);
            string headerLine = null;
            int startIndex = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                string trimmed = lines[i].Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("#")) continue;
                headerLine = trimmed;
                startIndex = i + 1;
                break;
            }

            if (headerLine == null) throw new FormatException("Experiment CSV contains no header row.");

            List<string> headers = ParseCsvRow(headerLine);
            var col = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < headers.Count; i++)
            {
                string key = headers[i].Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(key) && !col.ContainsKey(key)) col[key] = i;
            }

            bool hasInitial = col.ContainsKey("initial_mass_mg") || col.ContainsKey("initial_volume_mm3");
            bool hasLoss = col.ContainsKey("mass_loss_mg") || col.ContainsKey("volume_loss_mg");
            if (!col.ContainsKey("stone_type") || !hasInitial || !col.ContainsKey("energy_delivered_j") || !hasLoss)
            {
                throw new FormatException(
                    "Experiment CSV missing required columns. Required: stone_type, (initial_mass_mg or initial_volume_mm3), energy_delivered_j, (mass_loss_mg or volume_loss_mm3).");
            }

            var records = new List<ExperimentRecord>();
            for (int r = startIndex; r < lines.Count; r++)
            {
                string raw = lines[r].Trim();
                if (string.IsNullOrEmpty(raw) || raw.StartsWith("#")) continue;

                List<string> fields = ParseCsvRow(raw);
                var rec = new ExperimentRecord
                {
                    stoneType = GetString(fields, col, "stone_type", "COM"),
                    densityKgM3 = GetFloat(fields, col, "density_kg_m3", DefaultDensityKgM3),
                    laserProfile = GetString(fields, col, "laser_profile", "Ho:YAG"),
                    pulseEnergyJ = GetFloat(fields, col, "pulse_energy_j", 0.8f),
                    frequencyHz = GetFloat(fields, col, "frequency_hz", 10f),
                    pulseDurationUs = GetFloat(fields, col, "pulse_duration_us", 300f),
                    energyDeliveredJ = GetRequiredFloat(fields, col, "energy_delivered_j", r + 1),
                    timeToFirstFragmentationS = GetOptionalNullableFloat(fields, col, "time_to_first_fragmentation_s", -1f),
                    repeatId = GetString(fields, col, "repeat_id", "R1")
                };

                rec.meanHu = GetFloat(fields, col, "mean_hu", DefaultHuForStoneType(rec.stoneType));
                float mgPerMm3 = Mathf.Max(0.1f, rec.densityKgM3 * 0.001f); // 2000 kg/m3 == 2.0 mg/mm3

                if (col.TryGetValue("initial_mass_mg", out int imIdx) && TryGetFloat(fields, imIdx, out float imVal))
                {
                    rec.initialMassMg = imVal;
                    rec.initialVolumeMm3 = col.TryGetValue("initial_volume_mm3", out int ivIdx) && TryGetFloat(fields, ivIdx, out float ivVal)
                        ? ivVal
                        : imVal / mgPerMm3;
                }
                else if (col.TryGetValue("initial_volume_mm3", out int ivIdx2) && TryGetFloat(fields, ivIdx2, out float ivVal2))
                {
                    rec.initialVolumeMm3 = ivVal2;
                    rec.initialMassMg = ivVal2 * mgPerMm3;
                }
                else
                {
                    throw new FormatException($"Row {r + 1}: missing valid initial_mass_mg or initial_volume_mm3.");
                }

                if (col.TryGetValue("mass_loss_mg", out int mlIdx) && TryGetFloat(fields, mlIdx, out float mlVal))
                {
                    rec.massLossMg = mlVal;
                    rec.volumeLossMm3 = col.TryGetValue("volume_loss_mm3", out int vlIdx) && TryGetFloat(fields, vlIdx, out float vlVal)
                        ? vlVal
                        : mlVal / mgPerMm3;
                }
                else if (col.TryGetValue("volume_loss_mm3", out int vlIdx2) && TryGetFloat(fields, vlIdx2, out float vlVal2))
                {
                    rec.volumeLossMm3 = vlVal2;
                    rec.massLossMg = vlVal2 * mgPerMm3;
                }
                else
                {
                    throw new FormatException($"Row {r + 1}: missing valid mass_loss_mg or volume_loss_mm3.");
                }

                records.Add(rec);
            }

            if (records.Count == 0) throw new FormatException("Experiment CSV contains zero data rows.");
            return records;
        }

        public static string ToCsv(IList<ExperimentRecord> records)
        {
            var sb = new StringBuilder();
            sb.AppendLine("stone_type,mean_hu,density_kg_m3,initial_mass_mg,initial_volume_mm3,laser_profile,pulse_energy_j,frequency_hz,pulse_duration_us,energy_delivered_j,mass_loss_mg,volume_loss_mm3,time_to_first_fragmentation_s,repeat_id");
            if (records == null) return sb.ToString();

            for (int i = 0; i < records.Count; i++)
            {
                ExperimentRecord r = records[i];
                string tFrag = r.timeToFirstFragmentationS >= 0f
                    ? r.timeToFirstFragmentationS.ToString("F4", CultureInfo.InvariantCulture)
                    : "";
                sb.AppendFormat(
                    CultureInfo.InvariantCulture,
                    "{0},{1:F1},{2:F1},{3:F4},{4:F4},{5},{6:F4},{7:F2},{8:F1},{9:F4},{10:F4},{11:F4},{12},{13}\n",
                    EscapeCsv(r.stoneType), r.meanHu, r.densityKgM3, r.initialMassMg, r.initialVolumeMm3,
                    EscapeCsv(r.laserProfile), r.pulseEnergyJ, r.frequencyHz, r.pulseDurationUs,
                    r.energyDeliveredJ, r.massLossMg, r.volumeLossMm3, tFrag, EscapeCsv(r.repeatId));
            }
            return sb.ToString();
        }

        public static float DefaultHuForStoneType(string stoneType)
        {
            if (string.IsNullOrEmpty(stoneType)) return 1000f;
            string s = stoneType.ToLowerInvariant();
            if (s.Contains("uric")) return 450f;
            if (s.Contains("struvite")) return 650f;
            if (s.Contains("cod") || s.Contains("calcium_oxalate_dihydrate")) return 850f;
            if (s.Contains("brushite") || s.Contains("com") || s.Contains("monohydrate")) return 1300f;
            return 1000f;
        }

        private static List<string> SplitLines(string text)
        {
            var res = new List<string>();
            using (var sr = new StringReader(text))
            {
                string line;
                while ((line = sr.ReadLine()) != null) res.Add(line);
            }
            return res;
        }

        private static List<string> ParseCsvRow(string line)
        {
            var result = new List<string>();
            var cur = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        cur.Append('"');
                        i++;
                    }
                    else inQuotes = !inQuotes;
                }
                else if (c == ',' && !inQuotes)
                {
                    result.Add(cur.ToString());
                    cur.Length = 0;
                }
                else cur.Append(c);
            }
            result.Add(cur.ToString());
            return result;
        }

        private static string EscapeCsv(string v)
        {
            if (string.IsNullOrEmpty(v)) return "";
            if (v.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0)
                return "\"" + v.Replace("\"", "\"\"") + "\"";
            return v;
        }

        private static string GetString(List<string> fields, Dictionary<string, int> col, string key, string fallback)
        {
            if (col.TryGetValue(key, out int idx) && idx < fields.Count && !string.IsNullOrWhiteSpace(fields[idx]))
                return fields[idx].Trim();
            return fallback;
        }

        private static bool TryGetFloat(List<string> fields, int idx, out float val)
        {
            val = 0f;
            if (idx < 0 || idx >= fields.Count) return false;
            string raw = fields[idx].Trim();
            if (string.IsNullOrEmpty(raw)) return false;
            return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out val);
        }

        private static float GetFloat(List<string> fields, Dictionary<string, int> col, string key, float fallback)
        {
            if (col.TryGetValue(key, out int idx) && TryGetFloat(fields, idx, out float val)) return val;
            return fallback;
        }

        private static float GetRequiredFloat(List<string> fields, Dictionary<string, int> col, string key, int rowNum)
        {
            if (!col.TryGetValue(key, out int idx) || !TryGetFloat(fields, idx, out float val))
                throw new FormatException($"Row {rowNum}: invalid numeric value for '{key}'.");
            return val;
        }

        private static float GetOptionalNullableFloat(List<string> fields, Dictionary<string, int> col, string key, float fallback)
        {
            if (!col.TryGetValue(key, out int idx) || idx >= fields.Count) return fallback;
            string raw = fields[idx].Trim();
            if (string.IsNullOrEmpty(raw) || raw.Equals("na", StringComparison.OrdinalIgnoreCase) ||
                raw.Equals("nan", StringComparison.OrdinalIgnoreCase))
                return fallback;
            return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float val) ? val : fallback;
        }
    }
}

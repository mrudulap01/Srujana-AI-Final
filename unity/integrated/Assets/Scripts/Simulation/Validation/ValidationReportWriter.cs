using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace SurgiTwin.Simulation.Validation
{
    /// <summary>
    /// Writes calibration FitResult diagnostics to CSV and JSON files.
    /// Preserves the human-controlled validationStatus ("uncalibrated") and label
    /// ("simulated, uncalibrated") on every generated report.
    /// </summary>
    public static class ValidationReportWriter
    {
        public static string BuildJson(FitResult result)
        {
            return JsonConvert.SerializeObject(result, Formatting.Indented);
        }

        public static void WriteJson(FitResult result, string path)
        {
            EnsureParentDir(path);
            File.WriteAllText(path, BuildJson(result));
        }

        public static string BuildCsv(FitResult result)
        {
            var sb = new StringBuilder();
            sb.AppendFormat(CultureInfo.InvariantCulture, "# validation_status={0}, label=\"{1}\"\n",
                result.validationStatus, result.label);
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "# fitted_ablation_mm3_per_j={0:F6}, fitted_split_energy_j={1:F6}, row_count={2}, frag_row_count={3}\n",
                result.fittedAblationMm3PerJoule, result.fittedSplitEnergyJ, result.rowCount, result.fragRowCount);
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "# volume_loss_rmse_mm3={0:F6}, volume_loss_bias_mm3={1:F6}, mass_loss_rmse_mg={2:F6}, mass_loss_bias_mg={3:F6}, time_to_frag_rmse_s={4:F6}, time_to_frag_bias_s={5:F6}\n",
                result.volumeLossRmseMm3, result.volumeLossBiasMm3,
                result.massLossRmseMg, result.massLossBiasMg,
                result.timeToFragRmseS, result.timeToFragBiasS);
            sb.AppendLine("stone_type,repeat_id,observed_volume_loss_mm3,predicted_volume_loss_mm3,observed_mass_loss_mg,predicted_mass_loss_mg,observed_time_to_first_frag_s,predicted_time_to_first_frag_s,validation_label");

            if (result.rows != null)
            {
                for (int i = 0; i < result.rows.Count; i++)
                {
                    FitRowResult row = result.rows[i];
                    sb.AppendFormat(
                        CultureInfo.InvariantCulture,
                        "{0},{1},{2:F4},{3:F4},{4:F4},{5:F4},{6:F4},{7:F4},\"{8}\"\n",
                        row.stoneType, row.repeatId,
                        row.observedVolumeLossMm3, row.predictedVolumeLossMm3,
                        row.observedMassLossMg, row.predictedMassLossMg,
                        row.observedTimeToFirstFragS, row.predictedTimeToFirstFragS,
                        result.label);
                }
            }
            return sb.ToString();
        }

        public static void WriteCsv(FitResult result, string path)
        {
            EnsureParentDir(path);
            File.WriteAllText(path, BuildCsv(result));
        }

        private static void EnsureParentDir(string path)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }
    }
}
